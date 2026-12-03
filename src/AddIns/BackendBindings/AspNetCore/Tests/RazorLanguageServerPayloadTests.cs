using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class RazorLanguageServerPayloadTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "opendevelop-razor-payload-" + Guid.NewGuid().ToString("N"));

	public RazorLanguageServerPayloadTests() => Directory.CreateDirectory(directory);
	public void Dispose() => Directory.Delete(directory, recursive: true);

	[Fact]
	public void SelectsTheArtifactHashForTheRequestedRid()
	{
		foreach (var rid in new[] { "win-x64", "win-arm64" }) {
			var folder = Path.Combine(directory, "server", rid);
			Directory.CreateDirectory(folder);
			File.WriteAllText(Path.Combine(folder, "server.dll"), "");
		}
		var x64Hash = new string('a', 64);
		var armHash = new string('b', 64);
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), $$"""
		{ "schemaVersion": 2, "release": "test", "rids": {
		  "win-x64": { "artifactSha256": "{{x64Hash}}", "entryPoint": "server/win-x64/server.dll", "arguments": ["--stdio", "--telemetryLevel", "off"] },
		  "win-arm64": { "artifactSha256": "{{armHash}}", "entryPoint": "server/win-arm64/server.dll", "arguments": ["--stdio", "--telemetryLevel", "off"] }
		} }
		""");
		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "win-x64", out var x64, out var reason), reason);
		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "win-arm64", out var arm, out reason), reason);
		Assert.Equal(x64Hash, x64.ArtifactSha256);
		Assert.Equal(armHash, arm.ArtifactSha256);
	}

	[Fact]
	public void LoadsRidPayloadAndCreatesAnIsolatedSelectedSdkLaunch()
	{
		var entryPoint = WritePayload("osx-arm64");
		var dotnet = Path.Combine(directory, "selected-dotnet");
		File.WriteAllText(dotnet, string.Empty);
		var workspace = Path.Combine(directory, "workspace");
		Directory.CreateDirectory(workspace);

		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out var payload, out var reason), reason);
		var start = payload!.CreateStartInfo(dotnet, workspace, Path.Combine(directory, "logs"), 42);

		Assert.Equal(dotnet, start.FileName);
		Assert.Equal(workspace, start.WorkingDirectory);
		Assert.Equal(new[] {
			"exec", entryPoint, "--stdio", "--telemetryLevel", "off", "--autoLoadProjects", "42",
			"--extensionLogDirectory", Path.Combine(directory, "logs")
		}, start.ArgumentList);
		Assert.True(start.RedirectStandardInput);
		Assert.True(start.RedirectStandardOutput);
		Assert.True(start.RedirectStandardError);
		Assert.False(start.Environment.ContainsKey("DOTNET_ROOT"));
		Assert.False(start.Environment.ContainsKey("DOTNET_HOST_PATH"));
		Assert.False(start.Environment.ContainsKey("MSBuildSDKsPath"));
	}

	[Fact]
	public void RejectsAnEntryPointOutsideThePayloadRidDirectory()
	{
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), Manifest("osx-arm64", "../outside.dll"));
		File.WriteAllText(Path.Combine(directory, "outside.dll"), string.Empty);

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.Contains("escapes", reason, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void RejectsDaemonAndTelemetryEnabledPayloads()
	{
		var entryPoint = Path.Combine(directory, "server", "osx-arm64", "roslyn-language-server.dll");
		Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
		File.WriteAllText(entryPoint, string.Empty);
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), """
		{
		  "schemaVersion": 1,
		  "release": "test",
		  "artifactSha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
		  "rids": { "osx-arm64": {
		    "entryPoint": "server/osx-arm64/roslyn-language-server.dll",
		    "arguments": ["--stdio", "--daemon-mode=true", "--telemetryLevel", "all"]
		  } }
		}
		""");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.Contains("daemon", reason, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void RejectsTelemetryOrIdeOwnedArgumentsInTheManifest()
	{
		var entryPoint = Path.Combine(directory, "server", "osx-arm64", "roslyn-language-server.dll");
		Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
		File.WriteAllText(entryPoint, string.Empty);
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), """
		{
		  "schemaVersion": 1,
		  "release": "test",
		  "artifactSha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
		  "rids": { "osx-arm64": {
		    "entryPoint": "server/osx-arm64/roslyn-language-server.dll",
		    "arguments": ["--stdio", "--telemetryLevel", "all"]
		  } }
		}
		""");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var telemetryReason));
		Assert.Contains("telemetry", telemetryReason, StringComparison.OrdinalIgnoreCase);

		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), """
		{
		  "schemaVersion": 1,
		  "release": "test",
		  "artifactSha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
		  "rids": { "osx-arm64": {
		    "entryPoint": "server/osx-arm64/roslyn-language-server.dll",
		    "arguments": ["--stdio", "--telemetryLevel", "off", "--autoLoadProjects=999"]
		  } }
		}
		""");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var ownershipReason));
		Assert.Contains("IDE-owned", ownershipReason, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void RequiresAnAbsoluteExistingSelectedSdkHost()
	{
		WritePayload("osx-arm64");
		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out var payload, out var reason), reason);
		var workspace = Path.Combine(directory, "workspace");
		Directory.CreateDirectory(workspace);

		Assert.Throws<ArgumentException>(() => payload!.CreateStartInfo("dotnet", workspace, Path.Combine(directory, "logs")));
		Assert.Throws<FileNotFoundException>(() => payload!.CreateStartInfo(Path.Combine(directory, "missing-dotnet"), workspace, Path.Combine(directory, "logs")));
	}

	[Fact]
	public void AuditsKnownReviewRequiredAssembliesWithoutMakingALicenseConclusion()
	{
		WritePayload("osx-arm64");
		var telemetry = Path.Combine(directory, "server", "osx-arm64", "Microsoft.VisualStudio.Telemetry.dll");
		var ordinary = Path.Combine(directory, "server", "osx-arm64", "Microsoft.CodeAnalysis.Razor.Workspaces.dll");
		File.WriteAllText(telemetry, string.Empty);
		File.WriteAllText(ordinary, string.Empty);
		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out var payload, out var reason), reason);

		var audit = RazorLanguageServerPayloadAudit.Inspect(payload!);

		Assert.True(audit.RequiresLicenseReview);
		Assert.Equal(new[] { "server/osx-arm64/Microsoft.VisualStudio.Telemetry.dll" }, audit.ReviewRequiredAssemblies);
	}

	[Fact]
	public void PassesTheDeclaredRazorExtensionAndDesignTimeTargetsToTheLaunch()
	{
		var entryPoint = WritePayload("osx-arm64", withExtension: true);
		var dotnet = Path.Combine(directory, "selected-dotnet");
		File.WriteAllText(dotnet, string.Empty);
		var workspace = Path.Combine(directory, "workspace");
		Directory.CreateDirectory(workspace);

		Assert.True(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out var payload, out var reason), reason);
		var start = payload!.CreateStartInfo(dotnet, workspace, Path.Combine(directory, "logs"), 7);

		var extension = Path.Combine(directory, "extensions", "osx-arm64", "Microsoft.VisualStudioCode.RazorExtension.dll");
		var targets = Path.Combine(directory, "server", "osx-arm64", "Targets", "Microsoft.CSharpExtension.DesignTime.targets");
		Assert.Equal(new[] {
			"exec", entryPoint, "--stdio", "--telemetryLevel", "off",
			"--extension", extension, "--csharpDesignTimePath", targets,
			"--autoLoadProjects", "7", "--extensionLogDirectory", Path.Combine(directory, "logs")
		}, start.ArgumentList);
		Assert.Equal(extension, payload.RazorExtension);
	}

	[Theory]
	[InlineData("""\"extension\": \"extensions/osx-arm64/Microsoft.VisualStudioCode.RazorExtension.dll\",""", "both")]
	[InlineData("""\"designTimeTargets\": \"server/osx-arm64/Targets/Microsoft.CSharpExtension.DesignTime.targets\",""", "both")]
	[InlineData("""\"extension\": \"server/osx-arm64/roslyn-language-server.dll\", \"designTimeTargets\": \"server/osx-arm64/Targets/Microsoft.CSharpExtension.DesignTime.targets\",""", "escapes")]
	[InlineData("""\"extension\": \"extensions/osx-arm64/../../server/osx-arm64/roslyn-language-server.dll\", \"designTimeTargets\": \"server/osx-arm64/Targets/Microsoft.CSharpExtension.DesignTime.targets\",""", "escapes")]
	[InlineData("""\"extension\": \"extensions/osx-arm64/Microsoft.VisualStudioCode.RazorExtension.dll\", \"designTimeTargets\": \"server/osx-arm64/../../outside.targets\",""", "escape")]
	[InlineData("""\"extension\": 5, \"designTimeTargets\": \"server/osx-arm64/Targets/Microsoft.CSharpExtension.DesignTime.targets\",""", "non-empty string")]
	[InlineData("""\"extension\": \"extensions/osx-arm64/Missing.dll\", \"designTimeTargets\": \"server/osx-arm64/Targets/Microsoft.CSharpExtension.DesignTime.targets\",""", "not found")]
	public void RejectsAnInconsistentOrEscapingRazorExtensionDeclaration(string fields, string expectedReason)
	{
		WritePayload("osx-arm64", withExtension: true);
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName),
			"{ \"schemaVersion\": 1, \"release\": \"test\", \"artifactSha256\": \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\", "
			+ "\"rids\": { \"osx-arm64\": { \"entryPoint\": \"server/osx-arm64/roslyn-language-server.dll\", " + fields.Replace("\\\"", "\"")
			+ " \"arguments\": [\"--stdio\", \"--telemetryLevel\", \"off\"] } } }");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.Contains(expectedReason, reason, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void RejectsRawExtensionArgumentsSoTheyCannotBypassTheDeclaredFields()
	{
		WritePayload("osx-arm64");
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName),
			"{ \"schemaVersion\": 1, \"release\": \"test\", \"artifactSha256\": \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\", "
			+ "\"rids\": { \"osx-arm64\": { \"entryPoint\": \"server/osx-arm64/roslyn-language-server.dll\", "
			+ "\"arguments\": [\"--stdio\", \"--telemetryLevel\", \"off\", \"--extension\", \"/tmp/evil.dll\"] } } }");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.Contains("extension", reason, StringComparison.OrdinalIgnoreCase);
	}

	string WritePayload(string rid, bool withExtension = false)
	{
		var relativeEntryPoint = $"server/{rid}/roslyn-language-server.dll";
		var entryPoint = Path.Combine(directory, relativeEntryPoint.Replace('/', Path.DirectorySeparatorChar));
		Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
		File.WriteAllText(entryPoint, string.Empty);
		if (withExtension) {
			var extension = Path.Combine(directory, "extensions", rid, "Microsoft.VisualStudioCode.RazorExtension.dll");
			var targets = Path.Combine(directory, "server", rid, "Targets", "Microsoft.CSharpExtension.DesignTime.targets");
			Directory.CreateDirectory(Path.GetDirectoryName(extension)!);
			Directory.CreateDirectory(Path.GetDirectoryName(targets)!);
			File.WriteAllText(extension, string.Empty);
			File.WriteAllText(targets, string.Empty);
		}
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName), Manifest(rid, relativeEntryPoint, withExtension));
		return entryPoint;
	}

	static string Manifest(string rid, string entryPoint, bool withExtension = false) => $$"""
	{
	  "schemaVersion": 1,
	  "release": "test-release",
	  "artifactSha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
	  "rids": {
	    "{{rid}}": {
	      "entryPoint": "{{entryPoint}}",
	      {{(withExtension ? $"\"extension\": \"extensions/{rid}/Microsoft.VisualStudioCode.RazorExtension.dll\", \"designTimeTargets\": \"server/{rid}/Targets/Microsoft.CSharpExtension.DesignTime.targets\"," : "")}}
	      "arguments": ["--stdio", "--telemetryLevel", "off"]
	    }
	  }
	}
	""";

	[Theory]
	[InlineData("""["--stdio", "--telemetryLevel", "off", "--telemetryLevel", "all"]""")]
	[InlineData("""["--stdio", "--telemetryLevel", "off", "--telemetryLevel=all"]""")]
	public void RejectsASecondTelemetryOptionThatCouldReEnableIt(string arguments)
	{
		var entryPoint = Path.Combine(directory, "server", "osx-arm64", "roslyn-language-server.dll");
		Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
		File.WriteAllText(entryPoint, string.Empty);
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName),
			"{ \"schemaVersion\": 1, \"release\": \"test\", \"artifactSha256\": \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\", "
			+ "\"rids\": { \"osx-arm64\": { \"entryPoint\": \"server/osx-arm64/roslyn-language-server.dll\", \"arguments\": " + arguments + " } } }");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.Contains("telemetry", reason, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void ReportsAMalformedEntryPointPathInsteadOfThrowing()
	{
		File.WriteAllText(Path.Combine(directory, RazorLanguageServerPayload.ManifestFileName),
			"{ \"schemaVersion\": 1, \"release\": \"test\", \"artifactSha256\": \"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\", "
			+ "\"rids\": { \"osx-arm64\": { \"entryPoint\": \"server/osx-arm64/bad\\u0000name.dll\", \"arguments\": [\"--stdio\", \"--telemetryLevel\", \"off\"] } } }");

		Assert.False(RazorLanguageServerPayload.TryLoad(directory, "osx-arm64", out _, out var reason));
		Assert.False(string.IsNullOrEmpty(reason));
	}

	[Fact]
	public void ReportsAMalformedPayloadRootInsteadOfThrowing()
	{
		Assert.False(RazorLanguageServerPayload.TryLoad(directory + "\0bad", "osx-arm64", out _, out var reason));
		Assert.False(string.IsNullOrEmpty(reason));
	}

	[Fact]
	public void LoadsTheManifestThatTheBuildTargetDeployedFromTheRealPackage()
	{
		// Walks up to the repository root; the deployed folder exists only after a build with RoslynLanguageServerVersion set.
		var root = AppContext.BaseDirectory;
		while (root != null && !File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx")))
			root = Path.GetDirectoryName(root);
		var deployed = root == null ? null : Path.Combine(root, "AddIns", "LanguageServices", "RazorLanguageServer");
		Assert.SkipUnless(deployed != null && File.Exists(Path.Combine(deployed, RazorLanguageServerPayload.ManifestFileName)),
			"No deployed Razor language-server payload (RoslynLanguageServerVersion empty or AspNetCore not built).");
		var rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
		var manifestRid = File.ReadAllText(Path.Combine(deployed!, RazorLanguageServerPayload.ManifestFileName));
		Assert.SkipUnless(manifestRid.Contains($"\"{rid}\""), $"The deployed manifest does not carry the test host RID '{rid}'.");

		Assert.True(RazorLanguageServerPayload.TryLoad(deployed!, rid, out var payload, out var reason), reason);
		Assert.True(File.Exists(payload.EntryPoint));
		// The Razor extension is loaded from its own directory (see RazorLanguageServerPayload.RazorExtension).
		Assert.NotNull(payload.RazorExtension);
		Assert.True(File.Exists(payload.RazorExtension));
		Assert.NotEqual(Path.GetDirectoryName(payload.EntryPoint), Path.GetDirectoryName(payload.RazorExtension));
		// The deployed payload must come from the pinned package: a stale folder from an older pin must not pass.
		var pin = System.Xml.Linq.XDocument.Load(Path.Combine(root!, "Directory.Packages.props"))
			.Descendants("RoslynLanguageServerVersion").Single().Value;
		Assert.Equal(pin, payload.Release);
	}
}
