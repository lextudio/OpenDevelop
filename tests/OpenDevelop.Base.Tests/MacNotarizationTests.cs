using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Debugger.AddIn.Ios.Signing;
using ICSharpCode.SharpDevelop.Project.Publishing;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class MacNotarizationTests
{
	const string Identities = """
		  1) 1111111111111111111111111111111111111111 "Apple Development: A Person (AAAAAAAAAA)"
		  2) 2222222222222222222222222222222222222222 "Developer ID Installer: Example (TEAM000001)"
		  3) 3333333333333333333333333333333333333333 "Developer ID Application: Example (Asia) Ltd (TEAM000001)"
		     3 valid identities found
		""";

	[Fact]
	public void TheCertificateOfTheTeamIsFound()
	{
		Assert.Equal(new string('3', 40), DeveloperIdCertificate.FindIn(Identities, "TEAM000001"));
		Assert.Null(DeveloperIdCertificate.FindIn(Identities, "AAAAAAAAAA"));
	}

	[Theory]
	[InlineData("Developer ID Application: Example (TEAM000001)", 5, null)]
	[InlineData("Developer ID Application: Example (TEAM000001)", -1, "Expired")]
	[InlineData("Developer ID Application: Example (TEAM000002)", 5, "WrongTeam")]
	[InlineData("Developer ID Installer: Example (TEAM000001)", 5, "WrongKind")]
	public void ACertificateFromAppleIsChecked(string name, int days, string? problem)
	{
		using var key = RSA.Create(2048);
		var now = DateTimeOffset.Now;
		using var certificate = new CertificateRequest($"CN=\"{name}\"", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(now.AddDays(-9), now.AddDays(days));
		Assert.Equal(problem, DeveloperIdCertificate.Check(certificate.Export(X509ContentType.Cert), "TEAM000001", now.DateTime));
		Assert.Equal("NoCertificate", DeveloperIdCertificate.Check(new byte[] { 1, 2, 3 }, "TEAM000001", now.DateTime));
	}

	[Fact]
	public void TheProgramKeepsItsRightsExceptToBeDebugged()
	{
		string text = MacNotarization.CreateEntitlements("""
			Executable=/x
			<?xml version="1.0" encoding="UTF-8"?><!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "https://www.apple.com/DTDs/PropertyList-1.0.dtd"><plist version="1.0"><dict><key>com.apple.security.get-task-allow</key><true/><key>com.apple.security.device.camera</key><true/><key>com.apple.security.cs.allow-jit</key><false/></dict></plist>
			""");
		Assert.DoesNotContain("get-task-allow", text);
		Assert.Contains("device.camera", text);
		Assert.DoesNotContain("<false", text);
		Assert.Equal(3, text.Split("<true/>").Length - 1);
		Assert.Contains("allow-unsigned-executable-memory", MacNotarization.CreateEntitlements("not signed at all"));
		Assert.DoesNotContain("disable-library-validation", MacNotarization.CreateEntitlements(""));
		Assert.Contains("disable-library-validation", MacNotarization.CreateEntitlements("", usesSharedRuntime: true));
	}

	[Fact]
	public void ApplesAnswersAreRead()
	{
		Assert.Equal(("1-2", "Invalid"), MacNotarization.ReadAnswer("Conducting pre-submission checks\n{\"id\":\"1-2\",\"status\":\"Invalid\",\"message\":\"Processing complete\"}\n"));
		Assert.Equal((null, null), MacNotarization.ReadAnswer("Error: HTTP status code: 403. A required agreement is missing."));
		Assert.Equal("a.dmg/x.dylib: Not signed.", MacNotarization.ReadProblems("""{"issues":[{"severity":"error","path":"a.dmg/x.dylib","message":"Not signed."},{"severity":"warning","path":"y","message":"z"}]}"""));
		Assert.Null(MacNotarization.ReadProblems("""{"issues":null}"""));
	}

	/// <summary>With macOS's own tools and without a certificate; nothing leaves the machine. The application is named by OD_TEST_APPLICATION, or a small one is made.</summary>
	[Fact]
	public async Task AnApplicationBecomesASignedDiskImage()
	{
		if (!OperatingSystem.IsMacOS())
			return;
		AddInTestSupport.KeyEchoingResourceService.Overrides["Debugger.MacSigning.Error.Tool"] = "{0}";
		AddInTestSupport.InitializeServices();
		var work = Directory.CreateTempSubdirectory("od-mac-signing-test-");
		try {
			string application = Path.Combine(work.FullName, "My App.app");
			if (Environment.GetEnvironmentVariable("OD_TEST_APPLICATION") is { Length: > 0 } real) {
				await IosProvisioning.RunToolAsync("/usr/bin/ditto", new[] { real, application }, default);
			} else {
				string code = Directory.CreateDirectory(Path.Combine(application, "Contents", "MacOS")).FullName;
				File.Copy("/usr/bin/true", Path.Combine(code, "app"));
				File.Copy("/usr/bin/true", Path.Combine(code, "helper"));
				File.WriteAllText(Path.Combine(code, "app.deps.json"), "{}");
				File.WriteAllText(Path.Combine(application, "Contents", "Info.plist"), """
					<?xml version="1.0" encoding="UTF-8"?>
					<plist version="1.0"><dict><key>CFBundleExecutable</key><string>app</string><key>CFBundleIdentifier</key><string>com.example.app</string><key>CFBundleShortVersionString</key><string>1.2</string></dict></plist>
					""");
				// As the .NET SDKs write it
				await IosProvisioning.RunToolAsync("/usr/bin/plutil", new[] { "-convert", "binary1", Path.Combine(application, "Contents", "Info.plist") }, default);
				Assert.Equal(new[] { "app.deps.json", "helper", "My App.app" }, (await MacNotarization.FindCodeAsync(application, default)).Select(Path.GetFileName));
			}
			Assert.True(MacNotarization.IsApplication(application));
			Assert.Null(MacNotarization.FindUnsignableFolder(application));
			var steps = new List<string>();
			var counts = new List<(int Done, int Total)>();
			string image = Assert.Single(await MacNotarization.CreateAsync(new MacPackage(application, "-", null, work.FullName), steps.Add, default, (_, done, total) => counts.Add((done, total))));
			Assert.Equal(new[] { "Step.Sign", "Step.Image" }, steps);
			Assert.Equal(0, counts[0].Done);
			Assert.Equal(counts[0].Total - 1, counts[^1].Done);
			Assert.StartsWith("My App-1.", Path.GetFileName(image));
			string volume = Directory.CreateDirectory(Path.Combine(work.FullName, "volume")).FullName;
			Assert.Equal(0, (await IosProvisioning.RunToolAsync("/usr/bin/hdiutil", new[] { "attach", "-nobrowse", "-noautoopen", "-readonly", "-mountpoint", volume, image }, default)).ExitCode);
			try {
				string copy = Path.Combine(volume, "My App.app");
				Assert.Equal(0, (await IosProvisioning.RunToolAsync("/usr/bin/codesign", new[] { "--verify", "--deep", "--strict", copy }, default)).ExitCode);
				string details = (await IosProvisioning.RunToolAsync("/usr/bin/codesign", new[] { "-dv", "--entitlements", "-", copy }, default)).Output;
				// The hardened runtime without a certificate keeps a .NET program from loading its own libraries
				Assert.DoesNotContain("runtime", details);
				Assert.Contains("allow-jit", details);
				Assert.True(new DirectoryInfo(Path.Combine(volume, "Applications")).LinkTarget == "/Applications");
			} finally {
				await IosProvisioning.RunToolAsync("/usr/bin/hdiutil", new[] { "detach", volume, "-quiet" }, default);
			}
			Assert.EndsWith(" 2.dmg", await MacNotarization.ChooseNameAsync(application, work.FullName, ".dmg", default));
			// codesign would refuse it at the end; a bundle is no such folder
			Directory.CreateDirectory(Path.Combine(application, "Contents", "MacOS", "Tool.app"));
			Assert.Null(MacNotarization.FindUnsignableFolder(application));
			Directory.CreateDirectory(Path.Combine(application, "Contents", "MacOS", "Sdks", "My.Sdk"));
			Assert.Equal(Path.Combine("Contents", "MacOS", "Sdks", "My.Sdk"), MacNotarization.FindUnsignableFolder(application));
		} finally {
			ICSharpCode.SharpDevelop.SD.TearDownForUnitTests();
			work.Delete(true);
		}
	}

	static MacProject Project(string file, params (string Name, string Value)[] properties) =>
		MacProject.Create(Path.GetFullPath(file), "net10.0", name => properties.FirstOrDefault(property => property.Name == name).Value ?? "");

	[Theory]
	[InlineData("net10.0;", false, "net10.0")]
	[InlineData("net10.0-windows;net11.0;", false, "net11.0")]
	[InlineData("net10.0-android;net10.0-browserwasm;net10.0-desktop;", false, "net10.0-desktop")]
	[InlineData("net10.0-windows;net48;", false, null)]
	[InlineData(";net11.0-windows", true, "net11.0-windows")]
	public void TheFrameworkForTheMacIsChosen(string frameworks, bool isOpenAvalon, string? framework) => Assert.Equal(framework, MacProject.ChooseFramework(frameworks, isOpenAvalon));

	[Fact]
	public void AProjectThatSaysNothingGetsUsefulValues()
	{
		var project = Project("/work/My App/MyApp.csproj", ("Version", "2.1.0-beta.3"));
		Assert.Equal(("com.example.myapp", "MyApp", "2.1.0", "1"), (project.Id, project.Title, project.Version, project.Build));
		Assert.Empty(project.CreateProperties());
		Assert.Equal(new[] { "-p:PackageFormat=app" }, Project("/work/App.csproj", ("UsingUnoSdk", "true")).CreateProperties());
	}

	[Fact]
	public void TheUsersOwnInformationWins()
	{
		string info = MacPublisher.CreateInfo(Project("/work/App.csproj"), """
			<?xml version="1.0" encoding="UTF-8"?>
			<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
			<plist version="1.0"><dict><key>CFBundleName</key><string>Mine</string><key>LSUIElement</key><true/></dict></plist>
			""");
		Assert.Contains("<string>Mine</string>", info);
		Assert.Contains("LSUIElement", info);
		Assert.Equal(1, info.Split("<key>CFBundleName</key>").Length - 1);
	}

	/// <summary>With OD_TEST_PROJECT, the path of an OpenAvalon project, that one is really built.</summary>
	[Fact]
	public async Task AProjectBecomesAnApplicationAndAZip()
	{
		if (!OperatingSystem.IsMacOS())
			return;
		var work = Directory.CreateTempSubdirectory("opendevelop-test-");
		try {
			string? real = Environment.GetEnvironmentVariable("OD_TEST_PROJECT");
			var project = Project(real ?? Path.Combine(work.FullName, "App.csproj"), ("ApplicationTitle", "My App"));
			var values = new PublishValues(new Dictionary<string, string> { [PublishFields.Runtime] = "osx-arm64" });
			var run = new PublishRun(project.File, values, Directory.CreateDirectory(Path.Combine(work.FullName, "out")).FullName, Directory.CreateDirectory(Path.Combine(work.FullName, "work")).FullName, _ => { }, async (arguments, _) => {
				if (real != null)
					return (await IosProvisioning.RunToolAsync("/usr/local/share/dotnet/dotnet", arguments, default)).ExitCode;
				string output = arguments.Single(argument => argument.StartsWith("-p:PublishDir="))["-p:PublishDir=".Length..];
				File.Copy("/usr/bin/true", Path.Combine(output, "App"));
				File.WriteAllText(Path.Combine(output, "App.dll"), "");
				File.WriteAllText(Path.Combine(output, "App.pdb"), "");
				File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(output, "de")).FullName, "App.resources.dll"), "");
				return 0;
			});
			string application = await MacPublisher.PublishAsync(project, run, default);
			Assert.True(MacNotarization.IsApplication(application));
			Assert.False(File.Exists(Path.Combine(application, "Contents", "MacOS", project.AssemblyName + ".pdb")));
			var results = await MacNotarization.CreateAsync(new MacPackage(application, "-", null, run.Folder, DiskImage: false, Zip: true), _ => { }, default);
			Assert.Equal(new[] { "My App.app", "My App-1.0.0.zip" }, results.Select(Path.GetFileName));
			// The signatures are still good after the zip
			string unpacked = Path.Combine(work.FullName, "unpacked");
			Assert.Equal(0, (await IosProvisioning.RunToolAsync("/usr/bin/ditto", new[] { "-x", "-k", results[1], unpacked }, default)).ExitCode);
			foreach (string made in new[] { results[0], Path.Combine(unpacked, "My App.app") })
				Assert.Equal(0, (await IosProvisioning.RunToolAsync("/usr/bin/codesign", new[] { "--verify", "--deep", "--strict", made }, default)).ExitCode);
		} finally {
			work.Delete(true);
		}
	}
}
