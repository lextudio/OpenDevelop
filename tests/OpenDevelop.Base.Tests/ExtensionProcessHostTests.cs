using System.Threading;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Remoting;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;
using StreamJsonRpc;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Phase 3: a real add-in host process. ExtensionProcessHost starts OpenDevelop.Extensibility.AddInHost on the
// extensibility sample, which connects back over a named pipe; the sample's commands then run in that process, with
// their constructor-injected services, and reach this test's host through the transport.
public class ExtensionProcessHostTests
{
	sealed class Host : IExtensibilityHost, IOutputChannelSink
	{
		public readonly List<string> Prompts = new();
		public readonly List<string> Written = new();

		public Task<bool> ShowPromptAsync(string message, PromptOptions options, CancellationToken cancellationToken)
		{
			lock (Prompts) Prompts.Add(message);
			return Task.FromResult(true);
		}

		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken) => Task.FromResult<IOutputChannelSink>(this);

		public void Write(string text)
		{
			lock (Written) Written.Add(text);
		}

		public Task<SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) =>
			Task.FromResult<SolutionSnapshot?>(new SolutionSnapshot(Full("s.sln"), new[] {
				new ProjectSnapshot("P", Full("P.csproj"), "C#", "P", new[] { new ProjectFileSnapshot(Full("Program.cs"), "Compile") }),
			}));

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("");
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) => Task.FromResult<TextViewSnapshot?>(null);
		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken) => Task.CompletedTask;
		public void ReportError(Exception exception) { }
	}

	static string Full(string name) => Path.Combine(Path.GetTempPath(), name);

	static string RepositoryRoot()
	{
		for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			if (File.Exists(Path.Combine(dir.FullName, "OpenDevelop.Mvp.slnx")))
				return dir.FullName;
		throw new InvalidOperationException("Repository root not found from " + AppContext.BaseDirectory);
	}

	// The test project builds both (ReferenceOutputAssembly="false"), in the same configuration as itself.
	static (string HostExecutable, string SampleAssembly) Paths()
	{
		string root = RepositoryRoot();
		string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
		string host = Path.Combine(root, "src", "Main", "Extensibility", "OpenDevelop.Extensibility.AddInHost", "bin", configuration, "net11.0",
			"OpenDevelop.Extensibility.AddInHost" + (OperatingSystem.IsWindows() ? ".exe" : ""));
		string sample = Path.Combine(root, "tests", "OpenDevelop.ExtensibilitySample.AddIn", "bin", configuration, "net11.0", "OpenDevelop.ExtensibilitySample.AddIn.dll");
		Assert.True(File.Exists(host), "Add-in host not built: " + host);
		Assert.True(File.Exists(sample), "Sample extension not built: " + sample);
		return (host, sample);
	}

	[Fact]
	public async Task SampleCommands_RunInTheAddInHostProcess()
	{
		var ct = TestContext.Current.CancellationToken;
		var (hostExecutable, sample) = Paths();
		var host = new Host();
		using var process = await ExtensionProcessHost.StartAsync(hostExecutable, sample, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.NotEqual(Environment.ProcessId, process.ProcessId);

		// SampleCommand gets its Greeter from the extension's services and the active document from the client context.
		await process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleCommand", Full("Program.cs"), null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		lock (host.Prompts)
			Assert.Equal(new[] {
				"Hello from an OpenDevelop.Extensibility command; active document: " + Full("Program.cs"),
				"Sample prompt accepted: True",
			}, host.Prompts);

		// A second command reads the solution snapshot and writes to the Output pad from the other process.
		await process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleWorkspaceCommand", null, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		for (int i = 0; i < 200 && !Written().Contains("workspace: P [C#]"); i++)
			await Task.Delay(25, ct);
		Assert.Contains("workspace: P [C#] " + Full("P.csproj") + "; compile: Program.cs", Written());

		// An unknown command fails the call, not the process.
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.ExecuteCommandAsync("No.Such.Command", null, null, ct));
		Assert.False(process.Completion.IsCompleted);

		string Written()
		{
			lock (host.Written) return string.Concat(host.Written);
		}
	}

	[Fact]
	public async Task AStartThatCannotConnect_FailsWithTheExitCode()
	{
		var ct = TestContext.Current.CancellationToken;
		var (hostExecutable, _) = Paths();
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			ExtensionProcessHost.StartAsync(hostExecutable, Full("missing-extension.dll"), new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Contains("exited with code 3", error.Message);
	}

	[Fact]
	public async Task AProcessCrash_EndsCompletion_AndFailsTheCall()
	{
		var ct = TestContext.Current.CancellationToken;
		var (hostExecutable, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(hostExecutable, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		System.Diagnostics.Process.GetProcessById(process.ProcessId).Kill();
		await process.Completion.ContinueWith(_ => { }, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
		await Assert.ThrowsAnyAsync<Exception>(() => process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleCommand", null, null, ct));
	}
}
