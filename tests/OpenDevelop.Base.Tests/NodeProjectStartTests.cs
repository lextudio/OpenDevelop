using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>How F5 and Ctrl+F5 start a Node project (.nodeproj): NodeProjectStart.Plan, which the TypeScript add-in's launcher follows.</summary>
public sealed class NodeProjectStartTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("od-nodeproj-").FullName;
	const string Node = "/opt/node/bin/node";

	public void Dispose() => Directory.Delete(folder, true);

	NodeProject Package(string json)
	{
		File.WriteAllText(Path.Combine(folder, "package.json"), json);
		return NodeProject.Load(folder)!;
	}

	// launch.json is not the plan's: the launcher offers it to LaunchJsonDebugging first (covered by the integration journey).
	NodeProjectStartPlan Plan(string? startup, bool debug, NodeProject? project = null, bool canDebugNode = true,
		string? nodeToolsPath = null, bool isWindows = false)
		=> NodeProjectStart.Plan(folder, startup!, nodeToolsPath!, debug, project!, canDebugNode, Node, isWindows);

	[Fact]
	public void CtrlF5_RunsTheStartupCommandInTheTerminal()
	{
		var plan = Plan("npm run dev", debug: false, Package("""{ "main": "index.js", "scripts": { "dev": "vite" } }"""));

		Assert.Equal(NodeProjectStartKind.Terminal, plan.Kind);
		Assert.Equal("/bin/sh", plan.Terminal!.Executable);
		Assert.Equal(new[] { "-c", "npm run dev" }, plan.Terminal.Arguments);
		Assert.Equal(folder, plan.Terminal.WorkingDirectory);
		Assert.Null(plan.Message);
	}

	[Fact]
	public void F5_DebugsTheMainFileWithoutLaunchJson()
	{
		var plan = Plan("npm start", debug: true, Package("""{ "main": "app.js", "scripts": { "start": "node app.js" } }"""));

		Assert.Equal(NodeProjectStartKind.DebugNode, plan.Kind);
		Assert.Equal(Node, plan.Debug!.NodeExecutable);
		Assert.Equal(Path.Combine(folder, "app.js"), plan.Debug.Arguments[0]);
	}

	[Fact]
	public void F5_RunsTheStartupCommandAndSaysWhy_WhenNothingCanBeDebugged()
	{
		// A Vite front end without launch.json: "vite" is not a plain node program.
		var plan = Plan("npm run dev", debug: true, Package("""{ "scripts": { "dev": "vite" } }"""));

		Assert.Equal(NodeProjectStartKind.Terminal, plan.Kind);
		Assert.Contains("running without the debugger", plan.Message);
	}

	[Fact]
	public void F5_RunsWithoutTheDebugger_WhenNoDebuggerIsInstalled()
	{
		var plan = Plan("npm start", debug: true, Package("""{ "main": "app.js" }"""), canDebugNode: false);

		Assert.Equal(NodeProjectStartKind.Terminal, plan.Kind);
		Assert.Contains("No debugger", plan.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void NothingStarts_WithoutAStartupCommand(bool debug)
	{
		var plan = Plan("  ", debug, Package("""{ "scripts": { "build": "vite build" } }"""));

		Assert.Equal(NodeProjectStartKind.Nothing, plan.Kind);
		Assert.Contains("StartupCommand", plan.Message);
	}

	[Fact]
	public void Terminal_UsesCmdOnWindows()
	{
		var command = NodeProjectStart.CreateTerminalCommand(folder, "npm run dev", null!, isWindows: true);

		Assert.Equal("cmd.exe", command.Executable);
		Assert.Equal(new[] { "/d", "/c", "npm run dev" }, command.Arguments);
		Assert.Empty(command.Environment);
	}

	[Fact]
	public void Terminal_PutsNodeFirstOnPath()
	{
		string tools = Path.Combine(folder, "node-bin-" + Guid.NewGuid().ToString("N"));

		var command = NodeProjectStart.CreateTerminalCommand(folder, "npm start", tools, isWindows: false);

		Assert.StartsWith(tools + ":", command.Environment["PATH"] + ":");
		Assert.EndsWith(": npm start", command.Title);
	}

	[Theory]
	[InlineData(null, "/opt/node/bin/node", "/opt/node/bin")]
	[InlineData("", "/opt/node/bin/node", "/opt/node/bin")]
	[InlineData("/users/own/node", "/opt/node/bin/node", null)]
	[InlineData(null, null, null)]
	public void NodeToolsPath_IsPublishedOnlyWhenTheUserSetNone(string? existing, string? node, string? expected)
	{
		// The folder is the node executable's directory as this OS spells it (Windows uses back slashes).
		string? platformExpected = expected == null ? null : Path.GetDirectoryName(node);
		Assert.Equal(platformExpected, NodeProjectStart.NodeToolsPathToPublish(existing!, node!));
	}
}
