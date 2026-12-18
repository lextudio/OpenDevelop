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
}
