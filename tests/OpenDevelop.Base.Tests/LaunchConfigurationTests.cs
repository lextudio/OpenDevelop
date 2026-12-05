using System;
using System.IO;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class LaunchConfigurationTests : IDisposable
{
	readonly string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Launch-" + Guid.NewGuid().ToString("N")));

	public LaunchConfigurationTests()
	{
		Directory.CreateDirectory(Path.Combine(root, ".vscode"));
		LaunchConfigurations.SelectedName = null;
	}

	public void Dispose()
	{
		LaunchConfigurations.SelectedName = null;
		try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	void Write(string json) => File.WriteAllText(LaunchConfigurations.PathOf(root), json);

	[Fact]
	public void CommentsAndTrailingCommas_AreAccepted_LikeInVsCode()
	{
		Write("""
			{
			  // the version is ignored
			  "version": "0.2.0",
			  "configurations": [
			    {
			      "type": "node", "request": "launch", "name": "Server",
			      "program": "${workspaceFolder}/src/server.js",
			      "args": ["--port", "3000",],
			      "env": { "MODE": "dev", "HOME_COPY": "${env:HOME}" },
			      "runtimeArgs": ["--require", "./setup.js"],
			      "cwd": "${workspaceFolder}/src",
			    },
			  ],
			}
			""");
		var config = Assert.Single(LaunchConfigurations.Load(root, out string error));
		Assert.Null(error);
		Assert.Equal("Server", config.Name);
		Assert.True(config.IsNode && config.IsLaunch);
		Assert.Equal(Path.Combine(root, "src", "server.js"), config.Program.Replace('/', Path.DirectorySeparatorChar));
		Assert.Equal(new[] { "--port", "3000" }, config.Args);
		Assert.Equal(new[] { "--require", "./setup.js" }, config.RuntimeArgs);
		Assert.Equal("dev", config.Env["MODE"]);
		Assert.Equal(Environment.GetEnvironmentVariable("HOME") ?? "", config.Env["HOME_COPY"]);
	}

	[Fact]
	public void MissingFile_IsEmpty_AndBrokenFile_ReportsAnError()
	{
		Assert.Empty(LaunchConfigurations.Load(root, out string error));
		Assert.Null(error);
		Write("{ \"configurations\": [ { ");
		Assert.Empty(LaunchConfigurations.Load(root, out error));
		Assert.StartsWith("launch.json:", error);
	}

	[Fact]
	public void Choose_PrefersTheSelectedConfiguration_ElseTheFirstRunnableOne()
	{
		Write("""
			{ "configurations": [
			  { "type": "node", "request": "attach", "name": "Attach", "port": 9229 },
			  { "type": "node", "request": "launch", "name": "A", "program": "a.js" },
			  { "type": "chrome", "request": "launch", "name": "B", "url": "http://localhost:5173" },
			  { "type": "python", "request": "launch", "name": "Unsupported", "program": "x.py" } ] }
			""");
		var all = LaunchConfigurations.Load(root, out _);
		Assert.Equal("A", LaunchConfigurations.Choose(all).Name);
		LaunchConfigurations.SelectedName = "B";
		Assert.Equal("B", LaunchConfigurations.Choose(all).Name);
		LaunchConfigurations.SelectedName = "Unsupported";
		Assert.Equal("A", LaunchConfigurations.Choose(all).Name);
		Assert.True(all.Single(c => c.Name == "B").IsBrowser);
	}

	[Fact]
	public void NodeConfiguration_BecomesADebugRequest_WithItsArgumentsEnvironmentAndWorkingDirectory()
	{
		Write("""
			{ "configurations": [ { "type": "node", "request": "launch", "name": "Server", "program": "${workspaceFolder}/server.js",
			  "args": ["x"], "runtimeArgs": ["--require", "./setup.js"], "env": { "A": "1" }, "cwd": "${workspaceFolder}/sub" } ] }
			""");
		File.WriteAllText(Path.Combine(root, "package.json"), "{}");
		var project = NodeProject.Load(root);
		var config = LaunchConfigurations.Load(root, out _).Single();
		var request = NodeScriptRunner.CreateLaunchRequest(project, config, "node");
		Assert.Equal(new[] { "--require", "./setup.js", Path.Combine(root, "server.js"), "x" }, request.Arguments.ToArray());
		Assert.Equal(Path.Combine(root, "sub"), request.WorkingDirectory);
		Assert.Equal("Server", request.Description);
		Assert.Equal("1", request.Environment["A"]);
	}
}
