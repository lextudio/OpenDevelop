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
}
