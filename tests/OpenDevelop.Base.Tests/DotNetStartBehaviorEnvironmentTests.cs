using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A launched application must not inherit the IDE's own .NET host environment.
///
/// build/common.psm1's Set-DotNetEnv exports DOTNET_ROOT and a set of MSBuild* variables so that
/// SharpDevelop's IN-PROCESS MSBuild hosting resolves the right SDK. ProcessStartInfo inherits the
/// parent environment, so those leaked into every app the IDE started. On a machine with both an
/// ARM64 and an x64 .NET installed that is not merely untidy, it is fatal: OpenDevelop runs ARM64,
/// so DOTNET_ROOT points at the ARM64 install, and an x64 apphost sent there dies before Main with
///
///     Failed to load [...\host\fxr\...\hostfxr.dll], HRESULT: 0x800700C1
///       - Ensure the library matches the current process architecture: x64
///
/// printed to the IDE's stdout, where no user sees it. Hot Reload reported a successful build and
/// simply never showed a window.
///
/// These assertions are architecture-independent on purpose: the variables must be absent whatever
/// machine the suite runs on, because an apphost that resolves the runtime its normal way always
/// picks the install matching its own bitness.
/// </summary>
public sealed class DotNetStartBehaviorEnvironmentTests : IDisposable
{
	static readonly string[] MustNotLeak =
	{
		"DOTNET_ROOT",
		"DOTNET_HOST_PATH",
		"MSBuildSDKsPath",
		"MSBuildExtensionsPath",
		"MSBUILDADDITIONALSDKRESOLVERSFOLDER_NET",
		"MSBUILD_NUGET_PATH",
		"MSBuildEnableWorkloadResolver",
	};

	readonly Dictionary<string, string?> _saved = new();
	readonly string _directory;
	readonly string _program;

	public DotNetStartBehaviorEnvironmentTests()
	{
		foreach (var name in MustNotLeak) {
			_saved[name] = Environment.GetEnvironmentVariable(name);
			// A value the IDE would plausibly have set, so the test fails loudly if the variable
			// is merely inherited rather than removed.
			Environment.SetEnvironmentVariable(name, "/opendevelop/test/" + name);
		}

		_directory = Path.Combine(Path.GetTempPath(), "od-startinfo-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_directory);
		_program = Path.Combine(_directory, "FakeApp.exe");
		File.WriteAllBytes(_program, Array.Empty<byte>());
	}

	public void Dispose()
	{
		foreach (var pair in _saved)
			Environment.SetEnvironmentVariable(pair.Key, pair.Value);
		try { Directory.Delete(_directory, recursive: true); } catch { }
	}

	[Fact]
	public void CreateStartInfo_DoesNotPropagateTheIdeHostEnvironment()
	{
		var psi = DotNetStartBehavior.CreateStartInfo(_program, _directory, string.Empty, string.Empty);

		foreach (var name in MustNotLeak) {
			Assert.False(psi.Environment.ContainsKey(name),
				$"{name} must not reach the launched application; it is the IDE's own MSBuild/host setting.");
		}
	}

	[Fact]
	public void CreateStartInfo_LeavesPathAlone()
	{
		// PATH is deliberately NOT scrubbed: an application may depend on it, and its ordering only
		// matters to a child that shells out to `dotnet` itself. Pinning this keeps a future
		// "clean the environment" change from quietly breaking launched apps.
		var psi = DotNetStartBehavior.CreateStartInfo(_program, _directory, string.Empty, string.Empty);

		Assert.True(psi.Environment.ContainsKey("PATH") || psi.Environment.ContainsKey("Path"),
			"PATH must still be inherited by the launched application.");
	}

	const string Net10App = """{ "runtimeOptions": { "tfm": "net10.0", "framework": { "name": "Microsoft.NETCore.App", "version": "10.0.0" } } }""";

	/// <summary>
	/// The SDK of Options builds a program, so the program must also start with that SDK's runtime: seen with a net10.0 program, the
	/// .NET 10 SDK of dotnetup in Options and only .NET 11 in the machine-wide folder ("You must install or update .NET").
	/// </summary>
	[Theory]
	[InlineData(Net10App, "10.0.3", true)]
	[InlineData(Net10App, "10.0.0", true)]
	[InlineData(Net10App, "11.0.1", false)] // the machine-wide install may have .NET 10
	[InlineData("""{ "runtimeOptions": { "framework": { "name": "Microsoft.NETCore.App", "version": "10.0.5" } } }""", "10.0.3", false)]
	[InlineData("""{ "runtimeOptions": { "frameworks": [ { "name": "Microsoft.NETCore.App", "version": "10.0.0" }, { "name": "Microsoft.AspNetCore.App", "version": "10.0.0" } ] } }""", "10.0.3", false)]
	[InlineData("""{ "runtimeOptions": { "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "10.0.3" } ] } }""", "10.0.3", false)] // self-contained
	[InlineData("{ broken", "10.0.3", false)]
	[InlineData(null, "10.0.3", false)] // not built
	public void AProgramGetsTheRootOfTheIdesSdk_WhenItWouldNotFindItsRuntimeThere(string? runtimeConfig, string runtime, bool expected)
	{
		string root = Path.Combine(_directory, "dotnet");
		Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", runtime));
		string program = Path.Combine(_directory, "Program.dll");
		if (runtimeConfig != null)
			File.WriteAllText(Path.ChangeExtension(program, ".runtimeconfig.json"), runtimeConfig);

		Assert.Equal(expected, DotNetStartBehavior.RunsOnlyWithRoot(new DotNetSdkInfo { RootPath = root, Origin = DotNetSdkOrigin.Custom }, program));
	}

	/// <summary>Such a program has no extension on macOS and Linux, where ".App" of "My.App" was taken for one.</summary>
	[Theory]
	[InlineData("My.App")]
	[InlineData("My.App.dll")]
	[InlineData("My.App.exe")]
	public void AProgramWithADotInItsName_GetsTheRootToo(string name)
	{
		string root = Path.Combine(_directory, "dotnet");
		Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.3"));
		File.WriteAllText(Path.Combine(_directory, "My.App.runtimeconfig.json"), Net10App);

		Assert.True(DotNetStartBehavior.RunsOnlyWithRoot(new DotNetSdkInfo { RootPath = root, Origin = DotNetSdkOrigin.Custom }, Path.Combine(_directory, name)));
	}

	[Theory]
	[InlineData("My.App", ".pdb", "My.App.pdb")]
	[InlineData("My.App.dll", ".pdb", "My.App.pdb")]
	[InlineData("My.App.EXE", ".deps.json", "My.App.deps.json")]
	[InlineData("App", ".pdb", "App.pdb")]
	[InlineData("My.App.dll", "", "My.App")]
	[InlineData("", ".pdb", "")]
	public void AFileBesideTheOutput_KeepsTheWholeName(string output, string extension, string expected)
		=> Assert.Equal(expected, CompilableProject.GetFileBesideOutput(output, extension));

	[Fact]
	public void TheInstallersFolders_AreFoundWithoutHelp_AFolderInTheHomeIsNot()
	{
		string install = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")
			: OperatingSystem.IsMacOS() ? "/usr/local/share/dotnet" : "/usr/share/dotnet";

		Assert.True(DotNetStartBehavior.IsMachineWide(install));
		Assert.True(DotNetStartBehavior.IsMachineWide(install + Path.DirectorySeparatorChar));
		Assert.True(DotNetStartBehavior.IsMachineWide(Path.Combine(install, "x64")));
		Assert.False(DotNetStartBehavior.IsMachineWide(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet")));
	}

	/// <summary>An x64 program dies on the hostfxr of an ARM64 root.</summary>
	[Theory]
	[InlineData(true, true)]
	[InlineData(false, false)]
	public void AProgramOfAnotherArchitecture_KeepsLookingByItself(bool same, bool expected)
	{
		string root = Path.Combine(_directory, "dotnet"), program = Path.Combine(_directory, "Program.dll");
		Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.3"));
		File.WriteAllText(Path.ChangeExtension(program, ".runtimeconfig.json"), Net10App);
		string apphost = Path.ChangeExtension(program, OperatingSystem.IsWindows() ? ".exe" : null)!;
		File.Copy(Environment.ProcessPath!, apphost);
		var own = DotNetSdkService.DetectHostArchitecture(apphost)!.Value;
		var other = own == Architecture.X64 ? Architecture.Arm64 : Architecture.X64;

		Assert.Equal(expected, DotNetStartBehavior.RunsOnlyWithRoot(
			new DotNetSdkInfo { RootPath = root, Origin = DotNetSdkOrigin.Custom, Architecture = same ? own : other }, program));
	}

	/// <summary>The SDK's UseAppHost=false leaves only the .dll of a program; a .NET Framework program is an .exe whatever that says.</summary>
	[Theory]
	[InlineData("false", ".NETCoreApp", true)]
	[InlineData("False", ".NETCoreApp", true)]
	[InlineData("true", ".NETCoreApp", false)]
	[InlineData("", ".NETCoreApp", false)]
	[InlineData(null, null, false)]
	[InlineData("false", ".NETFramework", false)]
	public void AProgramHasNoLauncher_OnlyWhenTheSdkIsToldSo(string? useAppHost, string? framework, bool expected)
		=> Assert.Equal(expected, CompilableProject.HasNoLauncher(useAppHost!, framework!));
}
