using System;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A <c>DebugRoslynComponent</c> launch profile starts the compiler on its target project with the source generator or
/// analyzer loaded: the profile is read apart from the <c>Project</c> ones, and the compiler's command line comes from MSBuild.
/// </summary>
public sealed class RoslynComponentLaunchTests : IDisposable
{
	readonly string _directory;

	public RoslynComponentLaunchTests()
	{
		_directory = Path.Combine(Path.GetTempPath(), "od-roslyn-component-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(_directory, "Properties"));
	}

	public void Dispose()
	{
		try { Directory.Delete(_directory, recursive: true); } catch { }
	}

	const string Settings = """
		{ "profiles": {
		    "Run": { "commandName": "Project" },
		    "First": { "commandName": "DebugRoslynComponent", "targetProject": "../App/App.csproj" },
		    "Second": { "commandName": "DebugRoslynComponent", "targetProject": "../Other/Other.vbproj", "environmentVariables": { "TRACE_IT": "1" } }
		} }
		""";

	[Fact]
	public void RoslynComponentProfiles_AreNotProjectProfiles_AndTheSelectedOneWins()
	{
		File.WriteAllText(LaunchSettingsProfile.GetPath(_directory), Settings);
		Assert.Equal(new[] { "Run" }, LaunchSettingsProfile.LoadAll(_directory).Select(p => p.Name));

		var first = LaunchSettingsProfile.LoadRoslynComponent(_directory, new Properties());
		Assert.Equal(("First", "../App/App.csproj"), (first.Name, first.TargetProject));

		var preferences = new Properties();
		preferences.Set(LaunchSettingsProfile.SelectedProfilePreferenceKey, "Second");
		var second = LaunchSettingsProfile.LoadRoslynComponent(_directory, preferences);
		Assert.Equal(("Second", "../Other/Other.vbproj"), (second.Name, second.TargetProject));
		Assert.Contains(second.EnvironmentVariables, v => v.Key == "TRACE_IT");

		// A selected Project profile is not a Roslyn component one: the first of those is taken.
		preferences.Set(LaunchSettingsProfile.SelectedProfilePreferenceKey, "Run");
		Assert.Equal("First", LaunchSettingsProfile.LoadRoslynComponent(_directory, preferences).Name);
	}

	[Fact]
	public void NoRoslynComponentProfile_GivesNone()
	{
		Assert.Null(LaunchSettingsProfile.LoadRoslynComponent(_directory, null));
		File.WriteAllText(LaunchSettingsProfile.GetPath(_directory), """{ "profiles": { "Run": { "commandName": "Project" } } }""");
		Assert.Null(LaunchSettingsProfile.LoadRoslynComponent(_directory, null));
	}

	[Fact]
	public void TheCommandLine_IsTheCscOrVbcItemList()
	{
		var (compiler, arguments) = RoslynComponentLaunch.ParseCommandLine(
			"""{ "Items": { "CscCommandLineArgs": [ { "Identity": "/noconfig" }, { "Identity": "/out:obj/App.dll" }, { "Identity": "Program.cs" } ], "VbcCommandLineArgs": [] } }""", "App.csproj");
		Assert.Equal("csc", compiler);
		Assert.Equal(new[] { "/noconfig", "/out:obj/App.dll", "Program.cs" }, arguments);

		(compiler, arguments) = RoslynComponentLaunch.ParseCommandLine(
			"""{ "Items": { "VbcCommandLineArgs": [ { "Identity": "/out:obj/Other.dll" } ] } }""", "Other.vbproj");
		Assert.Equal(("vbc", 1), (compiler, arguments.Count));
	}

	[Theory]
	[InlineData("")]
	[InlineData("error MSB1009: Project file does not exist.")]
	[InlineData("""{ "Items": { "CscCommandLineArgs": [] } }""")]
	public void NoCommandLine_IsAStartError(string output)
	{
		var error = Assert.Throws<ProjectStartException>(() => RoslynComponentLaunch.ParseCommandLine(output, "Lib.fsproj"));
		Assert.Contains("Lib.fsproj", error.Message);
	}

	[Fact]
	public void TheResponseFile_HasOneArgumentALine_WithoutNoConfig()
	{
		string path = Path.Combine(_directory, "obj", "c.rsp");
		RoslynComponentLaunch.WriteResponseFile(path, new[] { "/noconfig", "/features:\"A=;B\"", "\"/src/a b/Program.cs\"" });
		Assert.Equal("/features:\"A=;B\"\n\"/src/a b/Program.cs\"\n", File.ReadAllText(path));
	}

	[Fact]
	public void TheQuery_RunsTheCompileTargets_WithoutTheCompiler()
	{
		var arguments = RoslynComponentLaunch.QueryArguments("/w/App/App.csproj", "Release");
		Assert.Equal(new[] { "msbuild", "/w/App/App.csproj" }, arguments.Take(2));
		Assert.Contains("-p:Configuration=Release", arguments);
		Assert.Contains("-p:SkipCompilerExecution=true", arguments);
		Assert.Contains("-p:ProvideCommandLineArgs=true", arguments);
		Assert.Contains("-getItem:CscCommandLineArgs,VbcCommandLineArgs", arguments);
	}
}
