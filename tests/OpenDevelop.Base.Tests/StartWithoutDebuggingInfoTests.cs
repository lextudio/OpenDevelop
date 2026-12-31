using System;
using System.Diagnostics;
using System.IO;

using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Run Without Debugging starts the program with Process.Start, as SharpDevelop did, instead of a
/// DAP noDebug session that put the IDE into the debugging state. A project's start info names its
/// managed .dll, so the launch must pick something executable, and it must keep the start info's
/// environment (the launch profile's variables).
/// </summary>
public sealed class StartWithoutDebuggingInfoTests : IDisposable
{
	readonly string _directory;

	public StartWithoutDebuggingInfoTests()
	{
		_directory = Path.Combine(Path.GetTempPath(), "od-start-nodebug-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(_directory);
	}

	public void Dispose()
	{
		try { Directory.Delete(_directory, recursive: true); } catch { }
	}

	string Touch(string name)
	{
		string path = Path.Combine(_directory, name);
		File.WriteAllBytes(path, Array.Empty<byte>());
		return path;
	}

	[Fact]
	public void InTheTerminal_ArgumentsAreSplit_AndOnlyTheOwnEnvironmentIsPassed()
	{
		var psi = new ProcessStartInfo("/work/App") { Arguments = "--name \"a b\" c", WorkingDirectory = "/work" };
		psi.Environment["OD_TEST_OWN"] = "1";

		var request = WindowsDebugger.CreateTerminalRequest(psi, "App");

		Assert.Equal("/work/App", request.Executable);
		Assert.Equal(["--name", "a b", "c"], request.Arguments);
		Assert.Equal("/work", request.WorkingDirectory);
		Assert.Equal("App", request.Title);
		Assert.Equal("OD_TEST_OWN", Assert.Single(request.Environment).Key);
	}

	[Fact]
	public void AProgramIsJudgedByTheAssemblyBesideIt()
	{
		// Off Windows the program of an SDK project is a native launcher without the header that says "console".
		string program = Touch("My.App");
		string dll = Touch("My.App.dll");
		Assert.Equal(dll, WindowsDebugger.ManagedAssemblyOf(program));
		string script = Touch("run.sh");
		Assert.Equal(script, WindowsDebugger.ManagedAssemblyOf(script));
	}

	[Fact]
	public void ManagedDll_RunsTheApphostBesideIt_WithTheEnvironmentKept()
	{
		string dll = Touch("App.dll");
		string apphost = Touch(OperatingSystem.IsWindows() ? "App.exe" : "App");
		var psi = new ProcessStartInfo(dll) { Arguments = "--x" };
		psi.Environment["DYLD_LIBRARY_PATH"] = "/opt/homebrew/lib";

		var result = WindowsDebugger.CreateStartWithoutDebuggingInfo(psi);

		Assert.Equal(apphost, result.FileName);
		Assert.Equal("--x", result.Arguments);
		Assert.False(result.UseShellExecute, "the environment only reaches the program without shell execute");
		Assert.Equal("/opt/homebrew/lib", result.Environment["DYLD_LIBRARY_PATH"]);
	}

	[Fact]
	public void ManagedDllWithoutApphost_RunsUnderTheProjectSdkHost()
	{
		string dll = Touch("App.dll");
		var psi = new ProcessStartInfo(dll) { Arguments = "--x" };
		psi.Environment["DOTNET_ROOT"] = "/sdk11";

		var result = WindowsDebugger.CreateStartWithoutDebuggingInfo(psi);

		Assert.Equal(Path.Combine("/sdk11", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), result.FileName);
		Assert.Equal("\"" + dll + "\" --x", result.Arguments);
		Assert.False(result.UseShellExecute);
	}

	[Fact]
	public void ManagedDllWithoutApphost_KeepsAnArgumentList()
	{
		string dll = Touch("App.dll");
		var psi = new ProcessStartInfo(dll);
		psi.ArgumentList.Add("a b");
		psi.Environment["DOTNET_ROOT"] = "/sdk11";
		Assert.Equal(new[] { dll, "a b" }, WindowsDebugger.CreateStartWithoutDebuggingInfo(psi).ArgumentList);
	}

	// A project session: the request's variables and arguments go over the launch profile's.
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ProjectSession_AppliesTheRequestOverTheLaunchProfile(bool withArguments)
	{
		Directory.CreateDirectory(Path.Combine(_directory, "Properties"));
		File.WriteAllText(Path.Combine(_directory, "Properties", "launchSettings.json"), """
			{ "profiles": { "http": { "commandName": "Project", "commandLineArgs": "--from profile", "applicationUrl": "http://localhost:5000",
			  "environmentVariables": { "A": "profile", "B": "profile" } } } }
			""");
		var psi = new ProcessStartInfo("App");
		DotNetStartBehavior.ApplySession(psi, _directory, LaunchSettingsProfile.Load(_directory), new(Path.Combine(_directory, "App.csproj")) {
			Arguments = withArguments ? new[] { "x y" } : null,
			Environment = new System.Collections.Generic.Dictionary<string, string> { ["A"] = "request", ["ASPNETCORE_URLS"] = "http://localhost:6000" },
		});
		Assert.Equal(("request", "profile", "http://localhost:6000", "http"),
			(psi.Environment["A"], psi.Environment["B"], psi.Environment["ASPNETCORE_URLS"], psi.Environment["DOTNET_LAUNCH_PROFILE"]));
		Assert.Equal(withArguments ? "" : "--from profile", psi.Arguments);
		Assert.Equal(withArguments ? new[] { "x y" } : Array.Empty<string>(), psi.ArgumentList);
	}

	[Fact]
	public void NativeProgram_IsStartedAsIs()
	{
		string exe = Touch("Tool.bin");
		var result = WindowsDebugger.CreateStartWithoutDebuggingInfo(new ProcessStartInfo(exe));
		Assert.Equal(exe, result.FileName);
		Assert.False(result.UseShellExecute);
	}

	[Fact]
	public void StartUrl_GoesToTheShell()
	{
		var result = WindowsDebugger.CreateStartWithoutDebuggingInfo(new ProcessStartInfo("http://localhost:5000"));
		Assert.Equal("http://localhost:5000", result.FileName);
		Assert.True(result.UseShellExecute, "a URL opens in the browser through the shell");
	}

	[Fact]
	public void ConsoleWindow_WaitsForAKey_AndTheProgramGetsItsOwnStart()
	{
		var psi = new ProcessStartInfo(Path.Combine(_directory, "A & 100%.exe")) { WorkingDirectory = _directory, ArgumentList = { "a b", "x&y" } };
		psi.Environment["OD_PROFILE"] = "value";
		var start = WindowsDebugger.KeepConsoleOpen(psi);
		Assert.EndsWith("cmd.exe", start.FileName);
		Assert.Equal("/d /v:on /s /c \"\"!OD_PROGRAM!\" !OD_ARGUMENTS! & echo. & pause\"", start.Arguments);
		Assert.Equal((psi.FileName, "\"a b\" x&y", "value", _directory),
			(start.Environment["OD_PROGRAM"], start.Environment["OD_ARGUMENTS"], start.Environment["OD_PROFILE"], start.WorkingDirectory));
		Assert.EndsWith("\"\"!OD_PROGRAM!\" & echo. & pause\"", WindowsDebugger.KeepConsoleOpen(new ProcessStartInfo(psi.FileName)).Arguments);

		var network = new ProcessStartInfo(psi.FileName) { WorkingDirectory = @"\\server\share" };
		Assert.Same(network, WindowsDebugger.KeepConsoleOpen(network));
	}

	/// <summary>Where the IDE starts no processes, a registered starter gets the same program, arguments and environment.</summary>
	[Fact]
	public void AStarter_GetsTheSameStart()
	{
		string exe = Touch("Tool.bin");
		var psi = new ProcessStartInfo(exe) { Arguments = "\"a \\\"b\\\"\" plain", WorkingDirectory = _directory };
		psi.Environment["OD_PROFILE"] = "value";
		var start = WindowsDebugger.CreateProgramStart(WindowsDebugger.CreateStartWithoutDebuggingInfo(psi));
		Assert.Equal(exe, start.Executable);
		Assert.Equal(new[] { "a \"b\"", "plain" }, start.Arguments);
		Assert.Equal(psi.Arguments, start.WindowsArguments);
		Assert.Equal(_directory, start.WorkingDirectory);
		Assert.Contains(start.Environment!, pair => pair.Key == "OD_PROFILE" && pair.Value == "value");
		Assert.Equal(psi.Environment.Count, System.Linq.Enumerable.Count(start.Environment!));
		Assert.Equal(ICSharpCode.SharpDevelop.ProgramOutput.None, start.Output);
		Assert.False(start.RedirectInput);
	}

	[Fact]
	public void AStarter_GetsAnArgumentListAsItIs()
	{
		var psi = new ProcessStartInfo(Touch("Tool.bin")) { ArgumentList = { "two words", "" } };
		var start = WindowsDebugger.CreateProgramStart(psi);
		Assert.Equal(new[] { "two words", "" }, start.Arguments);
		Assert.Null(start.WindowsArguments);
	}
}
