using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class NodeScriptRunnerTests : IDisposable
{
	readonly string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "NodeRunner-" + Guid.NewGuid().ToString("N")));

	public NodeScriptRunnerTests()
	{
		Directory.CreateDirectory(root);
		SD.InitializeForUnitTests();
	}

	public void Dispose()
	{
		SD.TearDownForUnitTests();
		try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
	}

	NodeProject Project(string packageJson, string lockFile = null)
	{
		File.WriteAllText(Path.Combine(root, "package.json"), packageJson);
		if (lockFile != null)
			File.WriteAllText(Path.Combine(root, lockFile), "");
		return NodeProject.Load(root);
	}

	static string Finder(string manager) => "/bin/" + manager;

	[Fact]
	public void ScriptCommand_UsesThePackageManagerOfTheProject()
	{
		var project = Project("{\"scripts\":{\"build\":\"tsc\"}}", "pnpm-lock.yaml");
		var command = NodeScriptRunner.CreateScriptCommand(project, "build", Finder);
		Assert.Equal(new[] { "run", "build" }, command.Arguments.Skip(command.Arguments.Count - 2).ToArray());
		Assert.EndsWith("pnpm", command.Arguments.Concat(new[] { command.Program }).First(a => a.EndsWith("pnpm")));
		Assert.Equal(root, command.WorkingDirectory);
		Assert.Equal("pnpm run build", command.Description);
	}

	[Fact]
	public void ScriptCommand_ForAnUnknownScript_Throws_AndForMissingTooling_IsNull()
	{
		var project = Project("{\"scripts\":{\"build\":\"tsc\"}}");
		Assert.Throws<ArgumentException>(() => NodeScriptRunner.CreateScriptCommand(project, "deploy", Finder));
		Assert.Null(NodeScriptRunner.CreateScriptCommand(project, "build", _ => null));
	}

	[Fact]
	public void ScriptNames_AreArguments_NotShellText()
	{
		// A script name can contain shell metacharacters; it is passed as one argument, never joined into a command line.
		var project = Project("{\"scripts\":{\"a; rm -rf ~\":\"echo\"}}");
		var command = NodeScriptRunner.CreateScriptCommand(project, "a; rm -rf ~", Finder);
		Assert.Contains("a; rm -rf ~", command.Arguments);
	}

	[Fact]
	public void DefaultCommand_PrefersStart_ThenDev_ThenMain()
	{
		Assert.Equal("npm run start", NodeScriptRunner.CreateDefaultCommand(Project("{\"scripts\":{\"dev\":\"x\",\"start\":\"y\"}}"), Finder).Description);
		Assert.Equal("npm run dev", NodeScriptRunner.CreateDefaultCommand(Project("{\"scripts\":{\"dev\":\"x\"}}"), Finder).Description);
		var main = NodeScriptRunner.CreateDefaultCommand(Project("{\"main\":\"dist/index.js\"}"), Finder, nodeExecutable: "/bin/node");
		Assert.Equal("/bin/node", main.Program);
		Assert.Equal(Path.Combine(root, "dist", "index.js"), main.Arguments.Single());
		Assert.Null(NodeScriptRunner.CreateDefaultCommand(Project("{}"), Finder, nodeExecutable: "/bin/node"));
	}

	[Fact]
	public async Task RunAsync_InRestrictedMode_ThrowsBeforeAnyProcessStarts()
	{
		string marker = Path.Combine(root, "ran.txt");
		var trust = new WorkspaceTrustService(Path.Combine(root, "config", "trust.json"), enabled: true);
		SD.Services.AddService(typeof(IWorkspaceTrustService), trust);
		trust.SetCurrentWorkspace(root); // never trusted
		var command = new NodeCommand("/usr/bin/touch", new[] { marker }, root, "touch");

		await Assert.ThrowsAsync<WorkspaceNotTrustedException>(() => NodeScriptRunner.RunAsync(command));

		Assert.False(File.Exists(marker));
	}
}
