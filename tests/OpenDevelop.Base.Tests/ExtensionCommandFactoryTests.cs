using System.Threading;
using ICSharpCode.SharpDevelop.Extensibility;
using Microsoft.Extensions.DependencyInjection;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The single Extension of this test assembly: ExtensionCommandFactory builds one service provider per extension
// assembly from exactly one Extension class.
public sealed class TestExtension : Extension
{
	protected override void InitializeServices(IServiceCollection serviceCollection)
	{
		serviceCollection.AddSingleton(new ExtensionCommandFactoryTests.Greeting("hello"));
		serviceCollection.AddSingleton(this);
	}

	// What happened to this instance, in order (ExtensionLifecycleAndFlagsTests).
	public readonly System.Collections.Concurrent.ConcurrentQueue<string> Life = new();

	protected override Task OnInitializedAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
	{
		Life.Enqueue("initialized " + ServiceProvider.GetRequiredService<ExtensionCommandFactoryTests.Greeting>().Text);
		cancellationToken.Register(() => Life.Enqueue("shutdown"));
		return Task.CompletedTask;
	}

	protected override void Dispose(bool isDisposing) => Life.Enqueue("disposed " + ShutdownToken.IsCancellationRequested);
}

public class ExtensionCommandFactoryTests
{
	public sealed record Greeting(string Text);

	// F5 on an add-in project: the add-in of -addindir runs in the debugged IDE.
	[Fact]
	public void AnAddInOfTheCommandLine_IsRecognizedByItsFolder()
	{
		var folder = Path.Combine(Path.GetTempPath(), "HelloAddIn", "bin");
		var directories = ExtensionCommandFactory.AddInDirectories(new[] { "OpenDevelop", "-addindir:" + folder, "-configdir:" + Path.GetTempPath(), "-addindir:", "addindir:/other" });
		Assert.Equal(new[] { folder }, directories);
		Assert.True(ExtensionCommandFactory.IsIn(directories, Path.Combine(folder, "HelloAddIn.dll")));
		Assert.True(ExtensionCommandFactory.IsIn(ExtensionCommandFactory.AddInDirectories(new[] { "-AddInDir:\"" + folder + Path.DirectorySeparatorChar + "\"" }), Path.Combine(folder, "net11.0", "HelloAddIn.dll")));
		Assert.False(ExtensionCommandFactory.IsIn(directories, Path.Combine(folder + "2", "Other.dll")));
		Assert.False(ExtensionCommandFactory.IsIn(directories, ""));
	}

	public sealed class BlockingCommand : Command
	{
		public static int Runs;
		public static TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public override CommandConfiguration CommandConfiguration => new("Block") { DisableDuringExecution = true };

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref Runs);
			await Release.Task;
		}
	}

	/// <summary>Counts its Dispose(bool) calls, for the test that an extension process disposes its parts.</summary>
	public sealed class DisposeCountingCommand : Command
	{
		public static int Disposed;

		public override CommandConfiguration CommandConfiguration => new("Count disposals");

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;

		public bool WasDisposed => IsDisposed;

		protected override void Dispose(bool isDisposing)
		{
			Interlocked.Increment(ref Disposed);
			base.Dispose(isDisposing);
		}
	}

	[Contribution]
	public sealed class RecordingCommand : Command
	{
		public static readonly List<string> Log = new();
		/// <summary>This instance's calls, apart from those of instances other tests' factories create.</summary>
		public readonly List<string> Calls = new();
		readonly Greeting greeting;

		public RecordingCommand(Greeting greeting) => this.greeting = greeting;

		public override CommandConfiguration CommandConfiguration => new("Record") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			lock (Log) Log.Add("init");
			lock (Calls) Calls.Add("init");
			return Task.CompletedTask;
		}

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? path = await context.GetActiveDocumentPathAsync(cancellationToken);
			bool accepted = await Extensibility.Shell().ShowPromptAsync(greeting.Text + " " + path, PromptOptions.OKCancel, cancellationToken);
			lock (Log) Log.Add("run:" + accepted);
			lock (Calls) Calls.Add("run:" + accepted);
		}
	}

	/// <summary>Counts its initializations, for the test that a command is initialized once, without a run.</summary>
	public sealed class InitCountingCommand : Command
	{
		public static int Initialized;

		public override CommandConfiguration CommandConfiguration => new("Count initializations");

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			Interlocked.Increment(ref Initialized);
			return Task.CompletedTask;
		}

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	public sealed class ThrowingCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Throw");
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
	}

	sealed class Host : IExtensibilityHost
	{
		public readonly List<string> Prompts = new();
		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken)
		{
			lock (Prompts) Prompts.Add(string.Join("/", request.Choices) + ":" + request.Message);
			return Task.FromResult(0);
		}
		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Editor.TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?> sink, CancellationToken cancellationToken) => throw new NotSupportedException();
		public readonly List<string> ShownToolWindows = new();
		public Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			lock (ShownToolWindows) ShownToolWindows.Add(toolWindowType);
			return Task.CompletedTask;
		}

		public void ReportError(Exception exception) => throw new NotSupportedException();
		public Task UpdateWorkspaceAsync(IReadOnlyList<OpenDevelop.Extensibility.Workspaces.ProjectChange> changes, CancellationToken cancellationToken) => throw new NotSupportedException();
	}

	sealed class Context(string? path) : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
	}

	static ExtensionCommandFactory Factory(Host host, List<Exception> errors, string? activePath = "/src/a.cs") =>
		new(host, _ => new Context(activePath), work => Task.Run(work), ex => { lock (errors) errors.Add(ex); });

	[Fact]
	public void Create_ReturnsNullForTypesThatAreNotExtensionCommands()
	{
		var factory = Factory(new Host(), new List<Exception>());
		Assert.Null(factory.Create(typeof(string)));
		Assert.Null(factory.Create(typeof(Command)));
	}

	[Fact]
	public async Task Execute_InjectsServices_InitializesOnce_PassesContext_AndPromptsThroughTheHost()
	{
		lock (RecordingCommand.Log) RecordingCommand.Log.Clear();
		var host = new Host();
		var errors = new List<Exception>();
		var adapter = Factory(host, errors).Create(typeof(RecordingCommand));
		Assert.NotNull(adapter);
		Assert.IsType<RecordingCommand>(adapter!.Command);

		await adapter.ExecuteAsync();
		await adapter.ExecuteAsync();

		Assert.Empty(errors);
		var calls = ((RecordingCommand)adapter.Command!).Calls;
		lock (calls) Assert.Equal(new[] { "init", "run:True", "run:True" }, calls);
		Assert.Equal(new[] { "OK/Cancel:hello /src/a.cs", "OK/Cancel:hello /src/a.cs" }, host.Prompts);
	}

	// As in VS, a command has one instance, initialized when it is created rather than on its first run, so it can set its
	// state (SetEnabledState, say) before a menu first shows it.
	[Fact]
	public void Create_SharesOneInstancePerCommand_AndInitializesItWithoutARun()
	{
		InitCountingCommand.Initialized = 0;
		var factory = Factory(new Host(), new List<Exception>());
		var first = factory.Create(typeof(InitCountingCommand))!;
		var second = factory.Create(typeof(InitCountingCommand))!;

		Assert.Same(first.Command, second.Command);
		Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref InitCountingCommand.Initialized) > 0, TimeSpan.FromSeconds(10)));
		Thread.Sleep(50);
		Assert.Equal(1, Volatile.Read(ref InitCountingCommand.Initialized));
	}

	// A menu that first shows a command's item activates its in-process extension: the command is created and initialized
	// before any click, and a later Create shares that instance.
	[Fact]
	public void ActivateInProcess_CreatesAndInitializesTheCommandBeforeItIsAskedFor()
	{
		InitCountingCommand.Initialized = 0;
		var errors = new List<Exception>();
		var factory = Factory(new Host(), errors);
		factory.ActivateInProcess(typeof(InitCountingCommand));
		factory.ActivateInProcess(typeof(string));

		Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref InitCountingCommand.Initialized) > 0, TimeSpan.FromSeconds(10)));
		factory.Create(typeof(InitCountingCommand));
		Thread.Sleep(50);
		Assert.Equal(1, Volatile.Read(ref InitCountingCommand.Initialized));
		Assert.Empty(errors);
	}

	[Fact]
	public async Task Execute_ReportsTheCommandsException_InsteadOfThrowing()
	{
		var errors = new List<Exception>();
		var adapter = Factory(new Host(), errors).Create(typeof(ThrowingCommand))!;
		await adapter.ExecuteAsync();
		var error = Assert.Single(errors);
		Assert.Equal("boom", error.Message);
	}

	public sealed class WaitingCommand : Command
	{
		public static readonly SemaphoreSlim Started = new(0);
		public override CommandConfiguration CommandConfiguration => new("Wait");
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			Started.Release();
			return Task.Delay(Timeout.Infinite, cancellationToken);
		}
	}

	[Fact]
	public async Task Execute_IsCancelledWhileRunningOrBefore_WithoutAnError()
	{
		var errors = new List<Exception>();
		var adapter = Factory(new Host(), errors).Create(typeof(WaitingCommand))!;
		using var cancellation = new CancellationTokenSource();
		Task running = adapter.ExecuteAsync(null, cancellation.Token);
		Assert.True(await WaitingCommand.Started.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
		cancellation.Cancel();
		await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		await adapter.ExecuteAsync(null, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
		Assert.Equal(0, WaitingCommand.Started.CurrentCount); // the second run never reached the command
		Assert.Empty(errors);
	}

	public sealed class CheckedStateCommand : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("Checked");
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Contribution]
	public sealed class TestAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Test anchor") {
			Placements = [CommandPlacement.ContextMenu("GeneratorTests.Dynamic").WithInsertPosition(insertBefore: "End")],
			SeparatorBefore = true,
		};
	}

	// Creates its items for what its menu opened for. Not a [Contribution]: this assembly's extension does not run in process.
	public sealed class ContextAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Context anchor");

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> [new DynamicSubmenu("Sub", [new DynamicMenuCommand("Item", (_, _) => Task.CompletedTask) { IsChecked = true }, DynamicMenuItem.Separator,
				DynamicMenuItem.CommandsAt(CommandPlacement.ContextMenu("GeneratorTests.Toggles"))])];
	}

	[Fact]
	public void Anchor_CreatesItsItems_WhenItsMenuOpens()
	{
		Assert.True(ExtensibilityHosting.CreatesMenuItems(typeof(ContextAnchor)));
		Assert.False(ExtensibilityHosting.CreatesMenuItems(typeof(TestAnchor)));
		using var provider = new ServiceCollection().AddSingleton<ContextAnchor>().BuildServiceProvider();
		var submenu = Assert.IsType<DynamicSubmenu>(Assert.Single(ExtensibilityHosting.CreateMenuItems(provider, typeof(ContextAnchor), null!)));
		Assert.Equal("Sub", submenu.DisplayName);
		Assert.Collection(submenu.Items,
			i => Assert.Equal(("Item", true, true), (((DynamicMenuCommand)i).DisplayName, ((DynamicMenuCommand)i).IsChecked, ((DynamicMenuCommand)i).IsEnabled)),
			i => Assert.Same(DynamicMenuItem.Separator, i),
			i => Assert.Equal(CommandPlacement.ContextMenu("GeneratorTests.Toggles").AddInTreePath, ((DynamicMenuCommandsAt)i).Menu.AddInTreePath));
	}

	// Receives the extension's anchor by constructor injection and adds a command at it on each run.
	public sealed class AnchorFillingCommand : Command
	{
		public static readonly List<string> Log = new();
		static int added;

		public AnchorFillingCommand(TestAnchor anchor) => Anchor = anchor;

		public TestAnchor Anchor { get; }

		/// <summary>The id of the command the last run added.</summary>
		public string? LastId { get; private set; }

		public override CommandConfiguration CommandConfiguration => new("Fill");

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string id = "filled" + Interlocked.Increment(ref added);
			Anchor.AddCommand(new DynamicCommandMetadata(id, "Filled"), async (command, runContext, ct) => {
				string? active = await runContext.GetActiveDocumentPathAsync(ct);
				lock (Log) Log.Add($"{((DynamicCommand)command).Id} {active}");
			});
			LastId = id;
			lock (Log) Log.Add("added " + id);
			return Task.CompletedTask;
		}
	}

	[Fact]
	public async Task DynamicCommands_RunInProcess_ThroughTheSharedAnchor()
	{
		var errors = new List<Exception>();
		var factory = Factory(new Host(), errors);
		var first = (AnchorFillingCommand)factory.Create(typeof(AnchorFillingCommand))!.Command;
		var second = (AnchorFillingCommand)factory.Create(typeof(AnchorFillingCommand))!.Command;
		Assert.Same(first.Anchor, second.Anchor); // one anchor per extension
		await first.ExecuteCommandAsync(null!, TestContext.Current.CancellationToken);
		string id = first.LastId!;
		Assert.Contains(first.Anchor.Commands, c => c.Id == id);

		await factory.ExecuteDynamicCommandAsync(typeof(TestAnchor), id, null);
		lock (AnchorFillingCommand.Log)
			Assert.Contains($"{id} /src/a.cs", AnchorFillingCommand.Log);
		await factory.ExecuteDynamicCommandAsync(typeof(TestAnchor), "missing", null);
		Assert.IsAssignableFrom<ArgumentException>(Assert.Single(errors));

		first.Anchor.RemoveCommand(id);
		Assert.DoesNotContain(first.Anchor.Commands, c => c.Id == id);
		Assert.Throws<ArgumentException>(() => first.Anchor.RemoveCommand(id));
	}

	[Fact]
	public void Adapter_ShowsTheCheckedStateTheCommandSet_AndTellsCheckBoxes()
	{
		var adapter = Factory(new Host(), new List<Exception>()).Create(typeof(CheckedStateCommand))!;
#pragma warning disable OD0001 // The test implements the AddIn tree.
		var checkable = (ICSharpCode.Core.ICheckableMenuCommand)adapter;
#pragma warning restore OD0001
		string type = typeof(CheckedStateCommand).FullName!;
		int changed = 0, propertyChanged = 0;
		EventHandler handler = (sender, e) => changed++;
		checkable.IsCheckedChanged += handler;
		adapter.PropertyChanged += (sender, e) => { if (e.PropertyName == nameof(adapter.IsChecked)) propertyChanged++; };
		try {
			Assert.False(checkable.IsChecked(null));
			ExtensionCommandStates.Set(type, OpenDevelop.Extensibility.Hosting.CommandState.Checked, true);
			ExtensionCommandStates.RaiseChanged(type);
			Assert.True(checkable.IsChecked(null));
			Assert.True(adapter.IsChecked);
			ExtensionCommandStates.RaiseChanged("Some.Other.Command");
			Assert.Equal((1, 1), (changed, propertyChanged));
			checkable.IsCheckedChanged -= handler;
			ExtensionCommandStates.Set(type, OpenDevelop.Extensibility.Hosting.CommandState.Checked, false);
			ExtensionCommandStates.RaiseChanged(type);
			Assert.False(adapter.IsChecked);
			Assert.Equal((1, 2), (changed, propertyChanged));
		} finally {
			ExtensionCommandStates.Set(type, OpenDevelop.Extensibility.Hosting.CommandState.Checked, null);
		}
		GC.KeepAlive(handler);
	}

	[Fact]
	public void AsWpfCommand_IsExecutableAndRunsTheCommand()
	{
		lock (RecordingCommand.Log) RecordingCommand.Log.Clear();
		System.Windows.Input.ICommand command = Factory(new Host(), new List<Exception>()).Create(typeof(RecordingCommand))!;
		Assert.True(command.CanExecute(null));
		command.Execute(null);
		Assert.True(SpinWait.SpinUntil(() => { lock (RecordingCommand.Log) return RecordingCommand.Log.Contains("run:True"); }, TimeSpan.FromSeconds(10)));
	}

	[Fact]
	public async Task DisableDuringExecution_DisablesTheCommand_AndIgnoresAnInvocation_UntilItsRunEnds()
	{
		BlockingCommand.Runs = 0;
		BlockingCommand.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		var errors = new List<Exception>();
		var adapter = Factory(new Host(), errors).Create(typeof(BlockingCommand))!;
		Assert.True(adapter.DisableDuringExecution);
		Assert.True(adapter.CanExecute(null));
		var first = adapter.ExecuteAsync();
		Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref BlockingCommand.Runs) == 1, TimeSpan.FromSeconds(10)));
		Assert.False(adapter.CanExecute(null));
		await adapter.ExecuteAsync();
		Assert.Equal(1, Volatile.Read(ref BlockingCommand.Runs));
		BlockingCommand.Release.SetResult();
		await first;
		Assert.True(adapter.CanExecute(null));
		BlockingCommand.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		BlockingCommand.Release.SetResult();
		await adapter.ExecuteAsync();
		Assert.Equal(2, Volatile.Read(ref BlockingCommand.Runs));
		Assert.Empty(errors);
		// Without the setting a command stays enabled and runs concurrently, as before.
		Assert.False(Factory(new Host(), errors).Create(typeof(ThrowingCommand))!.DisableDuringExecution);
	}

	[Fact]
	public void Part_BeforeAttach_HasNoExtensibility()
	{
		var command = new ThrowingCommand();
		Assert.Throws<InvalidOperationException>(() => command.Extensibility);
	}

	sealed class Node(string path) : ISelectedPathSource
	{
		public string SelectedPath => path;
	}

	[Fact]
	public void SelectedPathOf_TakesTheMenuCallersPath_AndNothingFromOtherCallers()
	{
		Assert.Equal("/src/b.cs", SDExtensibilityHost.SelectedPathOf(new Node("/src/b.cs")));
		Assert.Null(SDExtensibilityHost.SelectedPathOf(new Node("")));
		Assert.Null(SDExtensibilityHost.SelectedPathOf(null));
		Assert.Null(SDExtensibilityHost.SelectedPathOf("a string caller"));
	}

	// The API names documents by their file's full path, so a view without a file (a decompiled ilspy: view) is not offered
	// to extensions: a margin given its name would fail in Documents().GetDocumentTextAsync.
	[Fact]
	public void IsDocumentFile_OnlyForFullPaths()
	{
		Assert.True(SDExtensibilityHost.IsDocumentFile(System.IO.Path.GetFullPath("a.cs")));
		Assert.False(SDExtensibilityHost.IsDocumentFile("ilspy:/Users/me/App.dll/module.cs"));
		Assert.False(SDExtensibilityHost.IsDocumentFile("a.cs"));
		Assert.False(SDExtensibilityHost.IsDocumentFile(""));
		Assert.False(SDExtensibilityHost.IsDocumentFile(null));
	}

	[Fact]
	public async Task Execute_PassesTheMenuCallerToTheClientContextFactory()
	{
		object? seen = "unset";
		var factory = new ExtensionCommandFactory(new Host(), caller => { seen = caller; return new Context("/src/a.cs"); }, work => Task.Run(work), _ => { });
		var node = new Node("/src/b.cs");
		await factory.Create(typeof(RecordingCommand))!.ExecuteAsync(node);
		Assert.Same(node, seen);
	}
}
