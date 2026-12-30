using ICSharpCode.SharpDevelop.Project.Sdk;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class VisualStudioBuildToolsTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("od-vs").FullName;

	public void Dispose() => Directory.Delete(root, true);

	string Install(string name, bool cpp = false)
	{
		string folder = Path.Combine(root, name), bin = Path.Combine(folder, "MSBuild", "Current", "Bin");
		Directory.CreateDirectory(bin);
		File.WriteAllText(Path.Combine(bin, "MSBuild.exe"), "");
		if (cpp)
			Directory.CreateDirectory(Path.Combine(folder, "VC", "Tools", "MSVC"));
		return folder;
	}

	static string Entry(string path, string name, bool prerelease)
		=> "{\"installationPath\":" + System.Text.Json.JsonSerializer.Serialize(path) + ",\"displayName\":\"" + name + "\",\"isPrerelease\":" + (prerelease ? "true" : "false") + "}";

	[Fact]
	public void AReleaseComesBeforeANewerPreview_AndOneWithoutMSBuildIsLeftOut()
	{
		string json = "[" + string.Join(",", Entry(Install("Preview"), "Preview", true), Entry(Path.Combine(root, "None"), "None", false),
			Entry(Install("New", cpp: true), "New", false), Entry(Install("Old"), "Old", false)) + "]";

		var found = VisualStudioBuildTools.Parse(json);

		Assert.Equal(new[] { "New", "Old", "Preview" }, found.Select(installation => installation.Name));
		Assert.Equal(new[] { true, false, false }, found.Select(installation => installation.HasCpp));
		Assert.Equal("New", VisualStudioBuildTools.Choose(found, "").Name);
		Assert.Equal("Old", VisualStudioBuildTools.Choose(found, Path.Combine(root, "Old")).Name);
	}

	[Fact]
	public void ASelectedOneThatIsGoneIsNotReplaced()
	{
		var found = VisualStudioBuildTools.Parse("[" + Entry(Install("New"), "New", false) + "]");

		Assert.Throws<InvalidOperationException>(() => VisualStudioBuildTools.Choose(found, Path.Combine(root, "Gone")));
		Assert.Throws<InvalidOperationException>(() => VisualStudioBuildTools.Choose(VisualStudioBuildTools.Parse(null), ""));
	}

	[Fact]
	public void WithoutTheFSharpComponentAnFSharpProjectIsRefusedAndOthersAreNot()
	{
		string folder = Install("Build Tools");
		var without = VisualStudioBuildTools.Describe(folder);
		Assert.False(without.HasFSharp);
		var error = Assert.Throws<InvalidOperationException>(() => VisualStudioBuildTools.CheckLanguages(without, new[] { "build", "/a/App.fsproj", "--nologo" }));
		Assert.Contains("F#", error.Message);
		VisualStudioBuildTools.CheckLanguages(without, new[] { "build", "/a/App.csproj", "--nologo" });

		string component = Directory.CreateDirectory(Path.Combine(folder, "MSBuild", "Current", "Bin", "FSharp")).FullName;
		File.WriteAllText(Path.Combine(component, "Microsoft.FSharp.NetSdk.targets"), "");
		var with = VisualStudioBuildTools.Describe(folder);
		Assert.True(with.HasFSharp);
		VisualStudioBuildTools.CheckLanguages(with, new[] { "build", "/a/App.fsproj" });
	}

	DotNetSdkService.SdkChoice Choice(string version, bool pinned, params (string Version, string Needs)[] sdks)
	{
		foreach (var sdk in sdks) {
			string folder = Directory.CreateDirectory(Path.Combine(root, "sdk", sdk.Version)).FullName;
			File.WriteAllText(Path.Combine(folder, "minimumMSBuildVersion"), sdk.Needs);
		}
		return new DotNetSdkService.SdkChoice {
			Sdk = new DotNetSdkInfo { RootPath = root, DotnetExecutablePath = Path.Combine(root, "dotnet"), InstalledSdkVersions = sdks.Select(sdk => sdk.Version).ToArray() },
			Version = version, PinnedByGlobalJson = pinned,
		};
	}

	static readonly VisualStudioInstallation Tools = new() { Name = "VS", MSBuildVersion = new Version(18, 3, 1) };

	[Fact]
	public void AnSdkThatNeedsANewerMSBuildGivesWayToAnOlderOne_WhenTheProjectsAllowIt()
	{
		var sdks = new[] { ("9.0.100", "17.8.0"), ("10.0.100", "18.0.0"), ("11.0.101", "18.11.0") };

		Assert.Equal("10.0.100", VisualStudioBuildTools.SdkVersionFor(Tools, Choice("10.0.100", false, sdks), () => 10));
		Assert.Equal("10.0.100", VisualStudioBuildTools.SdkVersionFor(Tools, Choice("11.0.101", false, sdks), () => 10));
		var error = Assert.Throws<InvalidOperationException>(() => VisualStudioBuildTools.SdkVersionFor(Tools, Choice("11.0.101", false, sdks), () => 11));
		Assert.Contains("18.11.0", error.Message);
		Assert.Throws<InvalidOperationException>(() => VisualStudioBuildTools.SdkVersionFor(Tools, Choice("11.0.101", true, sdks), () => 10));
	}

	[Fact]
	public void OnlyAnotherSdkThanTheResolversOwnIsNamed()
	{
		var choice = Choice("11.0.101", false);

		Assert.DoesNotContain("DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER", VisualStudioBuildTools.EnvironmentFor(choice, "11.0.101").Keys);
		Assert.Equal("10.0.100", VisualStudioBuildTools.EnvironmentFor(choice, "10.0.100")["DOTNET_MSBUILD_SDK_RESOLVER_SDKS_VER"]);
	}

	[Theory]
	[InlineData("build a.csproj --nologo -m:1 --no-restore -p:X=1", "a.csproj -nologo -m:1 -p:X=1 -t:Build -v:m")]
	[InlineData("build a.csproj --no-incremental", "a.csproj -t:Rebuild -restore -nologo -m -v:m")]
	[InlineData("clean a.csproj -m:1", "a.csproj -m:1 -t:Clean -nologo -v:m")]
	[InlineData("restore a.sln --nologo", "a.sln -nologo -t:Restore -m -v:m")]
	[InlineData("msbuild a.proj --nologo -m:4 -t:Resolve -getItem:X", "a.proj -nologo -m:4 -t:Resolve -getItem:X -v:m")]
	[InlineData("publish a.csproj -c Release -r win-x64 --self-contained true --output C:\\out;1",
		"a.csproj -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -p:_CommandLineDefinedRuntimeIdentifier=true -p:SelfContained=true -p:_CommandLineDefinedSelfContained=true -p:PublishDir=C:/out%3B1/ -p:_CommandLineDefinedOutputPath=true -p:_IsPublishing=true -t:Publish -restore -nologo -m -v:m")]
	public void ACommandOfTheDotNetCliBecomesOneOfMSBuild(string dotnet, string msbuild)
	{
		Assert.Equal(msbuild.Split(' '), VisualStudioBuildTools.ToMSBuildArguments(dotnet.Split(' ')));
	}
}
