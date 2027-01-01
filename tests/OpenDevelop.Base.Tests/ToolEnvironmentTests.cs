using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.VisualStudio.Threading;
using OpenDevelop.Extensibility.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>From an extension's record, through the IDE's debugger, to the environment of the command that it starts.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class ToolEnvironmentTests : IDisposable
{
	readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("od-tool-environment");
	// The command never runs the adapter, but its place is asked for. CI has none beside the test program. The folder is taken away again:
	// XsgHotReloadEndToEndTests puts a link to the real one in its place, and only where there is nothing.
	readonly DirectoryInfo? ownAdapterFolder;

	public ToolEnvironmentTests()
	{
		SD.InitializeForUnitTests();
		string place = Path.Combine(AppContext.BaseDirectory, "Debugger");
		if (DapSession.FindAdapter() == null && !Directory.Exists(place)) {
			ownAdapterFolder = Directory.CreateDirectory(place);
			File.WriteAllBytes(Path.Combine(ownAdapterFolder.FullName, "SharpDbg.Cli.dll"), []);
		}
		SD.Services.AddService(typeof(IProjectService), FileChangeWatcherTests.Answering<IProjectService>.Create((_, _) => null)); // no solution
		SD.Services.AddService(typeof(IWorkbench), FileChangeWatcherTests.Answering<IWorkbench>.Create((_, _) => null));
		SD.Services.AddService(typeof(IOutputPad), FileChangeWatcherTests.Answering<IOutputPad>.Create((_, _) => null));
		// There is no window: what is meant for its thread runs at once.
		var context = new JoinableTaskContext();
		SD.Services.AddService(typeof(IMessageLoop), FileChangeWatcherTests.Answering<IMessageLoop>.Create((name, arguments)
			=> name == "get_JoinableTaskContext" ? context : (arguments.FirstOrDefault() as Delegate)?.DynamicInvoke()));
	}

	public void Dispose()
	{
		DebugAdapters.Starter = null;
		DebugAdapters.DotNetStarter = null;
		DebugAdapters.DotNetAttacher = null;
		DebugAdapters.DotNetAdapterPreparer = null;
		SD.TearDownForUnitTests();
		directory.Delete(true);
		ownAdapterFolder?.Delete(true);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TheCommandGetsIt_OnTopOfTheIdesOwn(bool attach)
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The command is a shell script.");
		string seen = Path.Combine(directory.FullName, "seen"), tool = Path.Combine(directory.FullName, "tool.sh");
		await File.WriteAllTextAsync(tool, $"env > '{seen}'; echo no such container >&2; exit 125", TestContext.Current.CancellationToken);
		_ = new WindowsDebugger();
		var host = new SDExtensibilityHost();
		var variables = new Dictionary<string, string> { ["OD_TEST_TOOL"] = "a b" };
		var error = await Assert.ThrowsAnyAsync<Exception>(() => (attach
			? host.AttachDotNetDebuggerAsync(new DotNetDebugAttach("App", "/bin/sh", [tool], "/dbg", 7) { ToolEnvironment = variables }, TestContext.Current.CancellationToken)
			: host.StartDotNetDebuggingAsync(new DotNetDebugLaunch("App", "/bin/sh", [tool], "/dbg", "/app/App.dll") {
				Environment = new Dictionary<string, string> { ["OD_TEST_PROGRAM"] = "1" }, ToolEnvironment = variables }, TestContext.Current.CancellationToken))
			.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
		Assert.Contains("no such container", error.ToString());
		string[] environment = await File.ReadAllLinesAsync(seen, TestContext.Current.CancellationToken);
		Assert.Contains("OD_TEST_TOOL=a b", environment);
		Assert.Contains("PATH=" + Environment.GetEnvironmentVariable("PATH"), environment);
		Assert.DoesNotContain(environment, line => line.StartsWith("OD_TEST_PROGRAM=", StringComparison.Ordinal));
	}
}
