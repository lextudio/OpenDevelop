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
		public Func<string, Version, CancellationToken, Task<string?>>? OpenService;
		public Task<string?> OpenBrokeredServiceAsync(string name, Version version, CancellationToken cancellationToken) => OpenService!(name, version, cancellationToken);
		public async Task<IReadOnlyList<string>> OpenBrokeredServicesAsync(string name, Version version, CancellationToken cancellationToken)
			=> await OpenService!(name, version, cancellationToken) is { } pipe ? new[] { pipe } : Array.Empty<string>();
		public readonly List<string> Written = new();

		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
		{
			lock (Prompts) Prompts.Add(request.Message);
			return Task.FromResult(0);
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
		/// <summary>Files open in a text editor, with their text.</summary>
		public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> TextViews = new();
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(TextViews.Keys.ToArray());
		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) =>
			Task.FromResult(TextViews.TryGetValue(path, out string? text) ? new TextViewSnapshot(new TextDocumentSnapshot(path, text), new TextRange(0, 0), 0) : null);
		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => Task.CompletedTask;
		public int DocumentSubscriptions;
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref DocumentSubscriptions);
			return Task.FromResult<IDisposable>(new Releaser(() => { }));
		}
		public IReadOnlyList<string> Recent = Array.Empty<string>();
		public readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();
		public Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?>? SolutionSink;
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) => Task.FromResult(Recent);
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken) => Task.FromResult<IDisposable>(new Releaser(() => { }));
		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			SolutionSink = sink;
			return Task.FromResult<IDisposable>(new Releaser(() => SolutionSink = null));
		}
		public Task UpdateWorkspaceAsync(IReadOnlyList<ProjectChange> changes, CancellationToken cancellationToken) => Task.CompletedTask;
		public readonly List<string> ShownToolWindows = new();
		public Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken) { Calls.Enqueue("command " + command); return Task.CompletedTask; }
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) { Calls.Enqueue("close " + toolWindowType); return Task.CompletedTask; }
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken)
		{
			Calls.Enqueue("forget " + path);
			Recent = Recent.Where(r => r != path).ToArray();
			return Task.CompletedTask;
		}
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
		public readonly List<TestRunEventInfo> TestEvents = new();
		public Task ReportTestRunEventAsync(TestRunEventInfo runEvent, CancellationToken cancellationToken)
		{
			lock (TestEvents) TestEvents.Add(runEvent);
			return Task.CompletedTask;
		}
		public readonly List<string> InvalidatedTests = new();
		public Task InvalidateTestsAsync(string projectPath, CancellationToken cancellationToken)
		{
			lock (InvalidatedTests) InvalidatedTests.Add(projectPath);
			return Task.CompletedTask;
		}
		public OpenDevelop.Extensibility.Workspaces.ProjectSessionRequest? StartedSession;
		public Task<IProjectSessionHandle> StartProjectSessionAsync(OpenDevelop.Extensibility.Workspaces.ProjectSessionRequest request, Action<ProjectSessionEvent> sink, CancellationToken cancellationToken)
		{
			StartedSession = request;
			return Task.FromResult<IProjectSessionHandle>(new FakeProjectSession(sink));
		}
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken) => throw new NotSupportedException();
		public OpenDevelop.Extensibility.Shell.DebugAdapterLaunch? StartedAdapter;
		public Task StartDebugAdapterAsync(OpenDevelop.Extensibility.Shell.DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			StartedAdapter = launch;
			return Task.CompletedTask;
		}
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => Task.FromResult(new OpenDevelop.Extensibility.Shell.ProductInfo("OpenDevelop", "9.9.9", "(c) test"));
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			lock (ShownToolWindows) ShownToolWindows.Add(toolWindowType);
			return Task.CompletedTask;
		}

		public void ReportError(Exception exception) { }

		public readonly List<string> InvalidatedCodeLenses = new();
		public readonly TaskCompletionSource<string> CodeLensInvalidated = new(TaskCreationOptions.RunContinuationsAsynchronously);
		public void InvalidateCodeLens(string providerType)
		{
			lock (InvalidatedCodeLenses) InvalidatedCodeLenses.Add(providerType);
			CodeLensInvalidated.TrySetResult(providerType);
		}

		public Func<object, string, string, DialogOption, Task<DialogResult>>? Dialog;

		public Task<DialogResult> ShowDialogAsync(object dataContext, string xaml, string title, DialogOption options, CancellationToken cancellationToken)
			=> Dialog?.Invoke(dataContext, xaml, title, options) ?? throw new NotSupportedException();
	}

	static string Full(string name) => Path.Combine(Path.GetTempPath(), name);

	internal static string RepositoryRoot()
	{
		for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
			if (File.Exists(Path.Combine(dir.FullName, "OpenDevelop.Mvp.slnx")))
				return dir.FullName;
		throw new InvalidOperationException("Repository root not found from " + AppContext.BaseDirectory);
	}

	// The test project builds both (ReferenceOutputAssembly="false"), in the same configuration as itself.
	static (string Dotnet, string HostAssembly, string SampleAssembly) Paths()
	{
		string root = RepositoryRoot();
		string configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
		string host = Path.Combine(root, "src", "Main", "Extensibility", "OpenDevelop.Extensibility.AddInHost", "bin", configuration, "net11.0",
			"OpenDevelop.Extensibility.AddInHost.dll");
		string sample = Path.Combine(root, "tests", "OpenDevelop.ExtensibilitySample.AddIn", "bin", configuration, "net11.0", "OpenDevelop.ExtensibilitySample.AddIn.dll");
		Assert.True(File.Exists(host), "Add-in host not built: " + host);
		Assert.True(File.Exists(sample), "Sample extension not built: " + sample);
		return (ExtensionProcessHost.DotnetOfRunningRuntime(), host, sample);
	}

	[Fact]
	public async Task SampleCommands_RunInTheAddInHostProcess()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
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

	// The IDE's command factory: the sample's extension does not ask for in-process hosting, so its commands run in an
	// add-in host process, started on the first command and again after it crashes. The IDE never creates the command.
	[Fact]
	public async Task Factory_RunsOutOfProcessExtensions_InTheAddInHost_AndRestartsItAfterACrash()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		var errors = new List<Exception>();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(Full("Program.cs")), work => Task.Run(work), ex => { lock (errors) errors.Add(ex); },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		var assembly = System.Reflection.Assembly.LoadFrom(sample);
		var adapter = factory.Create(assembly.GetType("OpenDevelop.ExtensibilitySample.SampleCommand", throwOnError: true)!)!;
		Assert.True(adapter.IsOutOfProcess);
		Assert.Null(adapter.Command);

		try {
			await adapter.ExecuteAsync().WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Empty(errors);
			lock (host.Prompts)
				Assert.Contains("Hello from an OpenDevelop.Extensibility command; active document: " + Full("Program.cs"), host.Prompts);
			Assert.Single(started);

			// A second command of the same assembly shares the process.
			await factory.Create(assembly.GetType("OpenDevelop.ExtensibilitySample.SampleWorkspaceCommand", throwOnError: true)!)!.ExecuteAsync().WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Single(started);

			System.Diagnostics.Process.GetProcessById(started[0].ProcessId).Kill();
			await started[0].Completion.ContinueWith(_ => { }, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
			lock (host.Prompts) host.Prompts.Clear();
			await adapter.ExecuteAsync().WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Empty(errors);
			Assert.Equal(2, started.Count);
			lock (host.Prompts)
				Assert.Equal(2, host.Prompts.Count);
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	sealed class Owner(Action dispose) : IDisposable
	{
		public void Dispose() => dispose();
	}

	// A platform without processes: the same factory, with a host that is reached over a stream.
	[Fact]
	public async Task Factory_RunsOutOfProcessExtensions_InAHostThatIsNoProcess()
	{
		var ct = TestContext.Current.CancellationToken;
		var (_, _, sample) = Paths();
		var host = new Host();
		var errors = new List<Exception>();
		Task? served = null;
		bool channelClosedFirst = false;
		int ended = 0;
		ExtensionProcessHost? connected = null;
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(Full("Program.cs")), work => Task.Run(work), ex => { lock (errors) errors.Add(ex); },
			(assembly, ideHost, token) => {
				var (ide, extension) = Nerdbank.Streams.FullDuplexStream.CreatePair();
				served = ExtensionProcess.RunAsync(extension, assembly);
				connected = ExtensionProcessHost.Connect(ide, ideHost, new Owner(() => {
					ended++;
					channelClosedFirst = served.Wait(TimeSpan.FromSeconds(10));
				}));
				return Task.FromResult(connected);
			});
		var assembly = System.Reflection.Assembly.LoadFrom(sample);
		var adapter = factory.Create(assembly.GetType("OpenDevelop.ExtensibilitySample.SampleCommand", throwOnError: true)!)!;
		Assert.True(adapter.IsOutOfProcess);

		await adapter.ExecuteAsync().WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Empty(errors);
		lock (host.Prompts)
			Assert.Contains("Hello from an OpenDevelop.Extensibility command; active document: " + Full("Program.cs"), host.Prompts);
		Assert.Equal(0, connected!.ProcessId);
		Assert.False(connected.Completion.IsCompleted);

		connected.Dispose();
		Assert.Equal(1, ended);
		Assert.True(channelClosedFirst, "The host did not end when its channel was closed.");
		Assert.True(connected.EndedOnPurpose);
	}

	// A text view listener runs in the add-in host; when that process is lost, the factory starts a new one at once and
	// activates the listener again (it is told about the open views again), without waiting for a command.
	[Fact]
	public async Task Factory_ActivatesATextViewListener_InTheAddInHost_AndAgainAfterACrash()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		host.TextViews[Full("notes.md")] = "# Notes";
		host.TextViews[Full("Program.cs")] = "class P {}"; // not *.md
		var errors = new List<Exception>();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(Full("Program.cs")), work => Task.Run(work), ex => { lock (errors) errors.Add(ex); },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		Type listener = System.Reflection.Assembly.LoadFrom(sample).GetType("OpenDevelop.ExtensibilitySample.SampleTextViewListener", throwOnError: true)!;
		int Opened() {
			lock (host.Written)
				return System.Text.RegularExpressions.Regex.Matches(string.Concat(host.Written), "view opened: notes\\.md").Count;
		}
		async Task WaitForOpenedAsync(int count) {
			for (int i = 0; i < 300 && Opened() < count; i++)
				await Task.Delay(100, ct);
			Assert.Equal(count, Opened());
		}
		try {
			await factory.ActivateTextViewListenerAsync(listener, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			await factory.ActivateTextViewListenerAsync(listener, ct).WaitAsync(TimeSpan.FromSeconds(60), ct); // once
			await WaitForOpenedAsync(1);
			Assert.Equal(1, host.DocumentSubscriptions);
			lock (host.Written)
				Assert.DoesNotContain("Program.cs", string.Concat(host.Written));

			System.Diagnostics.Process.GetProcessById(started[0].ProcessId).Kill();
			await WaitForOpenedAsync(2);
			Assert.Equal(2, started.Count);
			Assert.Equal(2, host.DocumentSubscriptions);
			lock (errors) Assert.Empty(errors);
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	// F5 -> ExtensionProjectLauncher.LaunchFactory -> ExtensionCommandFactory -> the launcher in the add-in host, which
	// starts a project session back in the IDE.
	[Fact]
	public async Task Factory_OffersAStartToAProjectLauncher_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(null), work => Task.Run(work), _ => { },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		Type launcher = System.Reflection.Assembly.LoadFrom(sample).GetType("OpenDevelop.ExtensibilitySample.SampleProjectLauncher", throwOnError: true)!;
		try {
			Assert.False(await factory.LaunchProjectAsync(launcher, new(Full("P.csproj"), false), ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
			Assert.Null(host.StartedSession);
			Assert.True(await factory.LaunchProjectAsync(launcher, new(Full("P.csproj"), true), ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
			Assert.Equal(Full("P.csproj"), host.StartedSession!.ProjectPath);
			Assert.Equal(Assert.Single(started).ProcessId.ToString(), host.StartedSession.Environment!["SAMPLE_LAUNCHER"]);
			await Assert.ThrowsAsync<RemoteInvocationException>(() => started[0].LaunchProjectWithAsync("OpenDevelop.ExtensibilitySample.SampleCustomTool", new(Full("P.csproj"), true), ct));
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	// Unit Tests pad -> ExtensionTestProvider.DiscoverFactory/RunFactory -> ExtensionCommandFactory -> the test provider in the
	// add-in host, whose results come back to the IDE as events of the run id.
	[Fact]
	public async Task Factory_DiscoversAndRunsTests_OfATestProvider_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(null), work => Task.Run(work), _ => { },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		Type provider = System.Reflection.Assembly.LoadFrom(sample).GetType("OpenDevelop.ExtensibilitySample.SampleTestProvider", throwOnError: true)!;
		try {
			var items = await factory.DiscoverTestsAsync(provider, new(Full("P.odsample")), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			var file = Assert.Single(items);
			Assert.Equal((OpenDevelop.Extensibility.Testing.TestItemKind.File, Full("P.odsample")), (file.Kind, file.FilePath));
			var methods = Assert.Single(file.Children).Children;
			Assert.Equal(new[] { "test_ok", "test_bad" }, methods.Select(m => m.Label));
			Assert.Equal(5, methods[1].Line);

			await factory.RunTestsAsync(provider, "run1", Full("P.odsample"), new[] { "test_a.py::T" }, true, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			TestRunEventInfo[] events;
			lock (host.TestEvents) events = host.TestEvents.ToArray();
			Assert.All(events, e => Assert.Equal("run1", e.RunId));
			Assert.Equal(new[] { TestRunEventKind.Output, TestRunEventKind.Started, TestRunEventKind.Result, TestRunEventKind.Result }, events.Select(e => e.Kind));
			Assert.Equal($"pid {Assert.Single(started).ProcessId} ran test_a.py::T debug=True\n", events[0].Text);
			Assert.Equal(("test_a.py::T::test_ok", OpenDevelop.Extensibility.Testing.TestOutcome.Passed, (double?)12), (events[2].TestId, events[2].Outcome, events[2].DurationMilliseconds));
			Assert.Equal((OpenDevelop.Extensibility.Testing.TestOutcome.Failed, "assert 1 == 2", Full("P.odsample"), 5), (events[3].Outcome, events[3].Message, events[3].FilePath, events[3].Line));
			await Assert.ThrowsAsync<RemoteInvocationException>(() => started[0].DiscoverTestsWithAsync("OpenDevelop.ExtensibilitySample.SampleCustomTool", Full("P.odsample"), ct));
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	// F5 on a script -> ExtensionFileRunner.StartFactory -> ExtensionCommandFactory -> the runner in the add-in host, which gets the
	// file, the launch profile's arguments and variables, and starts it back in the IDE.
	[Fact]
	public async Task Factory_HasAFileRunner_InTheAddInHost_StartAFile()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(null), work => Task.Run(work), _ => { },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		Type runner = System.Reflection.Assembly.LoadFrom(sample).GetType("OpenDevelop.ExtensibilitySample.SampleFileRunner", throwOnError: true)!;
		string file = Path.Combine(Full("w"), "a.odsample");
		var context = new OpenDevelop.Extensibility.Shell.FileRunContext(file, Full("w"), true) {
			Arguments = "-Name 'a b'", Environment = new Dictionary<string, string> { ["MODE"] = "test" },
		};
		try {
			await factory.StartFileAsync(runner, context, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			var adapter = host.StartedAdapter!;
			Assert.Equal(("debug -Name 'a b'", Full("w")), (adapter.Name, adapter.WorkingDirectory));
			Assert.Equal(file, System.Text.Json.JsonDocument.Parse(adapter.Configuration).RootElement.GetProperty("program").GetString());
			Assert.Equal("test", adapter.Environment!["MODE"]);
			Assert.Equal(Assert.Single(started).ProcessId.ToString(), adapter.Environment!["SAMPLE_RUNNER"]);
			// Without a launch profile the runner is told so, rather than given empty arguments.
			await factory.StartFileAsync(runner, new(file, Full("w"), false), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal("run (none)", host.StartedAdapter!.Name);
			await Assert.ThrowsAsync<RemoteInvocationException>(() => started[0].StartFileWithAsync("OpenDevelop.ExtensibilitySample.SampleCustomTool", context, ct));
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	// F5 on a launch.json configuration -> ExtensionDebugConfigurationProvider.LaunchFactory -> ExtensionCommandFactory -> the
	// provider in the add-in host, which starts a debug adapter back in the IDE with the configuration it was given.
	[Fact]
	public async Task Factory_HasADebugConfigurationProvider_InTheAddInHost_StartADebugAdapter()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(host,
			_ => new Context(null), work => Task.Run(work), _ => { },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		Type provider = System.Reflection.Assembly.LoadFrom(sample).GetType("OpenDevelop.ExtensibilitySample.SampleDebugConfigurationProvider", throwOnError: true)!;
		var context = new OpenDevelop.Extensibility.Shell.DebugConfigurationContext(Full("w"), "Sample", "od-sample", "launch",
			"{\"type\":\"od-sample\",\"request\":\"launch\",\"name\":\"Sample\",\"program\":\"" + Full("w").Replace("\\", "\\\\") + "/app.sample\"}");
		try {
			await factory.LaunchDebugConfigurationAsync(provider, context, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			var adapter = host.StartedAdapter!;
			Assert.Equal(("od-sample: Sample", "od-sample", "launch"), (adapter.Name, adapter.AdapterId, adapter.Request));
			Assert.Equal(Full("w") + "/app.sample", System.Text.Json.JsonDocument.Parse(adapter.Configuration).RootElement.GetProperty("program").GetString());
			Assert.Equal(Assert.Single(started).ProcessId.ToString(), adapter.Environment!["SAMPLE_PROVIDER"]);
			await Assert.ThrowsAsync<RemoteInvocationException>(() => started[0].LaunchDebugConfigurationWithAsync("OpenDevelop.ExtensibilitySample.SampleCustomTool", context, ct));
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	// A custom tool of an out-of-process extension runs in the add-in host: its input crosses the connection and its
	// validated output comes back. An unknown tool fails the call, not the process.
	[Fact]
	public async Task Factory_RunsACustomTool_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var started = new List<ExtensionProcessHost>();
		var factory = new ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory(new Host(),
			_ => new Context(null), work => Task.Run(work), _ => { },
			async (assembly, ideHost, token) => {
				var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, assembly.Location, ideHost, token);
				lock (started) started.Add(process);
				return process;
			});
		var assembly = System.Reflection.Assembly.LoadFrom(sample);
		Type tool = assembly.GetType("OpenDevelop.ExtensibilitySample.SampleCustomTool", throwOnError: true)!;
		Assert.True(ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory.IsCustomTool(tool));
		try {
			var output = await factory.RunCustomToolAsync(tool,
				new OpenDevelop.Extensibility.Workspaces.CustomToolInput(Full("Notes.odsample"), "say \"hi\"", "P.Data", "C#", ".cs"), ct)
				.WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal(".Designer.cs", output.FileNameSuffix);
			Assert.Contains("namespace P.Data", output.Text);
			Assert.Contains("static class NotesText", output.Text);
			Assert.Contains("public const string Value = \"say \\\"hi\\\"\";", output.Text);
			Assert.Contains("// Generated in process " + Assert.Single(started).ProcessId, output.Text);
			await Assert.ThrowsAsync<RemoteInvocationException>(() => started[0].RunCustomToolAsync("No.Such.Tool",
				new OpenDevelop.Extensibility.Workspaces.CustomToolInput(Full("a.odsample"), "", "", "C#", ".cs"), ct));
			Assert.False(started[0].Completion.IsCompleted);
		} finally {
			foreach (var process in started)
				process.Dispose();
		}
	}

	sealed class Context(string? path) : OpenDevelop.Extensibility.Commands.IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
	}

	// Remote UI protocol against the real process: the sample tool window's content and values come over, the IDE's
	// write and command invocation reach the extension, and its resulting changes come back as notifications.
	[Fact]
	public async Task SampleDialog_IsShownByTheIde_WithItsDataContextLeftInTheExtension()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		int released = 0;
		process.DialogDataContextFactory = content => (content, new Releaser(() => Interlocked.Increment(ref released)));
		RemoteToolWindowContent? shown = null;
		host.Dialog = async (dataContext, xaml, title, options) => {
			shown = (RemoteToolWindowContent)dataContext;
			Assert.Equal(("Extensibility sample dialog", DialogOption.OKCancel), (title, options));
			Assert.Contains("x:Name=\"DialogNameBox\"", xaml);
			// What the IDE's bindings and buttons do while the dialog is open.
			await process.SetDataContextValueAsync(shown.Id, shown.Root.Id, "Name", "ada", ct);
			await process.InvokeDataContextCommandAsync(shown.Id, shown.Root.Id, "Upper", null, ct);
			return DialogResult.OK;
		};

		await process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleDialogCommand", null, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		// Output is a notification and may arrive in pieces after the command returns.
		string Written()
		{
			lock (host.Written) return string.Concat(host.Written);
		}
		for (int i = 0; i < 200 && !Written().Contains("dialog: OK; name: ADA"); i++)
			await Task.Delay(25, ct);
		Assert.Contains("dialog: OK; name: ADA", Written());
		Assert.Equal(1, released);
		// The extension released the dialog's data context when the call returned.
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.SetDataContextValueAsync(shown!.Id, shown.Root.Id, "Name", "x", ct));

		// Without a factory the IDE refuses dialogs, and the extension sees the error.
		process.DialogDataContextFactory = null;
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleDialogCommand", null, null, ct));
	}

	// A debugger visualizer in the real add-in host: the IDE passes the value, the extension's content comes back.
	[Fact]
	public async Task SampleLifecycleToolWindow_IsToldItsVisibility_AndItsTitleReachesTheIde_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		var titles = new System.Collections.Concurrent.ConcurrentQueue<(int Id, string Title)>();
		process.ToolWindowTitleChanged += (id, title) => titles.Enqueue((id, title));

		var content = await process.CreateToolWindowAsync("OpenDevelop.ExtensibilitySample.SampleLifecycleToolWindow", ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Null(content.Title); // still the configured title
		process.SetToolWindowVisible(content.Id, true);
		process.SetToolWindowVisible(content.Id, false);
		process.SetToolWindowVisible(content.Id, true);
		for (int i = 0; i < 400 && titles.Count < 3; i++)
			await Task.Delay(25, ct);
		Assert.Equal(new[] { (content.Id, "Sample Lifecycle (shown 1)"), (content.Id, "Sample Lifecycle (hidden)"), (content.Id, "Sample Lifecycle (shown 2)") }, titles);

		process.CloseToolWindow(content.Id);
		process.SetToolWindowVisible(content.Id, false); // closed: nothing runs
		await Task.Delay(200, ct);
		Assert.Equal(3, titles.Count);
	}

	[Fact]
	public async Task SampleVisualizer_CreatesItsContent_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		var content = await process.CreateDebuggerVisualizerAsync("OpenDevelop.ExtensibilitySample.SampleStringVisualizer", "greeting", "string", "hello", 0,
			"System.Private.CoreLib.dll", "11.0.0.0", ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Equal("System.Private.CoreLib.dll 11.0.0.0", content.Root.Properties["Module"].Value);
		Assert.Equal("greeting (string), 5 characters", content.Root.Properties["Header"].Value);
		Assert.Equal("hello", content.Root.Properties["Value"].Value);
		Assert.Contains("{Binding Header}", content.Xaml);
		Assert.Equal("Available", content.Root.Properties["State"].Value);

		// The debugger's break and resume reach the target's StateChanged, in order.
		var states = new System.Collections.Concurrent.ConcurrentQueue<object?>();
		process.DataContextChanged += (id, objectId, name, value) => { if (id == content.Id && name == "State") states.Enqueue(value.Value); };
		process.NotifyVisualizerTargetState(content.Id, (int)OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetStateNotification.Unavailable);
		process.NotifyVisualizerTargetState(content.Id, (int)OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetStateNotification.Available);
		for (int i = 0; i < 400 && states.Count < 2; i++)
			await Task.Delay(25, ct);
		Assert.Equal(new object?[] { "Unavailable", "Available" }, states);

		// Showing the content runs its ControlLoadedAsync once, however often it is shown again.
		var loads = new System.Collections.Concurrent.ConcurrentQueue<object?>();
		process.DataContextChanged += (id, objectId, name, value) => { if (id == content.Id && name == "Loads") loads.Enqueue(value.Value); };
		process.SetToolWindowVisible(content.Id, true);
		process.SetToolWindowVisible(content.Id, false);
		process.SetToolWindowVisible(content.Id, true);
		for (int i = 0; i < 400 && loads.IsEmpty; i++)
			await Task.Delay(25, ct);
		await Task.Delay(200, ct);
		Assert.Equal(new object?[] { 1 }, loads.Select(v => (object?)Convert.ToInt32(v)).ToArray());
		process.CloseToolWindow(content.Id);
		process.NotifyVisualizerTargetState(content.Id, (int)OpenDevelop.Extensibility.DebuggerVisualizers.VisualizerTargetStateNotification.Unavailable); // closed: nothing runs
		await Task.Delay(200, ct);
		Assert.Equal(2, states.Count);
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.CreateDebuggerVisualizerAsync("OpenDevelop.ExtensibilitySample.SampleDialogCommand", "x", "string", "y", 0, ct));
	}

	// A text view margin in the real add-in host: the IDE passes the editor's file, the extension's content comes back.
	[Fact]
	public async Task SampleMargin_CreatesItsContent_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		// The host requires a full path, and "/tmp/Program.cs" is not one on Windows. The file need not exist.
		string file = Path.Combine(Path.GetTempPath(), "Program.cs");
		var content = await process.CreateTextViewMarginAsync("OpenDevelop.ExtensibilitySample.SampleMargin", file, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Equal("sample: Program.cs (1 lines)", content.Root.Properties["Label"].Value); // the test host's text is empty
		Assert.Contains("SampleMarginText", content.Xaml);
		process.CloseToolWindow(content.Id);
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.CreateTextViewMarginAsync("OpenDevelop.ExtensibilitySample.SampleStringVisualizer", file, ct));
	}

	// A tagger in the real add-in host: the IDE passes the text, the extension's marker tags come back.
	[Fact]
	public async Task SampleTagger_GivesItsTags_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		var tags = await process.GetTextViewTagsAsync("OpenDevelop.ExtensibilitySample.SampleTodoTagger", "/tmp/a.cs", "x TODO y TODO", ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Equal(new[] { (2, 4, "Suggestion"), (9, 4, "Suggestion") }, tags.Select(t => (t.Start, t.Length, t.Kind)).ToArray());
		Assert.Equal("Sample: something to do", tags[0].ToolTip);
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.GetTextViewTagsAsync("OpenDevelop.ExtensibilitySample.SampleMargin", "/tmp/a.cs", "", ct));
	}

	// A completion source and a quick info source in the real add-in host: the list and the chosen item's text come back.
	[Fact]
	public async Task SampleCompletion_AndQuickInfo_AnswerInTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		const string Completion = "OpenDevelop.ExtensibilitySample.SampleNameCompletion";
		var list = await process.GetCompletionsAsync(Completion, "/tmp/a.sample", "to @so", 6, '@', ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Equal((4, 2), (list!.Start, list.Length));
		Assert.Equal(new[] { ("ada", "ada()", (int?)4, "Sample: Ada", false), ("someone", "someone", null, null, true) },
			list.Items.Select(i => (i.DisplayText, i.InsertText, i.CaretOffset, i.Description, i.ResolvesInsertText)).ToArray());
		Assert.Equal("someone-resolved", await process.GetCompletionInsertTextAsync(Completion, list.ListId, 1, ct));
		Assert.Null(await process.GetCompletionInsertTextAsync(Completion, list.ListId + 1, 1, ct));
		Assert.Null(await process.GetCompletionsAsync(Completion, "/tmp/a.sample", "to so", 5, null, ct));
		Assert.Equal("Sample: a name follows", await process.GetQuickInfoAsync("OpenDevelop.ExtensibilitySample.SampleCharacterInfo", "/tmp/a.sample", "to @so", 3, ct));
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.GetQuickInfoAsync(Completion, "/tmp/a.sample", "", 0, ct));
	}

	// A service of one add-in host process called from another: the IDE only passes the pipe's name between them.
	[Fact]
	public async Task SharedService_IsCalledFromAnotherProcess()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var offering = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		var host = new Host { OpenService = (name, version, token) => version.Major == 1
			? offering.ServeBrokeredServiceAsync("OpenDevelop.ExtensibilitySample.SampleGreetingService", "OpenDevelop.ExtensibilitySample.ISampleGreetingService", token)! : Task.FromResult<string?>(null) };
		using var client = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		await client.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleServiceCommand", null, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		lock (host.Prompts)
			Assert.Equal(new[] { "Hello from an OpenDevelop.Extensibility command to a client; version 2: none; all: 1" }, host.Prompts);
		// A client in this process, with its own declaration of the interface.
		string pipe = await offering.ServeBrokeredServiceAsync("OpenDevelop.ExtensibilitySample.SampleGreetingService", "OpenDevelop.ExtensibilitySample.ISampleGreetingService", ct);
		var service = (IGreetingService)await BrokeredServicePipe.ConnectAsync(typeof(IGreetingService), pipe, ct);
		Assert.Equal(offering.ProcessId, await service.GetProcessIdAsync(ct));
		offering.Dispose();
		await Assert.ThrowsAnyAsync<Exception>(() => service.GetProcessIdAsync(ct));
	}

	public interface IGreetingService
	{
		Task<int> GetProcessIdAsync(CancellationToken cancellationToken);
	}

	// A CodeLens provider in the real add-in host: the IDE passes the code elements, labels come back, a click runs the
	// lens there, and its Invalidate comes back to the IDE.
	[Fact]
	public async Task SampleCodeLens_GivesLabels_RunsAndInvalidates_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		var host = new Host();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		const string provider = "OpenDevelop.ExtensibilitySample.SampleLineCountCodeLensProvider";
		string text = "class C\n{\n void M()\n {\n }\n}\n";
		var elements = new[] {
			new CodeLensElement("Type", "C", "C", new OpenDevelop.Extensibility.Editor.TextRange(0, text.Length - 1)),
			new CodeLensElement("Method", "M", "C.M", new OpenDevelop.Extensibility.Editor.TextRange(text.IndexOf("void", StringComparison.Ordinal), text.LastIndexOf(" }", StringComparison.Ordinal) + 2 - text.IndexOf("void", StringComparison.Ordinal)),
				new Guid("11111111-2222-3333-4444-555555555555"), new Dictionary<string, string> { ["note"] = "tagged" }),
		};
		var lens = Assert.Single(await process.ProvideCodeLensesAsync(provider, "/tmp/a.cs", text, elements, ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Equal((1, "sample: 3 lines", "M in 11111111-2222-3333-4444-555555555555 (tagged)", true), (lens.ElementIndex, lens.Text, lens.Tooltip, lens.Invokable));
		Assert.True(await process.ExecuteCodeLensAsync(provider, lens.LensId, ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Equal(provider, await host.CodeLensInvalidated.Task.WaitAsync(TimeSpan.FromSeconds(60), ct));
		var again = Assert.Single(await process.ProvideCodeLensesAsync(provider, "/tmp/a.cs", text, elements, ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Equal("sample: 3 lines, 1 clicks", again.Text);
		await process.ReleaseCodeLensesAsync(provider, "/tmp/a.cs", ct);
		Assert.False(await process.ExecuteCodeLensAsync(provider, again.LensId, ct));
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.ProvideCodeLensesAsync("OpenDevelop.ExtensibilitySample.SampleMargin", "/tmp/a.cs", "", elements, ct));
	}

	// An external settings provider in the real add-in host: the options page reads its values and writes a change back.
	[Fact]
	public async Task SampleExternalSettings_AreReadAndWritten_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		const string provider = "OpenDevelop.ExtensibilitySample.SampleExternalSettingsProvider";
		var value = Assert.Single(await process.ReadExternalSettingsAsync(provider, ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Equal(("greeting", "hello", true), (value.Id, value.Value, value.IsEnabled));
		Assert.Empty(await process.WriteExternalSettingsAsync(provider, new Dictionary<string, string> { ["greeting"] = "hi" }, ct));
		var refused = Assert.Single(await process.WriteExternalSettingsAsync(provider, new Dictionary<string, string> { ["greeting"] = new string('x', 21) }, ct));
		Assert.Equal("greeting", refused.Id);
		Assert.Equal("hi", Assert.Single(await process.ReadExternalSettingsAsync(provider, ct)).Value);
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.ReadExternalSettingsAsync("OpenDevelop.ExtensibilitySample.SampleMargin", ct));
	}

	// An external list's item action in the real add-in host: it gets the item and the IDE's context; IsEnabled can refuse.
	[Fact]
	public async Task SampleExternalItemAction_Runs_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		const string provider = "OpenDevelop.ExtensibilitySample.SampleListSettingsProvider";
		string document = Path.Combine(Path.GetTempPath(), "od-item-action-" + Guid.NewGuid().ToString("N") + ".txt");
		var changed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		process.ExternalSettingsChanged += name => changed.TrySetResult(name);
		try {
			await process.RunExternalItemActionAsync(provider, "paths", 0, "[\"b\"]", document, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal("paths:b", File.ReadAllText(document + ".marked"));
			// The action's NotifySettingValuesChanged reaches the IDE.
			Assert.Equal(provider, await changed.Task.WaitAsync(TimeSpan.FromSeconds(30), ct));
			await Assert.ThrowsAsync<RemoteInvocationException>(() => process.RunExternalItemActionAsync(provider, "paths", 0, "[\"locked\"]", document, null, ct));
			Assert.False(await process.IsExternalItemActionEnabledAsync(provider, "paths", 0, "[\"locked\"]", ct));
			Assert.True(await process.IsExternalItemActionEnabledAsync(provider, "paths", 0, "[\"b\"]", ct));
			await Assert.ThrowsAsync<RemoteInvocationException>(() => process.RunExternalItemActionAsync(provider, "paths", 1, "[\"b\"]", document, null, ct));
			// The provider's backing store opens in the add-in host too.
			await process.OpenExternalBackingStoreAsync(provider, document, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal("opened", File.ReadAllText(document + ".store"));
		} finally {
			File.Delete(document + ".store");
			File.Delete(document + ".marked");
		}
	}

	// A setting action in the real add-in host: it runs with the IDE's client context; a missing action is an error.
	[Fact]
	public async Task SampleSettingAction_Runs_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		string document = Path.Combine(Path.GetTempPath(), "od-setting-action-" + Guid.NewGuid().ToString("N") + ".txt");
		try {
			await process.InvokeSettingActionAsync("OpenDevelop.ExtensibilitySample.SampleSettingsCommand", "Greeting", null, 0, document, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal("extensibilitySample.greeting", File.ReadAllText(document + ".marked"));
			await Assert.ThrowsAsync<RemoteInvocationException>(() => process.InvokeSettingActionAsync("OpenDevelop.ExtensibilitySample.SampleSettingsCommand", "Greeting", null, 1, document, null, ct));
			// The category's action runs with the category's full id.
			await process.InvokeSettingActionAsync("OpenDevelop.ExtensibilitySample.SampleSettingsCommand", "Greeting", "extensibilitySample.output", 0, document, null, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			Assert.Equal("extensibilitySample.output", File.ReadAllText(document + ".marked"));
		} finally {
			File.Delete(document + ".marked");
		}
	}

	// The Start Page in the real add-in host: it lists the recent solutions that exist, with the logo as a file URI,
	// forgets one, runs the IDE's New Solution command, and closes itself when a solution opens.
	[Fact]
	public async Task StartPage_ListsRecentSolutions_AndClosesWhenASolutionOpens_InTheAddInHost()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, _) = Paths();
		string startPage = Path.Combine(RepositoryRoot(), "AddIns", "Misc", "StartPage", "net11.0", "StartPage.dll");
		Assert.True(File.Exists(startPage), "StartPage not built: " + startPage);
		string folder = Path.Combine(Path.GetTempPath(), "od-startpage-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(folder);
		try {
			string first = Path.Combine(folder, "First.sln"), second = Path.Combine(folder, "Second.slnx");
			File.WriteAllText(first, "");
			File.WriteAllText(second, "");
			var host = new Host { Recent = new[] { first, Path.Combine(folder, "Missing.sln"), second } };
			using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, startPage, host, ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			var removed = new System.Collections.Concurrent.ConcurrentQueue<int>();
			process.DataContextCollectionChanged += (id, collectionId, change) => {
				if (change.Action != RemoteCollectionChange.Add)
					removed.Enqueue(0);
			};

			var content = await process.CreateToolWindowAsync("ICSharpCode.StartPage.StartPageToolWindow", ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
			int root = content.Root.Id;
			Assert.Equal("OpenDevelop 9.9.9", content.Root.Properties["Version"].Value);
			Assert.Equal(true, content.Root.Properties["HasRecent"].Value);
			string logo = (string)content.Root.Properties["Logo"].Value!;
			Assert.StartsWith("file:///", logo);
			Assert.True(File.Exists(new Uri(logo).LocalPath), "Logo not deployed: " + logo);
			var rows = content.Root.Properties["Recent"].Collection!.Items;
			Assert.Equal(new[] { "First", "Second" }, rows.Select(r => (string?)r.Object!.Properties["Name"].Value));

			await process.InvokeDataContextCommandAsync(content.Id, root, "Remove", rows[0], ct);
			await process.InvokeDataContextCommandAsync(content.Id, root, "NewSolution", null, ct);
			for (int i = 0; i < 200 && host.SolutionSink == null; i++)
				await Task.Delay(25, ct);
			// A load can fail: the page stays until the solution is open.
			host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Opening, second, null);
			await Task.Delay(500, ct);
			Assert.Equal(2, host.Calls.Count);
			host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Opened, second, null);
			for (int i = 0; i < 200 && host.Calls.Count < 3; i++)
				await Task.Delay(25, ct);
			Assert.Equal(new[] { "forget " + first, "command NewSolution", "close ICSharpCode.StartPage.StartPageToolWindow" }, host.Calls);
			Assert.NotEmpty(removed); // the list was rebuilt without the forgotten entry
		} finally {
			Directory.Delete(folder, true);
		}
	}

	sealed class Releaser(Action release) : IDisposable
	{
		public void Dispose() => release();
	}

	[Fact]
	public async Task SampleToolWindow_SyncsItsDataContextAcrossTheProcessBoundary()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		var changes = new System.Collections.Concurrent.ConcurrentQueue<(int Id, string Name, object? Value)>();
		process.DataContextChanged += (id, objectId, name, value) => changes.Enqueue((id, name, value.Value));
		var collectionChanges = new System.Collections.Concurrent.ConcurrentQueue<RemoteCollectionChange>();
		process.DataContextCollectionChanged += (id, collectionId, change) => collectionChanges.Enqueue(change);
		var commandChanges = new System.Collections.Concurrent.ConcurrentQueue<(int ObjectId, string Name, bool CanExecute)>();
		process.DataContextCommandChanged += (id, objectId, name, canExecute) => commandChanges.Enqueue((objectId, name, canExecute));

		var content = await process.CreateToolWindowAsync("OpenDevelop.ExtensibilitySample.SampleToolWindow", ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		Assert.Contains("x:Name=\"CountText\"", content.Xaml);
		Assert.Equal("Count: 0", content.Root.Properties["Message"].Value);
		Assert.Equal("Hello, nobody", content.Root.Properties["Greeting"].Value);
		Assert.Equal(new[] { "Describe", "ExitHost", "Increment", "Reset" }, content.Root.Commands);
		Assert.Equal(new[] { "Reset" }, content.Root.DisabledCommands);
		Assert.Equal(RemoteValue.CollectionKind, content.Root.Properties["History"].Kind);
		Assert.Equal("Last: never", content.Root.Properties["Details"].Object!.Properties["LastIncrement"].Value);

		await process.InvokeDataContextCommandAsync(content.Id, content.Root.Id, "Increment", null, ct);
		await process.SetDataContextValueAsync(content.Id, content.Root.Id, "Name", "Ada", ct);
		for (int i = 0; i < 200 && !changes.Any(c => c.Name == "Greeting"); i++)
			await Task.Delay(25, ct);
		Assert.Contains((content.Id, "Message", (object?)"Count: 1"), changes);
		Assert.Contains((content.Id, "Greeting", (object?)"Hello, Ada"), changes);
		Assert.Contains((content.Id, "LastIncrement", (object?)"Last: 1"), changes);
		var added = Assert.Single(collectionChanges);
		Assert.Equal((RemoteCollectionChange.Add, 0, "Count: 1"), (added.Action, added.Index, added.Items[0].Value));
		Assert.DoesNotContain(changes, c => c.Name == "Name"); // the IDE's own write is not echoed
		// Reset follows Count; it is reported once, though Increment's own running state changed twice.
		Assert.Equal(new[] { (content.Root.Id, "Reset", true) }, commandChanges);

		// Selection: the IDE's RemoteDataContext sets SelectedChoice to the host's own Beta, by id, then to null.
		Assert.Contains("SelectedChoice", content.Root.References);
		var dataContext = new ICSharpCode.SharpDevelop.Extensibility.RemoteDataContext(process, content, action => action(), ex => throw ex);
		var root = (ICSharpCode.SharpDevelop.Extensibility.RemoteDataContext.RemoteObject)dataContext.Object;
		// JSON reads integers as Int64, which a binding would not set on an Int32 property.
		Assert.Equal(0, Assert.IsType<int>(root.Get("Count")));
		var choices = (System.Collections.IList)root.Get("Choices");
		root.Set("SelectedChoice", choices[1]);
		for (int i = 0; i < 200 && !changes.Any(c => c.Name == "Selection"); i++)
			await Task.Delay(25, ct);
		Assert.Contains((content.Id, "Selection", (object?)"Selected: Beta (own)"), changes);
		root.Set("SelectedChoice", null);
		for (int i = 0; i < 200 && !changes.Contains((content.Id, "Selection", "Selected: none")); i++)
			await Task.Delay(25, ct);
		Assert.Contains((content.Id, "Selection", (object?)"Selected: none"), changes);
		dataContext.Dispose();

		process.CloseToolWindow(content.Id);
		await Assert.ThrowsAsync<RemoteInvocationException>(() => process.InvokeDataContextCommandAsync(content.Id, content.Root.Id, "Increment", null, ct));
	}

	[Fact]
	public async Task AStartThatCannotConnect_FailsWithTheExitCode()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, _) = Paths();
		var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
			ExtensionProcessHost.StartAsync(dotnet, hostAssembly, Full("missing-extension.dll"), new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct));
		Assert.Contains("exited with code 3", error.Message);
	}

	[Fact]
	public async Task AProcessCrash_EndsCompletion_AndFailsTheCall()
	{
		var ct = TestContext.Current.CancellationToken;
		var (dotnet, hostAssembly, sample) = Paths();
		using var process = await ExtensionProcessHost.StartAsync(dotnet, hostAssembly, sample, new Host(), ct).WaitAsync(TimeSpan.FromSeconds(60), ct);
		System.Diagnostics.Process.GetProcessById(process.ProcessId).Kill();
		await process.Completion.ContinueWith(_ => { }, ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
		await Assert.ThrowsAnyAsync<Exception>(() => process.ExecuteCommandAsync("OpenDevelop.ExtensibilitySample.SampleCommand", null, null, ct));
	}
}
