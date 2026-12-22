using System;
using System.Collections.Generic;
using ICSharpCode.SharpDevelop.Debugging;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The host checks an extension's debug adapter launch itself, whatever the extension's library did.</summary>
public sealed class DebugAdapterRequestTests
{
	static readonly string Python = OperatingSystem.IsWindows() ? @"C:\env\python.exe" : "/env/bin/python";

	static DebugAdapterRequest Valid() => new("Python: app.py", Python, new[] { "-m", "debugpy.adapter" }, "{\"program\":\"app.py\"}") {
		AdapterId = "python",
		BreakpointExtensions = new[] { ".py" },
	};

	[Fact]
	public void ValidLaunch_Passes()
	{
		Valid().Validate();
		(Valid() with { Request = "attach", Environment = new Dictionary<string, string> { ["A"] = "" } }).Validate();
	}

	public static TheoryData<string> Invalid => new() { "name", "relative", "args", "request", "adapter", "cwd", "env", "ext", "json", "array" };

	[Theory]
	[MemberData(nameof(Invalid))]
	public void InvalidLaunch_IsRefused(string what)
	{
		var request = what switch {
			"name" => Valid() with { Name = " " },
			"relative" => Valid() with { Executable = "python" },
			"args" => Valid() with { Arguments = new string[] { null } },
			"request" => Valid() with { Request = "run" },
			"adapter" => Valid() with { AdapterId = "" },
			"cwd" => Valid() with { WorkingDirectory = "relative" },
			"env" => Valid() with { Environment = new Dictionary<string, string> { [""] = "x" } },
			"ext" => Valid() with { BreakpointExtensions = new[] { "py" } },
			"json" => Valid() with { Configuration = "{" },
			_ => Valid() with { Configuration = "[1]" },
		};
		Assert.Throws<ArgumentException>(request.Validate);
	}

	static DotNetDebugRequest Elsewhere() => new("App", Python, new[] { "run", "-v", "${adapterFolder}:/dbg:ro", "image" }, "/dbg/", "/app/App.dll");

	[Fact]
	public void ADotNetProgramElsewhere_GetsTheAdapterAtTheEndOfTheCommand()
	{
		Elsewhere().Validate();
		Assert.Equal(new[] { "run", "-v", "/ide/Debugger:/dbg:ro", "image", "dotnet", "/dbg/SharpDbg.Cli.dll", "--interpreter=vscode" },
			Elsewhere().AdapterCommand("/ide/Debugger", "SharpDbg.Cli.dll"));
	}

	[Theory]
	[InlineData("name")]
	[InlineData("relative")]
	[InlineData("args")]
	[InlineData("folder")]
	[InlineData("program")]
	[InlineData("project")]
	[InlineData("env")]
	public void InvalidDotNetLaunch_IsRefused(string what)
	{
		var request = what switch {
			"name" => Elsewhere() with { Name = "" },
			"relative" => Elsewhere() with { Executable = "container" },
			"args" => Elsewhere() with { ProgramArguments = new string[] { null } },
			"folder" => Elsewhere() with { AdapterFolder = "" },
			"program" => Elsewhere() with { Program = " " },
			"project" => Elsewhere() with { ProjectPath = "App.csproj" },
			_ => Elsewhere() with { Environment = new Dictionary<string, string> { ["A"] = null } },
		};
		Assert.Throws<ArgumentException>(request.Validate);
	}

	static DotNetAttachRequest Running() => new("App", Python, new[] { "exec", "-i", "-u", "1654", "app" }, "/opt/dbg/", 7);

	[Fact]
	public void ARunningDotNetProgramElsewhere_GetsTheAdapterAtTheEndOfTheCommand()
	{
		Running().Validate();
		Assert.Equal(new[] { "exec", "-i", "-u", "1654", "app", "dotnet", "/opt/dbg/SharpDbg.Cli.dll", "--interpreter=vscode" },
			Running().AdapterCommand("/ide/Debugger", "SharpDbg.Cli.dll"));
	}

	[Theory]
	[InlineData("name")]
	[InlineData("relative")]
	[InlineData("args")]
	[InlineData("folder")]
	[InlineData("process")]
	public void InvalidDotNetAttach_IsRefused(string what)
	{
		var request = what switch {
			"name" => Running() with { Name = "" },
			"relative" => Running() with { Executable = "container" },
			"args" => Running() with { Arguments = new string[] { null } },
			"folder" => Running() with { AdapterFolder = "" },
			_ => Running() with { ProcessId = 0 },
		};
		Assert.Throws<ArgumentException>(request.Validate);
	}
}
