using ICSharpCode.SharpDevelop.Extensibility;
using System.Text.RegularExpressions;
using System.Threading;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Documents() and Views().Output areas of OpenDevelop.Extensibility over a recording host: argument checks
// happen in the contracts, calls reach the host unchanged, and an output channel's writer forwards in order.
public class ExtensibilityAreasTests
{
	[Fact]
	public void ExtensionConfiguration_KeepsLoadedWhen()
	{
		var constraint = ActivationConstraint.SolutionState(SolutionState.Exists);
		var configuration = new ExtensionConfiguration { LoadedWhen = constraint };
		Assert.Same(constraint, configuration.LoadedWhen);
		Assert.Null(new ExtensionConfiguration().LoadedWhen);
	}

	sealed class Host : IExtensibilityHost, IOutputChannelSink
	{
		public readonly List<string> Calls = new();
		public readonly List<string> Written = new();

		public Task<int> ShowPromptAsync(PromptRequest request, CancellationToken cancellationToken) => Task.FromResult(0);

		public Task OpenDocumentAsync(string path, CancellationToken cancellationToken)
		{
			Calls.Add("open:" + path);
			return Task.CompletedTask;
		}

		public Task<string> GetDocumentTextAsync(string path, CancellationToken cancellationToken) => Task.FromResult("text of " + path);

		public Task<IReadOnlyList<string>> GetOpenDocumentsAsync(CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyList<string>>(new[] { Full("a.cs") });

		public Task<IOutputChannelSink> CreateOutputChannelAsync(string displayName, CancellationToken cancellationToken)
		{
			Calls.Add("channel:" + displayName);
			return Task.FromResult<IOutputChannelSink>(this);
		}

		public readonly List<DocumentEdit> Applied = new();
		public readonly Dictionary<string, string> Settings = new();

		public Task<string?> ReadSettingAsync(string id, CancellationToken cancellationToken) =>
			Task.FromResult(Settings.TryGetValue(id, out string? value) ? value : null);

		public OpenDevelop.Extensibility.Workspaces.SolutionSnapshot? Solution;
		public Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string>? Sink;
		public int SinkDisposals;
		public readonly List<Exception> Errors = new();

		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string> sink, CancellationToken cancellationToken)
		{
			Sink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref SinkDisposals)));
		}

		public Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string, string?>? RenameSink;

		public Task<IDisposable> SubscribeDocumentEventsAsync(Action<OpenDevelop.Extensibility.Documents.DocumentEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			RenameSink = sink;
			return SubscribeDocumentEventsAsync((kind, path) => sink(kind, path, null), cancellationToken);
		}

		public Task<IReadOnlyList<string>> GetRecentSolutionsAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> OpenSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Action<string>? TextSink;
		public int TextSinkDisposals;

		public Task<IDisposable> SubscribeTextChangesAsync(Action<string> sink, CancellationToken cancellationToken)
		{
			TextSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref TextSinkDisposals)));
		}

		public Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?>? SolutionSink;
		public int SolutionSinkDisposals;

		public Task<IDisposable> SubscribeSolutionEventsAsync(Action<OpenDevelop.Extensibility.Workspaces.SolutionEventKind, string, string?> sink, CancellationToken cancellationToken)
		{
			SolutionSink = sink;
			return Task.FromResult<IDisposable>(new Disposal(() => Interlocked.Increment(ref SolutionSinkDisposals)));
		}

		public readonly List<OpenDevelop.Extensibility.Workspaces.ProjectChange> WorkspaceChanges = new();

		public Task UpdateWorkspaceAsync(IReadOnlyList<OpenDevelop.Extensibility.Workspaces.ProjectChange> changes, CancellationToken cancellationToken)
		{
			WorkspaceChanges.AddRange(changes);
			return Task.CompletedTask;
		}

		public readonly List<string> ShownToolWindows = new();
		public Task ExecuteIdeCommandAsync(OpenDevelop.Extensibility.Shell.IdeCommand command, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task CloseToolWindowAsync(string toolWindowType, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task RemoveRecentSolutionAsync(string path, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task AttachDebuggerAsync(int processId, CancellationToken cancellationToken) => throw new NotSupportedException();
		public readonly List<OpenDevelop.Extensibility.Languages.LanguageServerRegistration> LanguageServers = new();
		public Task RegisterLanguageServerAsync(OpenDevelop.Extensibility.Languages.LanguageServerRegistration registration, CancellationToken cancellationToken)
		{
			lock (LanguageServers) LanguageServers.Add(registration);
			return Task.CompletedTask;
		}
		public Task OpenTerminalAsync(OpenDevelop.Extensibility.Shell.TerminalRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<string?> ShowFolderPickerAsync(string title, string? initialDirectory, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<bool> IsWorkspaceTrustedForAsync(OpenDevelop.Extensibility.Workspaces.WorkspaceCapability capability, CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task<OpenDevelop.Extensibility.Shell.ProductInfo> GetProductInfoAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
		public Task ShowToolWindowAsync(string toolWindowType, bool activate, CancellationToken cancellationToken)
		{
			lock (ShownToolWindows) ShownToolWindows.Add(toolWindowType);
			return Task.CompletedTask;
		}

		public void ReportError(Exception exception)
		{
			lock (Errors) Errors.Add(exception);
		}

		sealed class Disposal(Action action) : IDisposable
		{
			public void Dispose() => action();
		}

		public Task<OpenDevelop.Extensibility.Workspaces.SolutionSnapshot?> GetSolutionAsync(CancellationToken cancellationToken) => Task.FromResult(Solution);

		public Task WriteSettingAsync(string id, string value, CancellationToken cancellationToken)
		{
			Settings[id] = value;
			return Task.CompletedTask;
		}

		/// <summary>More files open in a text editor besides a.cs, with their text.</summary>
		public readonly Dictionary<string, string> TextViews = new();

		public readonly List<(string Path, string Text, TextRange[] Selections)> Selected = new();
		public Task SetSelectionAsync(string path, string expectedText, IReadOnlyList<TextRange> selections, CancellationToken cancellationToken)
		{
			Selected.Add((path, expectedText, selections.ToArray()));
			return Task.CompletedTask;
		}

		public Task<IReadOnlyDictionary<string, string>?> GetEditorOptionsAsync(string path, CancellationToken cancellationToken) =>
			Task.FromResult<IReadOnlyDictionary<string, string>?>(path == Full("a.cs")
				? new Dictionary<string, string> { ["Tabs/TabSize"] = "4", ["Tabs/ConvertTabsToSpaces"] = "True", ["Custom/Bad"] = "x" }
				: null);

		public Task<TextViewSnapshot?> GetTextViewAsync(string path, CancellationToken cancellationToken) =>
			Task.FromResult<TextViewSnapshot?>(path == Full("a.cs") ? new TextViewSnapshot(new TextDocumentSnapshot(path, "0123456789"), new TextRange(2, 3), 5)
				: TextViews.TryGetValue(path, out string? text) ? new TextViewSnapshot(new TextDocumentSnapshot(path, text), new TextRange(0, 0), 0) : null);

		public Task ApplyEditsAsync(IReadOnlyList<DocumentEdit> edits, CancellationToken cancellationToken)
		{
			Applied.AddRange(edits);
			return Task.CompletedTask;
		}

		public void Write(string text)
		{
			lock (Written) Written.Add(text);
		}
	}

	static string Full(string name) => Path.Combine(Path.GetTempPath(), name);

	[Fact]
	public async Task Documents_ForwardFullPaths_AndRejectRelativeOnes()
	{
		var host = new Host();
		var documents = ExtensibilityHosting.CreateExtensibility(host).Documents();

		await documents.OpenDocumentAsync(Full("a.cs"), CancellationToken.None);
		Assert.Equal(new[] { "open:" + Full("a.cs") }, host.Calls);
		Assert.Equal("text of " + Full("a.cs"), await documents.GetDocumentTextAsync(Full("a.cs"), CancellationToken.None));
		Assert.Equal(new[] { Full("a.cs") }, await documents.GetOpenDocumentPathsAsync(CancellationToken.None));

		await Assert.ThrowsAsync<ArgumentException>(() => documents.OpenDocumentAsync("a.cs", CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentNullException>(() => documents.GetDocumentTextAsync(null!, CancellationToken.None));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => documents.OpenDocumentAsync(Full("a.cs"), new CancellationToken(true)));
	}

	[Fact]
	public async Task OutputChannel_WritesInOrder_AndStopsAfterDispose()
	{
		var host = new Host();
		var channel = await ExtensibilityHosting.CreateExtensibility(host).Views().Output.CreateOutputChannelAsync("Sample", CancellationToken.None);
		Assert.Equal("Sample", channel.DisplayName);
		Assert.Equal(new[] { "channel:Sample" }, host.Calls);

		channel.Writer.Write("a");
		channel.Writer.WriteLine("b");
		await channel.Writer.WriteLineAsync("c");
		Assert.Equal("ab\nc\n", string.Concat(host.Written));

		channel.Dispose();
		Assert.Throws<ObjectDisposedException>(() => channel.Writer.Write("d"));
		await Assert.ThrowsAsync<ArgumentException>(() => ExtensibilityHosting.CreateExtensibility(host).Views().Output.CreateOutputChannelAsync(" ", CancellationToken.None));
	}

	[Fact]
	public async Task OutputChannel_WriteLineAsyncAndPipeWriter_ReachThePad()
	{
		var host = new Host();
		var channel = await ExtensibilityHosting.CreateExtensibility(host).Views().Output.CreateOutputChannelAsync("Bytes", CancellationToken.None);
		await channel.WriteLineAsync("first");
		Assert.Equal("first\n", string.Concat(host.Written));
		host.Written.Clear();

		// "é" (C3 A9) and "€" (E2 82 AC) are split across flushes; the decoder must join them.
		byte[] bytes = System.Text.Encoding.UTF8.GetBytes("caf\u00e9 \u20ac!");
		var pipe = channel.PipeWriter;
		Assert.Same(pipe, channel.PipeWriter);
		await pipe.WriteAsync(bytes.AsMemory(0, 4));
		await pipe.WriteAsync(bytes.AsMemory(4, 3));
		await pipe.WriteAsync(bytes.AsMemory(7));
		Assert.Equal("caf\u00e9 \u20ac!", string.Concat(host.Written)); // there when the write returns: closing has nothing to wait for
		channel.Dispose();
		Assert.Equal("caf\u00e9 \u20ac!", string.Concat(host.Written));

		Assert.Throws<ObjectDisposedException>(() => channel.PipeWriter);
		Assert.Throws<ObjectDisposedException>(() => { _ = channel.WriteLineAsync("late"); });
		channel.Dispose();
	}

	sealed class Context(string? path) : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult(path);
	}

	sealed class PendingContext : IClientContext
	{
		public Task<string?> GetActiveDocumentPathAsync(CancellationToken cancellationToken) => new TaskCompletionSource<string?>().Task;
		public Task<string?> GetSelectedPathAsync(CancellationToken cancellationToken) => Task.FromResult<string?>(null);
	}

	[Fact]
	public void TextRange_OnADocument_ReadsItsCharacters_AsVSDoes()
	{
		var document = new TextDocumentSnapshot(Full("r.cs"), "hello world");
		var range = new TextRange(document, 6, 5);
		Assert.Same(document, range.Document);
		Assert.Equal(('w', 'd'), (range[0], range[4]));
		Assert.Equal("world", range.CopyToString());
		Assert.Equal(new TextRange(6, 5), range); // the document is not part of equality
		Assert.Throws<ArgumentOutOfRangeException>(() => range[5]);
		Assert.Throws<InvalidOperationException>(() => new TextRange(0, 1)[0]);
		Assert.Throws<ArgumentOutOfRangeException>(() => new TextRange(document, 8, 5));
		// Derived ranges keep the document, and translating moves the range onto the target snapshot.
		Assert.Equal("or", range.Slice(1, 2).CopyToString());
		Assert.Same(document, range.Intersection(new TextRange(0, 8))!.Value.Document);
		Assert.Equal("world", new string(range.GetCharacters().ToArray()));
		var later = new TextDocumentSnapshot(Full("r.cs"), "hello, world");
		var moved = range.TranslateTo(later, TextRangeTrackingMode.EdgeExclusive);
		Assert.Equal((7, 5, "world"), (moved.Start, moved.Length, moved.CopyToString()));
		Assert.Same(later, moved.Document);
		Assert.Throws<InvalidOperationException>(() => new TextRange(0, 1).TranslateTo(later, TextRangeTrackingMode.EdgeExclusive));
		// Over the wire a range is its offsets (and the derived End and IsEmpty), never its document.
		Assert.Equal("{\"Start\":6,\"Length\":5,\"End\":11,\"IsEmpty\":false}", Newtonsoft.Json.JsonConvert.SerializeObject(range));
		Assert.Equal("{\"Start\":6,\"Length\":5,\"End\":11,\"IsEmpty\":false}", System.Text.Json.JsonSerializer.Serialize(range));
	}

	[Fact]
	public void Snapshots_ImplementTheVSInterfaces()
	{
		var document = new TextDocumentSnapshot(Full("s.cs"), "ab\ncd");
		ITextViewSnapshot view = new TextViewSnapshot(document, new TextRange(3, 1), 3);
		ITextDocumentSnapshot viewDocument = view.Document;
		Assert.Same(document, viewDocument);
		Assert.Equal(1, viewDocument.GetLineNumberFromPosition(4));
		Assert.Equal('c', viewDocument[3]);
		Assert.Equal(document.Uri, view.Uri);
	}

	sealed class StateCommand : OpenDevelop.Extensibility.Commands.Command
	{
		public override OpenDevelop.Extensibility.Commands.CommandConfiguration CommandConfiguration => new("Test");
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	[Fact]
	public void Command_ImplementsTheVSCommandInterfaces()
	{
		OpenDevelop.Extensibility.Commands.IExecutableCommand command = new StateCommand();
		command.SetEnabledState(false);
		command.SetVisibilityState(false);
		Assert.False(command.IsEnabled);
		Assert.False(((OpenDevelop.Extensibility.Commands.ICommand)command).IsVisible);
	}

	[Fact]
	public void ClientContext_IsTheVSClassOverCapturedPaths()
	{
		string path = Full("c.cs");
		IClientContext context = new OpenDevelop.Extensibility.Commands.ClientContext(path, null);
		Assert.Equal(path, context[ClientContextKey.Shell.ActiveEditorFileName]);
		Assert.Equal(string.Empty, context[ClientContextKey.Shell.ActiveSelectionPath]);
	}

	[Fact]
	public void ClientContext_LooksUpTheShellPathKeys_AsVSDoes()
	{
		string path = Full("a b.cs");
		IClientContext context = new Context(path);
		Assert.Equal(path, context[ClientContextKey.Shell.ActiveEditorFileName]);
		Assert.Equal(path, context[ClientContextKey.Shell.ActiveSelectionPath]);
		Assert.Equal("a b.cs", context[ClientContextKey.Shell.ActiveSelectionFileName]);
		Assert.Equal(new Uri(path).AbsoluteUri, context[ClientContextKey.Shell.ActiveSelectionUri]);
		Assert.False(context.TryGetValue("", out _)); // an empty key is unknown, not an error
		Assert.Contains("a%20b.cs", (string)context[ClientContextKey.Shell.ActiveSelectionUri]!);

		IClientContext empty = new Context(null);
		Assert.Equal("", empty[ClientContextKey.Shell.ActiveSelectionUri]);
		Assert.False(empty.TryGetValue(ClientContextKey.Debugger.IsDebugging, out _));
		Assert.Throws<KeyNotFoundException>(() => empty[ClientContextKey.Debugger.IsDebugging]);
		// A context whose paths are not at hand carries no values.
		Assert.False(((IClientContext)new PendingContext()).TryGetValue(ClientContextKey.Shell.ActiveSelectionPath, out _));

		// AsDictionary lists the keys the context carries.
		var all = context.AsDictionary();
		string[] expected = { ClientContextKey.Shell.ActiveEditorFileName, ClientContextKey.Shell.ActiveSelectionPath, ClientContextKey.Shell.ActiveSelectionFileName, ClientContextKey.Shell.ActiveSelectionUri };
		Assert.Equal(expected, all.Keys.OrderBy(k => System.Array.IndexOf(expected, k)));
		Assert.Equal("a b.cs", all[ClientContextKey.Shell.ActiveSelectionFileName]);
		Assert.Empty(((IClientContext)new PendingContext()).AsDictionary());
	}

	[Fact]
	public async Task Editor_ActiveTextView_IsTheSnapshotOfTheInvocationDocument()
	{
		var editor = ExtensibilityHosting.CreateExtensibility(new Host()).Editor();
		TextViewSnapshot? view = await editor.GetActiveTextViewAsync(new Context(Full("a.cs")), CancellationToken.None);
		Assert.NotNull(view);
		Assert.Equal("0123456789", view!.Document.Text);
		Assert.Equal(new TextRange(2, 3), view.Selection);
		Assert.Equal(5, view.CaretOffset);
		Assert.Null(await editor.GetActiveTextViewAsync(new Context(null), CancellationToken.None));
		Assert.Null(await editor.GetActiveTextViewAsync(new Context(Full("other.cs")), CancellationToken.None));
	}

	[Fact]
	public async Task Editor_GetEditorOptionValueAsync_ReadsKnownOptions_AndFailsSoftly()
	{
		var editor = ExtensibilityHosting.CreateExtensibility(new Host()).Editor();
		var ct = TestContext.Current.CancellationToken;
		var doc = new TextDocumentSnapshot(Full("a.cs"), "");

		var tabSize = await editor.GetEditorOptionValueAsync(doc, KnownDocumentOptions.TabSizeOption, ct);
		Assert.True(tabSize.Succeeded);
		Assert.Equal(4, tabSize.Value);
		Assert.True((await editor.GetEditorOptionValueAsync(doc, KnownDocumentOptions.ConvertTabsToSpacesOption, ct)).Value);

		// Not reported, unparsable, or no text editor: a failed value with a reason, never an exception.
		var spacing = await editor.GetEditorOptionValueAsync(doc, KnownViewOptions.LineSpacingOption, ct);
		Assert.False(spacing.Succeeded);
		Assert.Contains("TextView/LineSpacing", spacing.Error);
		Assert.Equal(0d, spacing.ValueOrDefault);
		Assert.Throws<InvalidOperationException>(() => spacing.Value);
		Assert.False((await editor.GetEditorOptionValueAsync(doc, new TextDocumentOption<int>("Custom/Bad"), ct)).Succeeded);
		var closed = await editor.GetEditorOptionValueAsync(new TextDocumentSnapshot(Full("other.cs"), ""), KnownDocumentOptions.TabSizeOption, ct);
		Assert.Contains("not open", closed.Error);

		// A custom option with its own parser.
		var custom = new TextViewOption<string[]>("Tabs/TabSize", text => new[] { text });
		Assert.Equal(new[] { "4" }, (await editor.GetEditorOptionValueAsync(doc, custom, ct)).Value);
	}

	sealed class Lens : InvokableCodeLens
	{
		public readonly List<string> Executed = new();
		public bool Disposed;
		readonly string text;
		public Lens(string text) => this.text = text;
		public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult(new CodeLensLabel { Text = text + ":" + codeElementContext.Document.Text.Substring(codeElementContext.Range.Start, codeElementContext.Range.Length), Tooltip = "tip", Image = "Icons.16x16.Find" });
		public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken)
		{
			// The lens's document is the active one and the selection.
			Assert.True(clientContext.TryGetValue(ClientContextKey.Shell.ActiveEditorFileName.Name, out object? active));
			Assert.Equal(codeElementContext.Document.FilePath, active);
			Executed.Add(codeElementContext.Document.FilePath);
			Invalidate();
			return Task.CompletedTask;
		}
		protected override void Dispose(bool disposing) => Disposed = true;
	}

	sealed class PlainLens : CodeLens
	{
		public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken) => Task.FromResult(new CodeLensLabel { Text = "plain" });
	}

	sealed class LensProvider : ICodeLensProvider
	{
		public readonly List<Lens> Created = new();
		public readonly List<CodeElement> Asked = new();
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("test");
		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			Asked.Add(codeElement);
			if (codeElement.Kind.IsOfKind(CodeElementKind.KnownValues.Type))
				return Task.FromResult<CodeLens?>(new PlainLens());
			if (!codeElement.Kind.IsOfKind(CodeElementKind.KnownValues.Method))
				return Task.FromResult<CodeLens?>(null);
			var lens = new Lens(codeElement.Description);
			Created.Add(lens);
			return Task.FromResult<CodeLens?>(lens);
		}
	}

	sealed class Visual : VisualCodeLens
	{
		public OpenDevelop.Extensibility.ToolWindows.RemoteUserControl? Shown;
		public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult(new CodeLensLabel { Text = "3 refs" });
		public string? SelectedPath;
		public override async Task<OpenDevelop.Extensibility.ToolWindows.RemoteUserControl> GetVisualizationAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken)
		{
			SelectedPath = await clientContext.GetSelectedPathAsync(cancellationToken);
			return Shown = new DisposeTracking(codeElementContext.Range.Start);
		}
	}

	sealed class DisposeTracking : OpenDevelop.Extensibility.ToolWindows.RemoteUserControl
	{
		public bool Disposed;
		public DisposeTracking(int start) : base(start, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>") { }
		public override void Dispose() => Disposed = true;
	}

	sealed class VisualProvider : ICodeLensProvider
	{
		public readonly Visual Lens = new();
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("visual");
		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult<CodeLens?>(Lens);
	}

	sealed class MenuLens : MenuCodeLens
	{
		public readonly List<string?> Picked = new();
		public bool Disposed;
		public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult(new CodeLensLabel { Text = "menu" });
		public override Task<IReadOnlyList<DynamicMenuItem>> GetMenuItemsAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<DynamicMenuItem>>(new DynamicMenuItem[] {
				new DynamicMenuCommand("Off", (_, _) => throw new InvalidOperationException()) { IsEnabled = false },
				DynamicMenuItem.Separator,
				new DynamicMenuCommand("Run", async (context, ct) => Picked.Add("run " + await context.GetSelectedPathAsync(ct))) {
					Icon = "Icons.16x16.Run",
					DetailText = "5 ms",
					TooltipText = "Passed",
					Alternate = new DynamicMenuCommand("Debug it", (_, _) => { Picked.Add("debug it"); return Task.CompletedTask; }) { Icon = "Icons.16x16.Bug" },
				},
				DynamicMenuItem.Separator,
				DynamicMenuItem.Separator,
				new DynamicMenuCommand("Debug", (_, _) => { Picked.Add("debug"); return Task.CompletedTask; }),
				DynamicMenuItem.Separator,
			});
		protected override void Dispose(bool isDisposing) => Disposed = true;
	}

	sealed class MenuProvider : ICodeLensProvider
	{
		public readonly List<MenuLens> Created = new();
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("menu");
		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			Created.Add(new MenuLens());
			return Task.FromResult<CodeLens?>(Created[^1]);
		}
	}

	// A menu lens sends its enabled items with the label; the IDE runs the picked one by its index.
	[Fact]
	public async Task CodeLensHost_SendsAMenuLensesItems_AndRunsThePickedOne()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new MenuProvider();
		using var host = new CodeLensHost(provider, () => { });
		var lens = Assert.Single(await host.ProvideAsync(Full("m.cs"), "C Mxy", new[] { new CodeLensElement("Method", "M", "C.M", new TextRange(2, 3)) }, ct));
		Assert.False(lens.Invokable);
		// The disabled item goes, and so do the separators at either end and the repeated one.
		Assert.Equal(new[] {
			new CodeLensMenuItem("Run", "Icons.16x16.Run", "5 ms", "Passed", false, "Debug it", "Icons.16x16.Bug"),
			new CodeLensMenuItem(string.Empty, IsSeparator: true),
			new CodeLensMenuItem("Debug"),
		}, lens.Menu!);
		Assert.True(await host.ExecuteAsync(lens.LensId, ct, 2));
		Assert.True(await host.ExecuteAsync(lens.LensId, ct, 0));
		// An alternate runs by the menu's length plus its item's index; a separator and an item without one run nothing.
		Assert.True(await host.ExecuteAsync(lens.LensId, ct, 3));
		Assert.False(await host.ExecuteAsync(lens.LensId, ct, 1));
		Assert.False(await host.ExecuteAsync(lens.LensId, ct, 5));
		Assert.Equal(new[] { "debug", "run " + Full("m.cs"), "debug it" }, provider.Created[0].Picked);
		Assert.False(await host.ExecuteAsync(lens.LensId, ct));
		Assert.False(await host.ExecuteAsync(lens.LensId, ct, 6));
	}

	// Lenses created one by one as their elements scroll into view stay usable together; one asked for again, or of an
	// older text, goes away.
	[Fact]
	public async Task CodeLensHost_KeepsTheOtherElementsLenses_WhenAskedTo()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new MenuProvider();
		using var host = new CodeLensHost(provider, () => { });
		var first = new[] { new CodeLensElement("Method", "A", "C.A", new TextRange(0, 1)) };
		var second = new[] { new CodeLensElement("Method", "B", "C.B", new TextRange(2, 1)) };
		var a = Assert.Single(await host.ProvideAsync(Full("k.cs"), "A B", first, ct, keepOthers: true));
		var b = Assert.Single(await host.ProvideAsync(Full("k.cs"), "A B", second, ct, keepOthers: true));
		Assert.True(await host.ExecuteAsync(a.LensId, ct, 2));
		Assert.True(await host.ExecuteAsync(b.LensId, ct, 2));
		await host.ProvideAsync(Full("k.cs"), "A B", first, ct, keepOthers: true);
		Assert.Equal(new[] { true, false, false }, provider.Created.Select(l => l.Disposed).ToArray());
		Assert.True(await host.ExecuteAsync(b.LensId, ct, 2));
		await host.ProvideAsync(Full("k.cs"), "A B ", first, ct, keepOthers: true);
		Assert.Equal(new[] { true, true, true, false }, provider.Created.Select(l => l.Disposed).ToArray());
		await host.ProvideAsync(Full("k.cs"), "A B ", second, ct);
		Assert.Equal(new[] { true, true, true, true, false }, provider.Created.Select(l => l.Disposed).ToArray());
	}

	sealed class ProjectRecorder : ICodeLensProvider
	{
		public readonly List<Guid?> Projects = new();
		public readonly List<IReadOnlyDictionary<string, string>> Properties = new();
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("project");
		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			Projects.Add(codeElement.ProjectGuid);
			Properties.Add(codeElementContext.Properties);
			return Task.FromResult<CodeLens?>(null);
		}
	}

	// The provider sees each element's project, or null for a file of none.
	[Fact]
	public async Task CodeLensHost_GivesTheProviderTheElementsProject()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new ProjectRecorder();
		using var host = new CodeLensHost(provider, () => { });
		var guid = Guid.NewGuid();
		await host.ProvideAsync(Full("p.cs"), "C Mxy", new[] {
			new CodeLensElement("Method", "M", "C.M", new TextRange(2, 3), guid, new Dictionary<string, string> { ["k"] = "v" }),
			new CodeLensElement("Type", "C", "C", new TextRange(0, 1)),
		}, ct);
		Assert.Equal(new Guid?[] { guid, null }, provider.Projects);
		Assert.Equal("v", provider.Properties[0]["k"]);
		Assert.Empty(provider.Properties[1]);
	}

	sealed class DocumentRecorder : ICodeLensProvider
	{
		public readonly List<ITextDocumentSnapshot> Documents = new();
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("documents");
		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			Documents.Add(codeElementContext.Document);
			return Task.FromResult<CodeLens?>(null);
		}
	}

	// Lenses resolved one at a time send the same text again; the snapshot, and the line table it builds, is reused for
	// equal text of the same file and not for other text or another file.
	[Fact]
	public async Task CodeLensHost_ReusesTheSnapshotOfEqualText()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new DocumentRecorder();
		using var host = new CodeLensHost(provider, () => { });
		var element = new[] { new CodeLensElement("Method", "A", "C.A", new TextRange(0, 1)) };
		await host.ProvideAsync(Full("s.cs"), "A\nB", element, ct, keepOthers: true);
		await host.ProvideAsync(Full("s.cs"), string.Concat("A\n", "B"), element, ct, keepOthers: true);
		await host.ProvideAsync(Full("s.cs"), "A\nC", element, ct, keepOthers: true);
		await host.ProvideAsync(Full("t.cs"), "A\nC", element, ct, keepOthers: true);
		Assert.Equal(4, provider.Documents.Count);
		Assert.Same(provider.Documents[0], provider.Documents[1]);
		Assert.NotSame(provider.Documents[1], provider.Documents[2]);
		Assert.Equal("A\nC", provider.Documents[2].Text);
		Assert.NotSame(provider.Documents[2], provider.Documents[3]);
		Assert.Equal(Full("t.cs"), ((TextDocumentSnapshot)provider.Documents[3]).FilePath);
		// A full pass (keepOthers false) still reuses it; releasing the file forgets it.
		await host.ProvideAsync(Full("t.cs"), "A\nC", element, ct);
		Assert.Same(provider.Documents[3], provider.Documents[4]);
		host.Release(Full("t.cs"));
		await host.ProvideAsync(Full("t.cs"), "A\nC", element, ct, keepOthers: true);
		Assert.NotSame(provider.Documents[4], provider.Documents[5]);
	}

	// A visual lens is clickable; a click shows its control titled with its label, and disposes the control afterwards.
	[Fact]
	public async Task CodeLensHost_ShowsAVisualLensesControl_WhenItIsClicked()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new VisualProvider();
		var shown = new List<(object DataContext, string Title, bool DisposedWhileShown)>();
		using var host = new CodeLensHost(provider, () => { }, (control, title, _) => {
			shown.Add((control.DataContext, title, ((DisposeTracking)control).Disposed));
			return Task.CompletedTask;
		});
		var results = await host.ProvideAsync(Full("v.cs"), "C Mxy", new[] { new CodeLensElement("Method", "M", "C.M", new TextRange(2, 3)) }, ct);
		Assert.True(Assert.Single(results).Invokable);
		Assert.True(await host.ExecuteAsync(results[0].LensId, ct));
		Assert.Equal(new[] { ((object)2, "3 refs", false) }, shown);
		Assert.True(((DisposeTracking)provider.Lens.Shown!).Disposed);
		Assert.Equal(Full("v.cs"), provider.Lens.SelectedPath);

		// Without a way to show it (a provider that is no ExtensionPart, and none given), a visual lens is not clickable.
		using var bare = new CodeLensHost(new VisualProvider(), () => { });
		var plain = await bare.ProvideAsync(Full("v.cs"), "C Mxy", new[] { new CodeLensElement("Method", "M", "C.M", new TextRange(2, 3)) }, ct);
		Assert.False(plain[0].Invokable);
		Assert.False(await bare.ExecuteAsync(plain[0].LensId, ct));
	}

	[Fact]
	public async Task CodeLensHost_KeepsEachDocumentsNewestLenses_RunsAndInvalidatesThem()
	{
		var ct = TestContext.Current.CancellationToken;
		var provider = new LensProvider();
		int invalidated = 0;
		using var host = new CodeLensHost(provider, () => Interlocked.Increment(ref invalidated));
		var elements = new[] {
			new CodeLensElement("Type", "C", "C", new TextRange(0, 1)),
			new CodeLensElement("Method", "M", "C.M", new TextRange(2, 3)),
			new CodeLensElement("Field", "f", "C.f", new TextRange(6, 1)),
			new CodeLensElement("Method", "Gone", "C.Gone", new TextRange(5, 99)), // outside the text: skipped
		};
		var results = await host.ProvideAsync(Full("a.cs"), "C Mxy f", elements, ct);
		Assert.Equal(new[] { (0, "plain", false), (1, "M:Mxy", true) }, results.Select(r => (r.ElementIndex, r.Text, r.Invokable)).ToArray());
		Assert.Equal(("tip", "Icons.16x16.Find"), (results[1].Tooltip, results[1].Image));
		Assert.Equal(new[] { "C", "C.M", "C.f" }, provider.Asked.Select(e => e.UniqueIdentifier).ToArray());
		Assert.Equal("Method", provider.Asked[1].Kind.Name);
		Assert.Null(provider.Asked[1].ProjectGuid);

		// A click runs the lens with its context; its Invalidate reaches the IDE. A plain lens cannot be run.
		Assert.True(await host.ExecuteAsync(results[1].LensId, ct));
		Assert.Equal(new[] { Full("a.cs") }, provider.Created[0].Executed);
		Assert.Equal(1, invalidated);
		Assert.False(await host.ExecuteAsync(results[0].LensId, ct));

		// Asking again disposes the document's previous lenses (no longer runnable or invalidating), not another document's.
		var other = await host.ProvideAsync(Full("b.cs"), "C Mxy f", elements, ct);
		var again = await host.ProvideAsync(Full("a.cs"), "C Mxy f", elements, ct);
		Assert.True(provider.Created[0].Disposed);
		Assert.False(provider.Created[1].Disposed);
		Assert.False(await host.ExecuteAsync(results[1].LensId, ct));
		provider.Created[0].Invalidate();
		Assert.Equal(1, invalidated);
		Assert.NotEqual(results[1].LensId, again[1].LensId);

		// A closed document's lenses are disposed.
		host.Release(Full("b.cs"));
		Assert.True(provider.Created[1].Disposed);
		Assert.False(await host.ExecuteAsync(other[1].LensId, ct));
		Assert.True(await host.ExecuteAsync(again[1].LensId, ct));
	}

	[Fact]
	public void CodeElementKind_ComparesByName_AndKnowsItsSubKinds()
	{
		Assert.Equal(CodeElementKind.KnownValues.Method, (CodeElementKind)"Method");
		Assert.True(CodeElementKind.Custom("Type.Class").IsOfKind(CodeElementKind.KnownValues.Type));
		Assert.False(CodeElementKind.Custom("Types").IsOfKind(CodeElementKind.KnownValues.Type));
		Assert.Throws<ArgumentException>(() => CodeElementKind.Custom(" "));
		Assert.Throws<ArgumentException>(() => new CodeLensProviderConfiguration(""));
	}

	// VS's TranslatePositionTo/TranslateRangeTo, between two snapshots of one document.
	[Fact]
	public void Snapshots_TranslatePositionsAndRanges()
	{
		var before = new TextDocumentSnapshot("/a.cs", "int x = 1;");
		var inserted = new TextDocumentSnapshot("/a.cs", "int xyz = 1;"); // "yz" inserted at 5
		Assert.Equal(new[] { 4, 5, 7, 10, 12 }, new[] { 4, 5, 5, 8, 10 }.Select((p, i) => inserted.TranslatePositionFrom(before, p, i == 1 ? TextPositionTrackingMode.Negative : TextPositionTrackingMode.Positive)).ToArray());
		var replaced = new TextDocumentSnapshot("/a.cs", "int x = 42;"); // "1" -> "42"
		Assert.Equal((8, 10), (replaced.TranslatePositionFrom(before, 8, TextPositionTrackingMode.Negative), replaced.TranslatePositionFrom(before, 9, TextPositionTrackingMode.Positive)));
		var deleted = new TextDocumentSnapshot("/a.cs", "int  = 1;"); // "x" deleted
		Assert.Equal((4, 4, 5), (deleted.TranslatePositionFrom(before, 4, TextPositionTrackingMode.Positive), deleted.TranslatePositionFrom(before, 5, TextPositionTrackingMode.Negative), deleted.TranslatePositionFrom(before, 6, TextPositionTrackingMode.Negative)));

		var word = new TextRange(4, 1); // "x"
		var grown = new TextDocumentSnapshot("/a.cs", "int _x_ = 1;"); // "_" before and after it
		Assert.Equal(new TextRange(4, 3), grown.TranslateRangeFrom(before, word, TextRangeTrackingMode.EdgeInclusive));
		Assert.Equal(new TextRange(5, 1), new TextDocumentSnapshot("/a.cs", "int _x = 1;").TranslateRangeFrom(before, word, TextRangeTrackingMode.EdgeExclusive));
		Assert.Equal(new TextRange(4, 2), new TextDocumentSnapshot("/a.cs", "int _x = 1;").TranslateRangeFrom(before, word, TextRangeTrackingMode.EdgeInclusive));
		Assert.Equal(word, before.TranslateRangeFrom(before, word, TextRangeTrackingMode.EdgePositive));
		Assert.Equal(new TextRange(4, 3), word.TranslateTo(before, grown, TextRangeTrackingMode.EdgeInclusive));
		Assert.Equal("x_", new string(new TextRange(5, 2).GetCharacters(grown).ToArray()));
		Assert.Throws<ArgumentOutOfRangeException>(() => inserted.TranslatePositionFrom(before, 11, TextPositionTrackingMode.Positive));
	}

	// VS's Uri: a file URI for a full path, an untitled: URI for an unsaved document's name.
	[Fact]
	public void Snapshots_GiveTheDocumentsUri()
	{
		string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "a b.cs");
		var document = new TextDocumentSnapshot(path, "x");
		Assert.Equal((true, path), (document.Uri.IsFile, document.Uri.LocalPath));
		Assert.Equal(document.Uri, new TextViewSnapshot(document, new TextRange(0, 0), 0).Uri);
		var unsaved = new TextDocumentSnapshot("Untitled 1.cs", "");
		Assert.Equal(("untitled", "Untitled 1.cs"), (unsaved.Uri.Scheme, Uri.UnescapeDataString(unsaved.Uri.AbsolutePath)));
	}

	[Fact]
	public async Task Editor_SetSelections_PassesEveryRange_AfterTheBatchsEdits()
	{
		var host = new Host();
		var editor = ExtensibilityHosting.CreateExtensibility(host).Editor();
		var ct = TestContext.Current.CancellationToken;
		var view = new TextViewSnapshot(new TextDocumentSnapshot(Full("a.cs"), "0123456789"), new TextRange(2, 3), 5);
		Assert.Equal(Full("a.cs"), view.FilePath);
		Assert.Equal(new[] { new TextRange(2, 3) }, view.Selections);

		var other = new TextDocumentSnapshot(Full("b.cs"), "xy");
		await editor.EditAsync(b => b.Insert(other, 0, "z").SetSelections(view, new[] { new TextRange(0, 1), new TextRange(4, 2) }), ct);
		Assert.Single(host.Applied);
		var selected = Assert.Single(host.Selected);
		Assert.Equal((Full("a.cs"), "0123456789"), (selected.Path, selected.Text));
		Assert.Equal(new[] { new TextRange(0, 1), new TextRange(4, 2) }, selected.Selections);

		// A snapshot with several selections (a rectangle's lines) reports each; the primary one stays Selection.
		var rectangle = new TextViewSnapshot(view.Document, new TextRange(1, 6), 7, new[] { new TextRange(1, 2), new TextRange(5, 2) });
		Assert.Equal(new[] { new TextRange(1, 2), new TextRange(5, 2) }, rectangle.Selections);
		Assert.Equal(new TextRange(1, 6), rectangle.Selection);
		Assert.Throws<ArgumentOutOfRangeException>(() => new TextViewSnapshot(view.Document, default, 0, new[] { new TextRange(8, 5) }));

		// Not with an edit of the same document, not twice for one view, not outside the snapshot, not empty.
		await Assert.ThrowsAsync<ArgumentException>(() => editor.EditAsync(b => b.Insert(view.Document, 0, "z").SetSelections(view, new[] { new TextRange(0, 0) }), ct));
		var sameView = new TextViewSnapshot(view.Document, default, 0);
		Assert.Throws<ArgumentException>(() => Build(b => b.SetSelections(sameView, new[] { new TextRange(0, 0) }).SetSelections(view, new[] { new TextRange(1, 0) })));
		Assert.Throws<ArgumentOutOfRangeException>(() => Build(b => b.SetSelections(view, new[] { new TextRange(9, 2) })));
		Assert.Throws<ArgumentException>(() => Build(b => b.SetSelections(view, Array.Empty<TextRange>())));
		Assert.Single(host.Selected);

		// The batch is built synchronously, so its argument errors throw from the call itself.
		void Build(Action<EditBatch> build) => _ = editor.EditAsync(build, ct);
	}

	public sealed record PanelState(string Filter, int[] Widths);

	[Fact]
	public async Task Configuration_PersistsStateAsJson_UnderItsKey()
	{
		var host = new Host();
		var configuration = ExtensibilityHosting.CreateExtensibility(host).Configuration();
		var ct = TestContext.Current.CancellationToken;

		Assert.Null(await configuration.GetPersistedStateAsync<PanelState>(ct));
		await configuration.WritePersistedStateAsync(new PanelState("*.cs", new[] { 10, 20 }), ct);
		var back = await configuration.GetPersistedStateAsync<PanelState>(ct);
		Assert.Equal("*.cs", back!.Filter);
		Assert.Equal(new[] { 10, 20 }, back.Widths);
		Assert.Contains("persistedState." + typeof(PanelState).FullName, host.Settings.Keys);

		// An explicit key, a plain value, and a stored value of another shape (read as nothing).
		await configuration.WritePersistedStateAsync("count", 3, ct);
		Assert.Equal(3, await configuration.GetPersistedStateAsync<int>("count", ct));
		host.Settings["persistedState.broken"] = "{ not json";
		Assert.Null(await configuration.GetPersistedStateAsync<PanelState>("broken", ct));
		await Assert.ThrowsAsync<ArgumentException>(() => configuration.GetPersistedStateAsync<int>(" ", ct));
	}

	[Fact]
	public void TextRange_ContainsIntersectsAndOverlaps_AsVSDefinesThem()
	{
		var range = new TextRange(2, 3); // 2, 3, 4
		Assert.False(range.IsEmpty);
		Assert.True(new TextRange(5, 0).IsEmpty);
		Assert.Equal(new[] { false, true, true, true, false }, new[] { 1, 2, 3, 4, 5 }.Select(range.Contains).ToArray());
		Assert.True(range.Contains(new TextRange(3, 2)));
		Assert.True(range.Contains(new TextRange(5, 0)));
		Assert.False(range.Contains(new TextRange(4, 2)));

		// Touching ranges intersect (empty intersection) but do not overlap.
		var touching = new TextRange(5, 2);
		Assert.True(range.IntersectsWith(touching));
		Assert.False(range.OverlapsWith(touching));
		Assert.Equal(new TextRange(5, 0), range.Intersection(touching));
		Assert.Null(range.Overlap(touching));
		Assert.Null(range.Intersection(new TextRange(6, 1)));
		Assert.Equal(new TextRange(4, 1), range.Overlap(new TextRange(4, 5)));

		Assert.Equal(new TextRange(3, 2), range.Slice(1, 2));
		Assert.Throws<ArgumentOutOfRangeException>(() => range.Slice(2, 2));
		var doc = new TextDocumentSnapshot(Full("a.cs"), "0123456789");
		Assert.Equal("234", range.GetText(doc));
		Assert.Throws<ArgumentOutOfRangeException>(() => new TextRange(8, 5).GetText(doc));
	}

	[Fact]
	public void TextDocumentSnapshot_Lines_SplitAtEveryLineBreakKind()
	{
		var doc = new TextDocumentSnapshot(Full("a.cs"), "ab\r\nc\rd\n");
		Assert.Equal(4, doc.Lines.Count);
		Assert.Equal(new[] { "ab", "c", "d", "" }, doc.Lines.Select(l => l.Text).ToArray());
		Assert.Equal(new[] { "\r\n", "\r", "\n", "" }, doc.Lines.Select(l => l.GetLineBreakText()).ToArray());
		Assert.Equal("ab\r\n", doc.Lines[0].TextIncludingLineBreak);
		Assert.Equal(new TextRange(6, 1), doc.Lines[2].Range);
		Assert.Equal(2, doc.Lines[0].LineBreakLength);
		Assert.Same(doc, doc.Lines[1].Document);
		Assert.Equal('c', doc[4]);

		// Positions inside a line break belong to the line it ends; the end of the text to the last line.
		Assert.Equal(new[] { 0, 0, 0, 0, 1, 1, 2, 2, 3 }, Enumerable.Range(0, doc.Length + 1).Select(doc.GetLineNumberFromPosition).ToArray());
		Assert.Equal(1, doc.GetLineFromPosition(4).LineNumber);
		Assert.Throws<ArgumentOutOfRangeException>(() => doc.GetLineNumberFromPosition(doc.Length + 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => doc.Lines[4]);

		var empty = new TextDocumentSnapshot(Full("b.cs"), "");
		Assert.Equal("", Assert.Single(empty.Lines).Text);
		Assert.Equal(0, empty.GetLineNumberFromPosition(0));
	}

	[Fact]
	public async Task Editor_EditAsync_SendsTheBatch_AndRejectsInvalidEdits()
	{
		var host = new Host();
		var editor = ExtensibilityHosting.CreateExtensibility(host).Editor();
		var doc = new TextDocumentSnapshot(Full("a.cs"), "0123456789");

		EditResponse response = await editor.EditAsync(b => b.Insert(doc, 0, "x").Replace(doc, new TextRange(4, 2), "yy").Delete(doc, new TextRange(9, 1)), CancellationToken.None);
		Assert.Equal(3, host.Applied.Count);
		Assert.True(response.Succeeded);
		Assert.Equal("", response.Message);
		var result = Assert.Single(response.DocumentEditResults);
		Assert.Same(doc, result.Key);
		Assert.Equal(EditResult.Applied, result.Value.EditResult);
		Assert.Equal(Full("a.cs"), ((TextDocumentSnapshot)result.Value.After!).FilePath);
		Assert.Empty(response.TextViewEditResults);
		Assert.All(host.Applied, e => Assert.Same(doc, e.Document));

		host.Applied.Clear();
		await editor.EditAsync(_ => { }, CancellationToken.None);
		Assert.Empty(host.Applied);

		// Overlapping ranges, two insertions at one offset, ranges outside the snapshot, two snapshots of one file.
		await Assert.ThrowsAsync<ArgumentException>(() => editor.EditAsync(b => b.Replace(doc, new TextRange(1, 3), "a").Replace(doc, new TextRange(3, 1), "b"), CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => editor.EditAsync(b => b.Insert(doc, 2, "a").Insert(doc, 2, "b"), CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => editor.EditAsync(b => b.Delete(doc, new TextRange(8, 3)), CancellationToken.None));
		var other = new TextDocumentSnapshot(Full("a.cs"), "0123456789");
		await Assert.ThrowsAsync<ArgumentException>(() => editor.EditAsync(b => b.Insert(doc, 0, "a").Insert(other, 5, "b"), CancellationToken.None));
		Assert.Empty(host.Applied);

		// Adjacent edits (one ends where the next starts) are fine.
		await editor.EditAsync(b => b.Replace(doc, new TextRange(0, 2), "a").Replace(doc, new TextRange(2, 2), "b"), CancellationToken.None);
		Assert.Equal(2, host.Applied.Count);
	}

	// The host applies a document's edits in SDExtensibilityHost.OrderForApplication order against the live text;
	// applying them to a string the same way must give the result the snapshot offsets describe.
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Host_AppliesAnInsertionAndAReplacementAtOneOffsetAsTheSnapshotDescribes(bool insertFirst)
	{
		var doc = new TextDocumentSnapshot(Full("a.cs"), "0123456789");
		var insert = new DocumentEdit(doc, new TextRange(3, 0), "a");
		var replace = new DocumentEdit(doc, new TextRange(3, 2), "b");
		var later = new DocumentEdit(doc, new TextRange(7, 1), "c");
		DocumentEdit[] added = insertFirst ? new[] { insert, replace, later } : new[] { later, replace, insert };

		string text = doc.Text;
		foreach (DocumentEdit edit in ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.OrderForApplication(added))
			text = text.Remove(edit.Range.Start, edit.Range.Length).Insert(edit.Range.Start, edit.NewText);

		Assert.Equal("012ab56c89", text);
	}

	// SDExtensibilityHost.PlanEdits is the check ApplyEditsAsync runs on the main thread before changing anything.
	sealed class FakeEditor(string text)
	{
		public string Text = text;
	}

	[Fact]
	public void Host_PlanEdits_RejectsStaleSnapshots_AndOneFileUnderTwoSpellings()
	{
		var editor = new FakeEditor("0123456789");
		// A case-insensitive file system: both spellings open the same editor.
		FakeEditor? Find(string path) => string.Equals(path, Full("a.cs"), StringComparison.OrdinalIgnoreCase) ? editor : null;
		var upper = new TextDocumentSnapshot(Full("A.cs"), "0123456789");
		var lower = new TextDocumentSnapshot(Full("a.cs"), "0123456789");

		var plan = ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.PlanEdits(
			new[] { new DocumentEdit(lower, new TextRange(0, 1), "x"), new DocumentEdit(lower, new TextRange(5, 1), "y") }, Find, e => e.Text);
		var (planned, plannedEdits) = Assert.Single(plan);
		Assert.Same(editor, planned);
		Assert.Equal(new[] { 5, 0 }, plannedEdits.Select(e => e.Range.Start));

		Assert.Throws<ArgumentException>(() => ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.PlanEdits(
			new[] { new DocumentEdit(upper, new TextRange(0, 1), "x"), new DocumentEdit(lower, new TextRange(0, 2), "y") }, Find, e => e.Text));

		editor.Text = "changed";
		Assert.Throws<DocumentChangedException>(() => ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.PlanEdits(
			new[] { new DocumentEdit(lower, new TextRange(0, 1), "x") }, Find, e => e.Text));
		Assert.Throws<DocumentChangedException>(() => ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.PlanEdits(
			new[] { new DocumentEdit(new TextDocumentSnapshot(Full("b.cs"), ""), new TextRange(0, 0), "x") }, Find, e => e.Text));
	}

	// HasUserSelectableDefaultItem (VS's): the options page stores the picked item beside the list; extensions read its index.
	[Fact]
	public async Task Settings_ReadTheUserSelectedDefaultItemsIndex()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var paths = OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.defaults", "Paths", new[] { "bin", "obj" });
		paths.HasUserSelectableDefaultItem = true;
		string key = OpenDevelop.Extensibility.Settings.SettingsExtensibility.DefaultItemId(paths.Id);
		Assert.Null(await settings.ReadDefaultItemIndexAsync(paths, CancellationToken.None));
		host.Settings[key] = "[\"obj\"]";
		Assert.Equal(1, await settings.ReadDefaultItemIndexAsync(paths, CancellationToken.None)); // in the default list
		host.Settings[paths.Id] = "[\"src\",\"obj\",\"bin\"]";
		Assert.Equal(1, await settings.ReadDefaultItemIndexAsync(paths, CancellationToken.None));
		host.Settings[paths.Id] = "[\"src\"]";
		Assert.Null(await settings.ReadDefaultItemIndexAsync(paths, CancellationToken.None)); // no longer in the list
		paths.HasUserSelectableDefaultItem = false;
		Assert.Null(await settings.ReadDefaultItemIndexAsync(paths, CancellationToken.None));
		var flag = OpenDevelop.Extensibility.Settings.Setting.Boolean("sample.notalist", "Flag", true);
		await Assert.ThrowsAsync<ArgumentException>(() => settings.ReadDefaultItemIndexAsync(flag, CancellationToken.None));
	}

	[Fact]
	public async Task Settings_ReadDefaults_RoundTripValues_AndFallBackOnUnreadableText()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var flag = OpenDevelop.Extensibility.Settings.Setting.Boolean("sample.flag", "Flag", true);
		var count = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.count", "Count", 3);
		var name = OpenDevelop.Extensibility.Settings.Setting.String("sample.name", "Name", "x");

		Assert.True(await settings.ReadEffectiveValueAsync(flag, CancellationToken.None));
		Assert.Equal(3, await settings.ReadEffectiveValueAsync(count, CancellationToken.None));
		Assert.Equal("x", await settings.ReadEffectiveValueAsync(name, CancellationToken.None));

		await settings.WriteValueAsync(flag, false, CancellationToken.None);
		await settings.WriteValueAsync(count, -42, CancellationToken.None);
		await settings.WriteValueAsync(name, "hello", CancellationToken.None);
		Assert.Equal(new Dictionary<string, string> { ["sample.flag"] = "False", ["sample.count"] = "-42", ["sample.name"] = "hello" }, host.Settings);
		Assert.False(await settings.ReadEffectiveValueAsync(flag, CancellationToken.None));
		Assert.Equal(-42, await settings.ReadEffectiveValueAsync(count, CancellationToken.None));
		Assert.Equal("hello", await settings.ReadEffectiveValueAsync(name, CancellationToken.None));

		host.Settings["sample.count"] = "not a number";
		Assert.Equal(3, await settings.ReadEffectiveValueAsync(count, CancellationToken.None));
		// A placement names a further category by its full id (VS's SettingPlacement).
		var inner = new OpenDevelop.Extensibility.Settings.SettingCategory("inner", "Inner", new OpenDevelop.Extensibility.Settings.SettingCategory("outer", "Outer"));
		count.Placements = new[] { new OpenDevelop.Extensibility.Settings.SettingPlacement(inner) { Order = 2 }, new OpenDevelop.Extensibility.Settings.SettingPlacement("other") };
		Assert.Equal(new[] { ("outer.inner", (int?)2), ("other", null) }, count.Placements.Select(p => (p.Category, p.Order)));
		Assert.Empty(name.Placements);

		// A read result says why stored text could not be read (VS's SettingValue).
		var read = await settings.ReadValueAsync(count, CancellationToken.None);
		Assert.False(read.Succeeded);
		Assert.Equal("sample.count", read.SettingId);
		Assert.Equal(3, read.ValueOrDefault);
		var conversion = Assert.Throws<OpenDevelop.Extensibility.Settings.SettingsReadValueConversionException>(() => read.Value);
		Assert.Same(read.Error, conversion);
		Assert.Equal("sample.count", conversion.SettingId);
		var readName = await settings.ReadValueAsync(name, CancellationToken.None);
		Assert.True(readName.Succeeded);
		Assert.Equal("hello", readName.Value);
		Assert.Null(readName.Error);
		var tags = OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.tags", "Tags", new[] { "a" });
		tags.MinArrayLength = 1;
		Assert.False(tags.HasUserSelectableDefaultItem);
		tags.HasUserSelectableDefaultItem = true;
		Assert.Equal(new[] { "a" }, (await settings.ReadValueAsync(tags, CancellationToken.None)).Value); // nothing stored: the default
		host.Settings["sample.tags"] = "[]";
		var tooShort = await settings.ReadValueAsync(tags, CancellationToken.None);
		Assert.IsType<OpenDevelop.Extensibility.Settings.SettingsReadFailedValidationException>(tooShort.Error);
		Assert.Equal(new[] { "a" }, tooShort.ValueOrDefault);

		// Several at once: each id maps to its effective value, the default for unreadable text.
		var values = await settings.ReadEffectiveValuesAsync(new OpenDevelop.Extensibility.Settings.Setting[] { flag, count, name }, CancellationToken.None);
		Assert.Equal(new Dictionary<string, object?> { ["sample.flag"] = false, ["sample.count"] = 3, ["sample.name"] = "hello" }, values);
		Assert.Throws<ArgumentException>(() => { _ = settings.ReadEffectiveValuesAsync(new OpenDevelop.Extensibility.Settings.Setting[] { flag, flag }, CancellationToken.None); });
		Assert.Throws<ArgumentNullException>(() => { _ = settings.ReadEffectiveValuesAsync(null!, CancellationToken.None); });

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Boolean("noDot", "x", false));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Boolean("a..b", "x", false));
	}

	[Fact]
	public async Task Settings_EnumRangeAndBatchWrites()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var level = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.level", "Level", 5, minimum: 1, maximum: 9);
		var style = OpenDevelop.Extensibility.Settings.Setting.Enum("sample.style", "Style", "double",
			new("single", "Single"), new("double", "Double"));
		Assert.Equal((1, 9), (level.Minimum, level.Maximum));
		Assert.Equal(new[] { "single", "double" }, style.EnumEntries!.Select(e => e.Id));
		Assert.Null(OpenDevelop.Extensibility.Settings.Setting.String("sample.s", "S", "").EnumEntries);

		// Values outside the range or the entries are refused before anything is stored...
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => settings.WriteValueAsync(level, 10, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(style, "triple", CancellationToken.None));
		Assert.Throws<ArgumentOutOfRangeException>(() => { _ = settings.WriteAsync(b => { b.WriteSetting(level, 3); b.WriteSetting(level, 0); }, "Bad", CancellationToken.None); });
		Assert.Empty(host.Settings);

		// ...and read as the default when stored anyway.
		host.Settings["sample.level"] = "0";
		host.Settings["sample.style"] = "triple";
		Assert.Equal(5, await settings.ReadEffectiveValueAsync(level, CancellationToken.None));
		Assert.Equal("double", await settings.ReadEffectiveValueAsync(style, CancellationToken.None));

		// A batch stores all its writes; a setting written twice keeps the last value.
		var response = await settings.WriteAsync(b => {
			b.WriteSetting(level, 2);
			b.WriteSetting(style, "single");
			b.WriteSetting(level, 9);
		}, "Sample change", CancellationToken.None);
		Assert.Equal(9, await settings.ReadEffectiveValueAsync(level, CancellationToken.None));
		Assert.Equal("single", await settings.ReadEffectiveValueAsync(style, CancellationToken.None));
		// The response (VS's SettingsWriteResponse) has one result per written setting.
		Assert.Equal(OpenDevelop.Extensibility.Settings.SettingsWriteResponse.ResultCode.Success, response.Result);
		Assert.Equal(new[] { ("sample.style", true), ("sample.level", true) },
			response.ChangeResults.Select(c => (c.SettingFullIdentifier, c.CommitWillChangeEffectiveValue)));
		Assert.All(response.ChangeResults, c => Assert.True(c.Succeeded));
		// Storing the current value, or the default over unreadable text that reads as it, changes nothing.
		host.Settings["sample.style"] = "triple";
		response = await settings.WriteAsync(b => { b.WriteSetting(level, 9); b.WriteSetting(style, "double"); }, "Same", CancellationToken.None);
		Assert.All(response.ChangeResults, c => Assert.False(c.CommitWillChangeEffectiveValue));
		Assert.Empty((await settings.WriteAsync(_ => { }, "Nothing", CancellationToken.None)).ChangeResults);

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Enum("sample.e", "E", "x", new OpenDevelop.Extensibility.Settings.EnumSettingEntry("a", "A")));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Enum("sample.e", "E", "a", new("a", "A"), new("a", "B")));
		Assert.Throws<ArgumentOutOfRangeException>(() => OpenDevelop.Extensibility.Settings.Setting.Integer("sample.i", "I", 0, minimum: 1));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Integer("sample.i", "I", 0, minimum: 1, maximum: -1));
	}

	[Fact]
	public async Task Settings_DecimalsKeepTheirRange_AndTheInvariantCulture()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var ratio = OpenDevelop.Extensibility.Settings.Setting.Decimal("sample.ratio", "Ratio", 1.5m, minimum: 0.5m, maximum: 2.25m);
		Assert.Equal((0.5m, 2.25m), (ratio.DecimalMinimum, ratio.DecimalMaximum));

		await settings.WriteValueAsync(ratio, 2.25m, CancellationToken.None);
		Assert.Equal("2.25", host.Settings["sample.ratio"]);
		Assert.Equal(2.25m, await settings.ReadEffectiveValueAsync(ratio, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => settings.WriteValueAsync(ratio, 2.26m, CancellationToken.None));

		host.Settings["sample.ratio"] = "0.4";
		Assert.Equal(1.5m, await settings.ReadEffectiveValueAsync(ratio, CancellationToken.None));
		// A comma is neither a decimal point nor a thousands separator in storage, even without a maximum.
		var open = OpenDevelop.Extensibility.Settings.Setting.Decimal("sample.open", "Open", 1.5m);
		host.Settings["sample.open"] = "1,75";
		Assert.Equal(1.5m, await settings.ReadEffectiveValueAsync(open, CancellationToken.None));

		Assert.Throws<ArgumentOutOfRangeException>(() => OpenDevelop.Extensibility.Settings.Setting.Decimal("sample.d", "D", 0m, minimum: 1m));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.Decimal("sample.d", "D", 0m, minimum: 1m, maximum: -1m));
	}

	[Fact]
	public async Task Settings_StringArraysAreJsonLists_ThatKeepTheirItemRules()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var paths = OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.paths", "Paths", new[] { "bin", "obj" }, minStringLength: 1, maxStringLength: 8, uniqueItems: true);
		Assert.Equal((1, 8, true), (paths.MinStringLength, paths.MaxStringLength, paths.UniqueItems));

		// The default is handed out as a copy.
		string[] first = await settings.ReadEffectiveValueAsync(paths, CancellationToken.None);
		first[0] = "changed";
		Assert.Equal(new[] { "bin", "obj" }, await settings.ReadEffectiveValueAsync(paths, CancellationToken.None));

		await settings.WriteValueAsync(paths, new[] { "out", "\"q\"" }, CancellationToken.None);
		Assert.Equal("[\"out\",\"\\u0022q\\u0022\"]", host.Settings["sample.paths"]);
		Assert.Equal(new[] { "out", "\"q\"" }, await settings.ReadEffectiveValueAsync(paths, CancellationToken.None));

		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(paths, new[] { "a", "a" }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(paths, new[] { "" }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(paths, new[] { "much too long" }, CancellationToken.None));

		foreach (string bad in new[] { "not json", "{}", "[1]", "[null]", "[\"x\",\"x\"]" }) {
			host.Settings["sample.paths"] = bad;
			Assert.Equal(new[] { "bin", "obj" }, await settings.ReadEffectiveValueAsync(paths, CancellationToken.None));
		}
		host.Settings["sample.paths"] = "[]";
		Assert.Empty(await settings.ReadEffectiveValueAsync(paths, CancellationToken.None));

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.s", "S", new[] { "x", "x" }, uniqueItems: true));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.s", "S", new string[0], minStringLength: 3, maxStringLength: 2));
	}

	[Fact]
	public async Task Settings_EnumArraysSelectDistinctEntries()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var langs = OpenDevelop.Extensibility.Settings.Setting.EnumArray("sample.langs", "Languages",
			new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("cs", "C#"), new("vb", "VB"), new("fs", "F#") }, new[] { "cs" });
		Assert.Equal(new[] { "cs", "vb", "fs" }, langs.EnumEntries!.Select(e => e.Id));
		Assert.True(langs.UniqueItems);

		await settings.WriteValueAsync(langs, new[] { "fs", "cs" }, CancellationToken.None);
		Assert.Equal("[\"fs\",\"cs\"]", host.Settings["sample.langs"]);
		Assert.Equal(new[] { "fs", "cs" }, await settings.ReadEffectiveValueAsync(langs, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(langs, new[] { "cs", "cs" }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(langs, new[] { "py" }, CancellationToken.None));

		host.Settings["sample.langs"] = "[\"py\"]";
		Assert.Equal(new[] { "cs" }, await settings.ReadEffectiveValueAsync(langs, CancellationToken.None));

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.EnumArray("sample.e", "E", new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("a", "A") }, new[] { "b" }));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.EnumArray("sample.e", "E", System.Array.Empty<OpenDevelop.Extensibility.Settings.EnumSettingEntry>(), System.Array.Empty<string>()));
	}

	[Fact]
	public async Task Settings_TolerantEnumArrays_SkipStoredIdsThatAreNoEntry()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var langs = OpenDevelop.Extensibility.Settings.Setting.EnumArray("sample.langs", "Languages",
			new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("cs", "C#"), new("vb", "VB") }, new[] { "cs" }, toleratesInvalidValues: true);
		Assert.True(langs.ToleratesInvalidValues);
		host.Settings["sample.langs"] = "[\"vb\",\"py\",\"vb\"]";
		Assert.Equal(new[] { "vb" }, await settings.ReadEffectiveValueAsync(langs, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(langs, new[] { "py" }, CancellationToken.None));
	}

	[Fact]
	public async Task Settings_ListLengthLimits_RejectWritesAndFallBackOnRead()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var hosts = OpenDevelop.Extensibility.Settings.Setting.StringArray("sample.hosts", "Hosts", new[] { "a" });
		hosts.MinArrayLength = 1;
		hosts.MaxArrayLength = 2;
		Assert.True(hosts.AcceptsArrayLength(2));
		Assert.False(hosts.AcceptsArrayLength(0));
		Assert.False(hosts.AcceptsArrayLength(3));

		await settings.WriteValueAsync(hosts, new[] { "x", "y" }, CancellationToken.None);
		Assert.Equal("[\"x\",\"y\"]", host.Settings["sample.hosts"]);
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(hosts, new[] { "x", "y", "z" }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(hosts, System.Array.Empty<string>(), CancellationToken.None));

		host.Settings["sample.hosts"] = "[]";
		Assert.Equal(new[] { "a" }, await settings.ReadEffectiveValueAsync(hosts, CancellationToken.None));

		// The limits apply to lists only.
		var name = OpenDevelop.Extensibility.Settings.Setting.String("sample.n", "N", "x");
		name.MinArrayLength = 5;
		await settings.WriteValueAsync(name, "y", CancellationToken.None);
		Assert.Equal("y", await settings.ReadEffectiveValueAsync(name, CancellationToken.None));
	}

	[Theory]
	[InlineData("date", "2026-12-08", "2026-13-01")]
	[InlineData("time", "07:30", "7.30")]
	[InlineData("time", "23:59:59", "24:00")]
	[InlineData("email", "a@b.org", "a@b")]
	[InlineData("integerPair", "-3, 4", "3,4,5")]
	[InlineData("ipv4", "192.168.0.1", "256.1.1.1")]
	[InlineData("ipv4", "10.0.0.255", "1.2.3")]
	[InlineData("uri", "https://example.org/x", "relative/path")]
	public void SettingStringFormats_AcceptTheirOwnShape(string name, string good, string bad)
	{
		var format = OpenDevelop.Extensibility.Settings.SettingStringFormat.FromName(name)!.Value;
		Assert.Equal(name, format.Name);
		Assert.True(format.Accepts(good));
		Assert.False(format.Accepts(bad));
		Assert.True(format.Accepts(""));   // no value
		Assert.False(format.Accepts(null));
	}

	[Fact]
	public async Task Settings_FormattedStrings_RefuseAndIgnoreTextOutsideTheirFormat()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var server = OpenDevelop.Extensibility.Settings.Setting.FormattedString("sample.server", "Server", OpenDevelop.Extensibility.Settings.SettingStringFormat.Uri(), "https://localhost/");
		Assert.Equal("uri", server.StringFormat!.Value.Name);
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(server, "not a uri", CancellationToken.None));
		await settings.WriteValueAsync(server, "http://example.org/", CancellationToken.None);
		Assert.Equal("http://example.org/", await settings.ReadEffectiveValueAsync(server, CancellationToken.None));
		host.Settings["sample.server"] = "nope";
		Assert.Equal("https://localhost/", await settings.ReadEffectiveValueAsync(server, CancellationToken.None));

		var hosts = OpenDevelop.Extensibility.Settings.Setting.FormattedStringArray("sample.hosts", "Hosts", OpenDevelop.Extensibility.Settings.SettingStringFormat.Ipv4(), new[] { "127.0.0.1" }, uniqueItems: true);
		await settings.WriteValueAsync(hosts, new[] { "10.0.0.1", "10.0.0.2" }, CancellationToken.None);
		Assert.Equal("[\"10.0.0.1\",\"10.0.0.2\"]", host.Settings["sample.hosts"]);
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(hosts, new[] { "10.0.0.1", "10.0.0.1" }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(hosts, new[] { "localhost" }, CancellationToken.None));
		host.Settings["sample.hosts"] = "[\"999.0.0.1\"]";
		Assert.Equal(new[] { "127.0.0.1" }, await settings.ReadEffectiveValueAsync(hosts, CancellationToken.None));

		Assert.Equal("path:folder", OpenDevelop.Extensibility.Settings.SettingStringFormat.FromName("path:folder")!.Value.Name);
		Assert.Equal("path:folder", (string)OpenDevelop.Extensibility.Settings.SettingStringFormat.Path(OpenDevelop.Extensibility.Settings.SettingPathKind.Folder));
		Assert.Null(OpenDevelop.Extensibility.Settings.SettingStringFormat.FromName("unknown"));
		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.FormattedString("sample.d", "D", OpenDevelop.Extensibility.Settings.SettingStringFormat.Date(), "today"));
	}

	[Fact]
	public async Task Settings_ObjectArrayItemProperties_CanRequireUniqueValues()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var name = new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.String("name", "Name", "") { Uniqueness = OpenDevelop.Extensibility.Settings.SettingUniquenessConstraint.CaseInsensitive };
		var rules = OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.rules", "Rules", new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] { name }, System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItem>());
		OpenDevelop.Extensibility.Settings.ArraySettingItem Item(string n) => new(new Dictionary<string, object> { ["name"] = n });
		Assert.Equal("caseInsensitive", (string)OpenDevelop.Extensibility.Settings.SettingUniquenessConstraint.CaseInsensitive);

		await settings.WriteValueAsync(rules, new[] { Item("a"), Item("b") }, CancellationToken.None);
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(rules, new[] { Item("a"), Item("A") }, CancellationToken.None));
		name.Uniqueness = OpenDevelop.Extensibility.Settings.SettingUniquenessConstraint.CaseSensitive;
		await settings.WriteValueAsync(rules, new[] { Item("a"), Item("A") }, CancellationToken.None);
	}

	// ArraySettingItemProperty.EnvironmentVariableDefault (VS's): a property an item leaves out takes the variable's valid value.
	[Fact]
	public async Task Settings_ItemPropertiesDefaultToTheirEnvironmentVariable()
	{
		string variable = "OD_TEST_ITEM_DEFAULT_" + Guid.NewGuid().ToString("N");
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var port = new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Integer("port", "Port", 80) { Minimum = 1, EnvironmentVariableDefault = variable };
		var name = new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.String("name", "Name", "");
		var servers = OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.envServers", "Servers", new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] { name, port }, System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItem>());
		host.Settings["sample.envServers"] = "[{\"name\":\"a\"},{\"name\":\"b\",\"port\":9}]";
		try {
			Environment.SetEnvironmentVariable(variable, "8080");
			Assert.Equal(new object[] { 8080, 9 }, (await settings.ReadEffectiveValueAsync(servers, CancellationToken.None)).Select(i => i["port"]));
			Environment.SetEnvironmentVariable(variable, "0"); // below the minimum: the declared default
			Assert.Equal(80, (await settings.ReadEffectiveValueAsync(servers, CancellationToken.None))[0]["port"]);
		} finally {
			Environment.SetEnvironmentVariable(variable, null);
		}
		Assert.Equal(80, (await settings.ReadEffectiveValueAsync(servers, CancellationToken.None))[0]["port"]);
	}

	[Fact]
	public async Task Settings_OpenEnumItemProperties_StoreValuesOutsideTheirEntries()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var shell = new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Enum("shell", "Shell", new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("bash", "Bash") }, "bash");
		var hosts = OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.hosts", "Hosts", new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] { shell }, System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItem>());
		var fish = new[] { new OpenDevelop.Extensibility.Settings.ArraySettingItem(new Dictionary<string, object> { ["shell"] = "fish" }) };
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(hosts, fish, CancellationToken.None));
		shell.AllowsFreeformInput = true;
		await settings.WriteValueAsync(hosts, fish, CancellationToken.None);
		Assert.Equal("fish", (await settings.ReadEffectiveValueAsync(hosts, CancellationToken.None))[0]["shell"]);
	}

	sealed class Rule : OpenDevelop.Extensibility.Settings.IArraySettingItemConvertible
	{
		public string Name = "";

		public void ReadArraySettingItem(OpenDevelop.Extensibility.Settings.ArraySettingItem item) => Name = (string)item["name"];

		public OpenDevelop.Extensibility.Settings.ArraySettingItem WriteArraySettingItem() => new(new Dictionary<string, object> { ["name"] = Name });
	}

	// IArraySettingItemConvertible (VS's): a batch writes an object array from the extension's own objects.
	[Fact]
	public async Task Settings_BatchWritesConvertibleObjects_IntoAnObjectArray()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var name = new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.String("name", "Name", "");
		var rules = OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.rules", "Rules", new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] { name }, System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItem>());
		await settings.WriteAsync(b => b.WriteSetting(rules, new[] { new Rule { Name = "a" }, new Rule { Name = "b" } }), "Rules", CancellationToken.None);
		var read = (await settings.ReadEffectiveValueAsync(rules, CancellationToken.None)).Select(item => { var rule = new Rule(); rule.ReadArraySettingItem(item); return rule.Name; });
		Assert.Equal(new[] { "a", "b" }, read);
		Assert.Throws<ArgumentException>(() => { _ = settings.WriteAsync(b => b.WriteSetting(rules, new Rule[] { null! }), "Bad", CancellationToken.None); });
	}

	[Fact]
	public async Task Settings_ObjectArraysStoreTypedItems_AndCompleteMissingProperties()
	{
		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		var servers = OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.servers", "Servers",
			new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty[] {
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.String("name", "Name", "local") { MinStringLength = 1 },
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Integer("port", "Port", 80) { Minimum = 1, Maximum = 65535 },
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Decimal("weight", "Weight", 1.5m),
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Boolean("tls", "TLS", false),
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Enum("kind", "Kind", new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("web", "Web"), new("db", "Database") }, "web"),
				new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.FormattedString("url", "URL", OpenDevelop.Extensibility.Settings.SettingStringFormat.Uri(), ""),
			},
			new[] { new OpenDevelop.Extensibility.Settings.ArraySettingItem(new Dictionary<string, object> { ["name"] = "a" }) },
			uniqueItems: true);
		Assert.Equal(new[] { "name", "port", "weight", "tls", "kind", "url" }, servers.ItemProperties!.Select(p => p.Id));
		Assert.Equal(new[] { "string", "integer", "number", "boolean", "enum", "string" }, servers.ItemProperties!.Select(p => p.Type));

		// The default was completed with every property's default, and every read hands out new items.
		var first = await settings.ReadEffectiveValueAsync(servers, CancellationToken.None);
		Assert.Equal(("a", 80, 1.5m, false, "web", ""), (first[0].GetValue<string>("name"), first[0].GetValue<int>("port"), first[0].GetValue<decimal>("weight"), first[0].GetValue<bool>("tls"), first[0].GetValue<string>("kind"), first[0].GetValue<string>("url")));
		first[0]["name"] = "changed";
		Assert.Equal("a", (await settings.ReadEffectiveValueAsync(servers, CancellationToken.None))[0].GetValue<string>("name"));

		var item = new OpenDevelop.Extensibility.Settings.ArraySettingItem(new Dictionary<string, object> { ["name"] = "db1", ["port"] = 5432, ["tls"] = true, ["kind"] = "db" });
		Assert.True(item.TryGetValue("port", out int port) && port == 5432);
		Assert.False(item.TryGetValue("port", out string _));
		await settings.WriteValueAsync(servers, new[] { item }, CancellationToken.None);
		Assert.Equal("""[{"name":"db1","port":5432,"weight":1.5,"tls":true,"kind":"db","url":""}]""", host.Settings["sample.servers"]);
		var read = Assert.Single(await settings.ReadEffectiveValueAsync(servers, CancellationToken.None));
		Assert.Equal(("db1", 5432, true, "db"), (read.GetValue<string>("name"), read.GetValue<int>("port"), read.GetValue<bool>("tls"), read.GetValue<string>("kind")));

		OpenDevelop.Extensibility.Settings.ArraySettingItem With(string key, object value) => new(new Dictionary<string, object> { [key] = value });
		foreach (var bad in new[] { With("port", 0), With("port", "80"), With("kind", "cache"), With("url", "relative"), With("name", ""), With("other", 1) })
			await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(servers, new[] { bad }, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => settings.WriteValueAsync(servers, new[] { With("name", "x"), With("name", "x") }, CancellationToken.None));

		foreach (string stored in new[] { "nope", "{}", "[1]", """[{"port":"80"}]""", """[{"other":1}]""", """[{"tls":"true"}]""" }) {
			host.Settings["sample.servers"] = stored;
			Assert.Equal("a", Assert.Single(await settings.ReadEffectiveValueAsync(servers, CancellationToken.None)).GetValue<string>("name"));
		}
		host.Settings["sample.servers"] = """[{"name":"b","port":8080}]""";
		Assert.Equal(("b", 8080, "web"), (await settings.ReadEffectiveValueAsync(servers, CancellationToken.None)) is [var only] ? (only.GetValue<string>("name"), only.GetValue<int>("port"), only.GetValue<string>("kind")) : default);

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.Setting.ObjectArray("sample.o", "O", System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItemProperty>(), System.Array.Empty<OpenDevelop.Extensibility.Settings.ArraySettingItem>()));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Settings.ArraySettingItemProperty.Enum("k", "K", new OpenDevelop.Extensibility.Settings.EnumSettingEntry[] { new("a", "A") }, "b"));
	}

	[Fact]
	public void SettingRules_EvaluateAgainstValuesAndTheEnvironment_AndSurviveJson()
	{
		var mode = OpenDevelop.Extensibility.Settings.Setting.Enum("sample.mode", "Mode", "simple", new("simple", "Simple"), new("advanced", "Advanced"));
		var level = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.level", "Level", 1);
		var values = new Dictionary<string, string?> { ["sample.mode"] = "advanced", ["sample.level"] = "03", ["sample.on"] = "true", ["sample.name"] = "abc-1" };
		var env = new Dictionary<string, string?> { ["OD_RULE"] = "yes" };
		bool Holds(OpenDevelop.Extensibility.Settings.SettingRule rule)
		{
			var copy = OpenDevelop.Extensibility.Settings.SettingRule.FromJson(rule.ToJson());
			bool direct = rule.Evaluate(id => values.GetValueOrDefault(id), n => env.GetValueOrDefault(n));
			Assert.Equal(direct, copy.Evaluate(id => values.GetValueOrDefault(id), n => env.GetValueOrDefault(n)));
			return direct;
		}

		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Equal(mode, "advanced")));
		Assert.False(Holds(OpenDevelop.Extensibility.Settings.SettingRule.NotEqual(mode, "advanced")));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Equal(level, 3)));        // numbers compare as numbers
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Equal("sample.on", true))); // booleans ignore case
		Assert.False(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Equal("sample.missing", "x")));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Matches("sample.name", "^abc-[0-9]$")));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.EnvironmentVariableEqual("OD_RULE", "yes")));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.EnvironmentVariableNotEqual("OD_NONE", "x")));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.EnvironmentVariableMatches("OD_RULE", "^y")));
		// A flag nobody declares and UI contexts are off; a flag is stored as a setting of its name.
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.FeatureFlag("sample.on", true)));
		Assert.False(Holds(OpenDevelop.Extensibility.Settings.SettingRule.FeatureFlag("Flag", true)));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.UIContext(Guid.NewGuid(), false)));
		var both = OpenDevelop.Extensibility.Settings.SettingRule.Equal(mode, "advanced") & OpenDevelop.Extensibility.Settings.SettingRule.Equal(level, 2);
		var either = OpenDevelop.Extensibility.Settings.SettingRule.Equal(mode, "advanced") | OpenDevelop.Extensibility.Settings.SettingRule.Equal(level, 2);
		Assert.False(Holds(both));
		Assert.True(Holds(either));
		Assert.True(Holds(OpenDevelop.Extensibility.Settings.SettingRule.Or(both, OpenDevelop.Extensibility.Settings.SettingRule.And(either))));

		Assert.Throws<ArgumentException>(() => OpenDevelop.Extensibility.Settings.SettingRule.And());
		Assert.Throws<RegexParseException>(() => OpenDevelop.Extensibility.Settings.SettingRule.Matches("sample.name", "("));
		Assert.Throws<FormatException>(() => OpenDevelop.Extensibility.Settings.SettingRule.FromJson("[]"));
	}

	[Fact]
	public async Task SettingCategories_NestByFullId_AndDoNotMoveWhereAValueIsStored()
	{
		var outer = new OpenDevelop.Extensibility.Settings.SettingCategory("sample", "Sample");
		var inner = new OpenDevelop.Extensibility.Settings.SettingCategory("formatting", "Formatting", outer) { Order = 2 };
		Assert.Equal(("sample.formatting", 2), (inner.FullId, inner.Order));
		Assert.Throws<ArgumentException>(() => new OpenDevelop.Extensibility.Settings.SettingCategory("a.b", "Dotted"));

		var width = OpenDevelop.Extensibility.Settings.Setting.Integer("sample.width", "Width", 80);
		width.ParentCategory = inner;
		width.Description = "Wrap column";
		Assert.Equal(("sample.width", "Wrap column", "sample.formatting"), (width.FullId, width.Description, width.ParentCategory.FullId));

		var host = new Host();
		var settings = ExtensibilityHosting.CreateExtensibility(host).Settings();
		await settings.WriteValueAsync(width, 100, CancellationToken.None);
		Assert.Equal(100, await settings.ReadEffectiveValueAsync(width, CancellationToken.None));
	}

	[Fact]
	public async Task Workspaces_ReturnsTheHostsSnapshot_OrNullWithoutASolution()
	{
		var host = new Host();
		var workspaces = ExtensibilityHosting.CreateExtensibility(host).Workspaces();
		Assert.Null(await workspaces.GetSolutionAsync(CancellationToken.None));

		var file = new OpenDevelop.Extensibility.Workspaces.ProjectFileSnapshot(Full("a.cs"), "Compile");
		host.Solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(Full("s.sln"), new[] {
			new OpenDevelop.Extensibility.Workspaces.ProjectSnapshot("P", Full("p.csproj"), null!, null!, new[] { file }),
		});
		var solution = await workspaces.GetSolutionAsync(CancellationToken.None);
		var project = Assert.Single(solution!.Projects);
		Assert.Equal("", project.Language); // null normalized
		Assert.Equal(file, Assert.Single(project.Files));
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspaces.GetSolutionAsync(new CancellationToken(true)));
	}

	sealed class RecordingListener : OpenDevelop.Extensibility.Documents.IDocumentEventsListener
	{
		public readonly List<string> Seen = new();
		public readonly SemaphoreSlim Arrived = new(0);
		public bool ThrowOnSave;

		Task Record(OpenDevelop.Extensibility.Documents.DocumentEventArgs e)
		{
			lock (Seen) Seen.Add(e.Kind + ":" + Path.GetFileName(e.FilePath));
			Arrived.Release();
			return Task.CompletedTask;
		}

		public async Task OpenedAsync(OpenDevelop.Extensibility.Documents.DocumentEventArgs e, CancellationToken cancellationToken)
		{
			await Task.Delay(e.FilePath.EndsWith("slow.cs") ? 50 : 0, cancellationToken); // a slow handler must not be overtaken
			await Record(e);
		}

		public Task SavedAsync(OpenDevelop.Extensibility.Documents.DocumentEventArgs e, CancellationToken cancellationToken)
		{
			Record(e);
			if (ThrowOnSave)
				throw new InvalidOperationException("listener failed");
			return Task.CompletedTask;
		}
		public Task RenamedAsync(OpenDevelop.Extensibility.Documents.RenamedDocumentEventArgs e, CancellationToken cancellationToken)
			=> Record(new OpenDevelop.Extensibility.Documents.DocumentEventArgs(e.Kind, Path.GetFileName(e.OldFilePath) + ">" + Path.GetFileName(e.FilePath)));
		// ClosedAsync and the rest keep the interface's default (do nothing).
	}

	static async Task WaitForAsync(SemaphoreSlim arrived, int count)
	{
		for (int i = 0; i < count; i++)
			Assert.True(await arrived.WaitAsync(TimeSpan.FromSeconds(10)), "event " + (i + 1) + " of " + count + " did not arrive");
	}

	[Fact]
	public async Task DocumentEvents_ArriveInOrder_Filtered_SurviveListenerErrors_AndStopOnDispose()
	{
		var host = new Host();
		var listener = new RecordingListener { ThrowOnSave = true };
		IDisposable subscription = await ExtensibilityHosting.CreateExtensibility(host).Documents().SubscribeAsync(listener, @"\.cs$", CancellationToken.None);
		var post = host.Sink!;

		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("slow.cs"));
		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("b.txt")); // filtered out
		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Saved, Full("c.CS"));  // filter is case-insensitive; throws
		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Closed, Full("d.cs")); // default member: nothing
		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("e.cs"));
		// A rename passes the filter when either name matches; Shown has the default member: nothing.
		host.RenameSink!(OpenDevelop.Extensibility.Documents.DocumentEventKind.Renamed, Full("f.txt"), Full("f.cs"));
		host.RenameSink!(OpenDevelop.Extensibility.Documents.DocumentEventKind.Renamed, Full("g.txt"), Full("g.md")); // neither
		host.RenameSink!(OpenDevelop.Extensibility.Documents.DocumentEventKind.Shown, Full("e.cs"), null);
		await WaitForAsync(listener.Arrived, 4);

		Assert.Equal(new[] { "Opened:slow.cs", "Saved:c.CS", "Opened:e.cs", "Renamed:f.cs>f.txt" }, listener.Seen);
		Assert.Equal("listener failed", Assert.Single(host.Errors).Message);

		subscription.Dispose();
		subscription.Dispose();
		Assert.Equal(1, host.SinkDisposals);
		post(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("late.cs"));
		Assert.False(await listener.Arrived.WaitAsync(TimeSpan.FromMilliseconds(200)));
		Assert.Equal(4, listener.Seen.Count);
	}

	// A contributed listener as in VS: an ExtensionPart with both listener interfaces and an AppliesTo glob.
	[Contribution]
	internal sealed class TextViewListener : ExtensionPart, ITextViewOpenClosedListener, ITextViewChangedListener, ITextViewExtensionConfigurationProvider
	{
		public readonly List<string> Seen = new();
		public readonly SemaphoreSlim Arrived = new(0);

		public TextViewExtensionConfiguration TextViewExtensionConfiguration => new() { AppliesTo = [DocumentFilter.FromGlobPattern("**/*.cs")] };

		Task Record(string what)
		{
			lock (Seen) Seen.Add(what);
			Arrived.Release();
			return Task.CompletedTask;
		}

		public Task TextViewOpenedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
			=> Record("open:" + Path.GetFileName(textView.Document.FilePath) + "=" + textView.Document.Text);

		public Task TextViewClosedAsync(TextViewSnapshot textView, CancellationToken cancellationToken)
			=> Record("close:" + Path.GetFileName(textView.Document.FilePath) + "=" + textView.Document.Text);

		public Task TextViewChangedAsync(TextViewChangedArgs e, CancellationToken cancellationToken)
		{
			if (e.After!.Document.Text == "throw")
				throw new InvalidOperationException("listener failed");
			return Record("change:" + Path.GetFileName(e.FilePath) + "=" + e.After.Document.Text
				+ " from " + (e.Before?.Document.Text ?? "?") + " " + string.Join(",", e.Edits.Select(x => x.Range.Start + "+" + x.Range.Length + ">" + x.Text)));
		}
	}

	sealed class EchoLanguageServer : OpenDevelop.Extensibility.Languages.LanguageServerProvider
	{
		public readonly List<string> Results = new();
		public bool Refuse;
		public override OpenDevelop.Extensibility.Languages.LanguageServerProviderConfiguration LanguageServerProviderConfiguration
			=> new("Echo", new[] { DocumentFilter.FromGlobPattern("**/*.echo"), DocumentFilter.FromGlobPattern("*.ech"), DocumentFilter.FromGlobPattern("docs/*.md") });

		public override Task<System.IO.Pipelines.IDuplexPipe?> CreateServerConnectionAsync(CancellationToken cancellationToken)
		{
			if (Refuse)
				return Task.FromResult<System.IO.Pipelines.IDuplexPipe?>(null);
			// The server's end echoes what the client sends.
			var toServer = new System.IO.Pipelines.Pipe();
			var toClient = new System.IO.Pipelines.Pipe();
			_ = Task.Run(async () => {
				await toServer.Reader.CopyToAsync(toClient.Writer.AsStream());
				await toClient.Writer.CompleteAsync();
			});
			return Task.FromResult<System.IO.Pipelines.IDuplexPipe?>(new DuplexPipe(toClient.Reader, toServer.Writer));
		}

		public override Task OnServerInitializationResultAsync(OpenDevelop.Extensibility.Languages.ServerInitializationResult serverInitializationResult,
			OpenDevelop.Extensibility.Languages.LanguageServerInitializationFailureInfo? initializationFailureInfo, CancellationToken cancellationToken)
		{
			lock (Results) Results.Add(serverInitializationResult + (initializationFailureInfo?.StatusMessage is { } m ? ":" + m : ""));
			return Task.CompletedTask;
		}

		sealed record DuplexPipe(System.IO.Pipelines.PipeReader Input, System.IO.Pipelines.PipeWriter Output) : System.IO.Pipelines.IDuplexPipe;
	}

	[Fact]
	public async Task LanguageServerProvider_RegistersItsExtensions_AndRelaysEachSessionThroughAPipe()
	{
		var ct = TestContext.Current.CancellationToken;
		Assert.True(ExtensibilityHosting.IsActivatedAtStartup(typeof(EchoLanguageServer)));
		Assert.True(ExtensibilityHosting.IsLanguageServerProvider(typeof(EchoLanguageServer)));
		Assert.False(ExtensibilityHosting.IsTextViewListener(typeof(EchoLanguageServer)));
		var host = new Host();
		var provider = new EchoLanguageServer();
		ExtensibilityHosting.AttachPart(provider, ExtensibilityHosting.CreateExtensibility(host));
		using (await ExtensibilityHosting.ActivateTextViewListenerAsync(provider, ct)) {
			var registration = Assert.Single(host.LanguageServers);
			Assert.Equal(("echo", ""), (registration.LanguageId, registration.Executable));
			Assert.Equal(new[] { ".echo", ".ech" }, registration.Extensions);
			Assert.False(string.IsNullOrEmpty(registration.PipeName));

			// A session: bytes the IDE sends reach the server and its answer comes back. Two sessions may overlap.
			for (int session = 0; session < 2; session++) {
				using var client = new System.IO.Pipes.NamedPipeClientStream(".", registration.PipeName!, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
				await client.ConnectAsync(10000, ct);
				byte[] sent = System.Text.Encoding.ASCII.GetBytes("Content-Length: 2\r\n\r\n{}" + session);
				await client.WriteAsync(sent, ct);
				await client.FlushAsync(ct);
				byte[] received = new byte[sent.Length];
				int read = 0;
				while (read < received.Length)
					read += await client.ReadAsync(received.AsMemory(read), ct);
				Assert.Equal(sent, received);
			}
			lock (provider.Results) Assert.Equal(new[] { "Succeeded", "Succeeded" }, provider.Results);

			// No connection: the provider hears it failed, and the IDE's connection is closed.
			provider.Refuse = true;
			using (var refused = new System.IO.Pipes.NamedPipeClientStream(".", registration.PipeName!, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous)) {
				await refused.ConnectAsync(10000, ct);
				Assert.Equal(0, await refused.ReadAsync(new byte[1], ct));
			}
			lock (provider.Results) Assert.Equal("Failed:The provider returned no connection.", provider.Results[^1]);
		}

		// A disabled provider registers nothing.
		var disabled = new EchoLanguageServer { Enabled = OpenDevelop.Extensibility.Languages.LanguageServerEnablementState.Disabled };
		var quiet = new Host();
		ExtensibilityHosting.AttachPart(disabled, ExtensibilityHosting.CreateExtensibility(quiet));
		(await ExtensibilityHosting.ActivateTextViewListenerAsync(disabled, ct)).Dispose();
		Assert.Empty(quiet.LanguageServers);
	}

	[Fact]
	public async Task LanguageServerProvider_IsReachedInMemory_WhereThereAreNoPipes()
	{
		var ct = TestContext.Current.CancellationToken;
		var host = new Host();
		var provider = new EchoLanguageServer();
		string pipeName;
		using (await InMemoryLanguageServers.StartAsync(provider, host, ct)) {
			var registration = Assert.Single(host.LanguageServers);
			Assert.Equal(("echo", ""), (registration.LanguageId, registration.Executable));
			Assert.Equal(new[] { ".echo", ".ech" }, registration.Extensions);
			pipeName = registration.PipeName!;

			// Two sessions at the same time, each with its own server.
			using (Stream first = await InMemoryLanguageServers.ConnectAsync(pipeName, host, ct), second = await InMemoryLanguageServers.ConnectAsync(pipeName, host, ct))
				foreach (var (client, text) in new[] { (first, "one"), (second, "two") }) {
					await client.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text), ct);
					await client.FlushAsync(ct);
					byte[] received = new byte[3];
					await client.ReadExactlyAsync(received, ct);
					Assert.Equal(text, System.Text.Encoding.ASCII.GetString(received));
				}
			Assert.Equal(new[] { "Succeeded", "Succeeded" }, provider.Results);

			provider.Refuse = true;
			await Assert.ThrowsAsync<IOException>(() => InMemoryLanguageServers.ConnectAsync(pipeName, host, ct));
			Assert.Equal("Failed:The provider returned no connection.", provider.Results[^1]);
		}
		await Assert.ThrowsAsync<IOException>(() => InMemoryLanguageServers.ConnectAsync(pipeName, host, ct));

		// A disabled provider registers nothing.
		var quiet = new Host();
		(await InMemoryLanguageServers.StartAsync(new EchoLanguageServer { Enabled = OpenDevelop.Extensibility.Languages.LanguageServerEnablementState.Disabled }, quiet, ct)).Dispose();
		Assert.Empty(quiet.LanguageServers);
	}

	[Fact]
	public async Task TextViewListener_IsToldOfOpenChangedAndClosedViews_ItAppliesTo_InOrder()
	{
		var host = new Host();
		host.TextViews[Full("b.cs")] = "b1";
		host.TextViews[Full("c.txt")] = "c1";
		Assert.True(ExtensibilityHosting.IsTextViewListener(typeof(TextViewListener)));
		Assert.False(ExtensibilityHosting.IsTextViewListener(typeof(ExtensionCommandFactoryTests.RecordingCommand)));
		var listener = new TextViewListener();
		ExtensibilityHosting.AttachPart(listener, ExtensibilityHosting.CreateExtensibility(host));
		IDisposable activation = await ExtensibilityHosting.ActivateTextViewListenerAsync(listener, CancellationToken.None);
		var document = host.Sink!;
		var text = host.TextSink!;

		await WaitForAsync(listener.Arrived, 1); // a.cs was already open
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("b.cs"));
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("c.txt")); // not *.cs
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("d.cs")); // not a text view
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Opened, Full("b.cs")); // told once
		await WaitForAsync(listener.Arrived, 1);
		// The snapshot is taken when the change is delivered: change the text only after the previous one arrived.
		host.TextViews[Full("b.cs")] = "b2";
		text(Full("b.cs"));
		await WaitForAsync(listener.Arrived, 1);
		host.TextViews[Full("b.cs")] = "throw";
		text(Full("b.cs")); // reported; later events still arrive
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Saved, Full("b.cs")); // not a view event
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Closed, Full("b.cs"));
		document(OpenDevelop.Extensibility.Documents.DocumentEventKind.Closed, Full("b.cs")); // already closed
		await WaitForAsync(listener.Arrived, 1);

		// The close carries the last snapshot the listener was given.
		Assert.Equal(new[] { "open:a.cs=0123456789", "open:b.cs=b1", "change:b.cs=b2 from b1 1+1>2", "close:b.cs=throw" }, listener.Seen);
		Assert.Equal("listener failed", Assert.Single(host.Errors).Message);

		// A renamed view: the old name's view closes and the new name's opens.
		host.TextViews[Full("a2.cs")] = "moved";
		host.RenameSink!(OpenDevelop.Extensibility.Documents.DocumentEventKind.Renamed, Full("a2.cs"), Full("a.cs"));
		await WaitForAsync(listener.Arrived, 2);
		Assert.Equal(new[] { "close:a.cs=0123456789", "open:a2.cs=moved" }, listener.Seen.Skip(4).ToArray());

		activation.Dispose();
		Assert.Equal((1, 1), (host.SinkDisposals, host.TextSinkDisposals));
		text(Full("a.cs"));
		Assert.False(await listener.Arrived.WaitAsync(TimeSpan.FromMilliseconds(200)));
	}

	[Fact]
	public void TextEdit_Difference_KeepsTheCommonStartAndEnd()
	{
		Assert.Empty(TextEdit.Difference("abc", "abc"));
		var insert = Assert.Single(TextEdit.Difference("abc", "abXc"));
		Assert.Equal((new TextRange(2, 0), "X"), (insert.Range, insert.Text));
		Assert.Equal(new TextRange(2, 1), insert.RangeAfterEdit);
		var delete = Assert.Single(TextEdit.Difference("abXc", "abc"));
		Assert.Equal((new TextRange(2, 1), ""), (delete.Range, delete.Text));
		var replace = Assert.Single(TextEdit.Difference("hello world", "hello there"));
		Assert.Equal((new TextRange(6, 5), "there"), (replace.Range, replace.Text));
		var repeated = Assert.Single(TextEdit.Difference("aa", "aaa"));
		Assert.Equal((new TextRange(2, 0), "a"), (repeated.Range, repeated.Text));
	}

	[Fact]
	public void WorkspaceSnapshots_ImplementTheVSQueryInterfaces()
	{
		var guid = Guid.NewGuid();
		var project = new OpenDevelop.Extensibility.Workspaces.ProjectSnapshot("P", Full("p.csproj"), "C#", "P", Array.Empty<OpenDevelop.Extensibility.Workspaces.ProjectFileSnapshot>()) {
			Guid = guid, Capabilities = new[] { "CSharp" },
		};
		OpenDevelop.Extensibility.Workspaces.ISolutionSnapshot solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(Full("s.sln"), new[] { project });
		Assert.Equal(Full("s.sln"), solution.Path);
		var queried = Assert.Single(solution.Projects);
		Assert.Equal((Full("p.csproj"), guid, "CSharp"), (queried.Path, queried.Guid, Assert.Single(queried.Capabilities)));

		// VS-shaped operators: With asks for a property, Get moves to child items.
		var file = new OpenDevelop.Extensibility.Workspaces.ProjectFileSnapshot(Full("a.cs"), "Compile");
		var withFile = new OpenDevelop.Extensibility.Workspaces.ProjectSnapshot("Q", Full("q.csproj"), "C#", "Q", new[] { file });
		IEnumerable<OpenDevelop.Extensibility.Workspaces.IProjectSnapshot> all = new OpenDevelop.Extensibility.Workspaces.IProjectSnapshot[] { project, withFile };
		Assert.Equal(new[] { "Q" }, OpenDevelop.Extensibility.Workspaces.ProjectQueryExtensions.With(all, p => p.Name).Where(p => p.Files.Count > 0).Select(p => p.Name));
		Assert.Equal(new[] { file }, OpenDevelop.Extensibility.Workspaces.ProjectQueryExtensions.Get(all, p => p.Files));
	}

	[Fact]
	public async Task Workspaces_TrackProjectsAsync_ReportsTheResultsWhenTheyChange()
	{
		var host = new Host();
		var workspaces = ExtensibilityHosting.CreateExtensibility(host).Workspaces();
		var seen = new List<string>();
		var changed = new SemaphoreSlim(0);
		OpenDevelop.Extensibility.Workspaces.ProjectSnapshot Project(string name) => new(name, Full(name + ".csproj"), "C#", name, Array.Empty<OpenDevelop.Extensibility.Workspaces.ProjectFileSnapshot>());
		using var tracking = await workspaces.TrackProjectsAsync(ps => ps.Select(p => p.Name), names => { seen.Add(string.Join(",", names)); changed.Release(); return Task.CompletedTask; }, CancellationToken.None);
		Assert.Equal(new[] { "" }, seen); // no solution: empty results at once
		Assert.True(changed.Wait(0));

		host.Solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(Full("s.sln"), new[] { Project("A") });
		host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.Opened, Full("s.sln"), null);
		Assert.True(await changed.WaitAsync(5000));
		host.Solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(Full("s.sln"), new[] { Project("A"), Project("B") });
		host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.ProjectAdded, Full("s.sln"), Full("B.csproj"));
		Assert.True(await changed.WaitAsync(5000));
		// Two events, one change: whichever event sees it reports it, the other (same results) reports nothing.
		host.Solution = new OpenDevelop.Extensibility.Workspaces.SolutionSnapshot(Full("s.sln"), new[] { Project("A") });
		host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.ProjectRemoved, Full("s.sln"), Full("B.csproj"));
		host.SolutionSink!(OpenDevelop.Extensibility.Workspaces.SolutionEventKind.ProjectRemoved, Full("s.sln"), Full("C.csproj"));
		Assert.True(await changed.WaitAsync(5000));
		Assert.False(await changed.WaitAsync(200));
		Assert.Equal(new[] { "", "A", "A,B", "A" }, seen);

		tracking.Dispose();
		Assert.Equal(1, host.SolutionSinkDisposals);
	}

	[Fact]
	public async Task Workspaces_UpdateAsync_ValidatesPathsAndSendsTheBatch()
	{
		var host = new Host();
		var workspaces = ExtensibilityHosting.CreateExtensibility(host).Workspaces();
		await workspaces.UpdateAsync(b => b.AddFile(Full("p.csproj"), Full("a.cs")).RemoveFile(Full("p.csproj"), Full("b.cs")), CancellationToken.None);
		Assert.Equal(new[] {
			new OpenDevelop.Extensibility.Workspaces.ProjectChange(OpenDevelop.Extensibility.Workspaces.ProjectChangeKind.AddFile, Full("p.csproj"), Full("a.cs"), null),
			new OpenDevelop.Extensibility.Workspaces.ProjectChange(OpenDevelop.Extensibility.Workspaces.ProjectChangeKind.RemoveFile, Full("p.csproj"), Full("b.cs"), null),
		}, host.WorkspaceChanges);

		await Assert.ThrowsAsync<ArgumentException>(() => workspaces.UpdateAsync(b => b.AddFile("p.csproj", Full("a.cs")), CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(() => workspaces.UpdateAsync(b => b.AddFile(Full("p.csproj"), Full("a.cs"), ""), CancellationToken.None));
		Assert.Equal(2, host.WorkspaceChanges.Count);
	}

	// Globbed: the files the project's implicit globs include.
	sealed record FakeProject(string Path, HashSet<string> Globbed, HashSet<string> Files);

	static List<(FakeProject Project, OpenDevelop.Extensibility.Workspaces.ProjectChange Change)> Plan(FakeProject[] projects, HashSet<string> onDisk, params OpenDevelop.Extensibility.Workspaces.ProjectChange[] changes) =>
		ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.PlanWorkspaceChanges(changes,
			path => projects.FirstOrDefault(p => p.Path == path)!, (p, f) => p.Files.Contains(f) || p.Globbed.Contains(f), onDisk.Contains);

	static OpenDevelop.Extensibility.Workspaces.ProjectChange AddChange(string project, string file) => new(OpenDevelop.Extensibility.Workspaces.ProjectChangeKind.AddFile, Full(project), Full(file), null);
	static OpenDevelop.Extensibility.Workspaces.ProjectChange RemoveChange(string project, string file) => new(OpenDevelop.Extensibility.Workspaces.ProjectChangeKind.RemoveFile, Full(project), Full(file), null);

	[Fact]
	public void Host_PlanWorkspaceChanges_DropsNoOps_AndRejectsBeforeAnyChange()
	{
		var legacy = new FakeProject(Full("legacy.csproj"), new HashSet<string>(), new HashSet<string> { Full("in.cs") });
		var sdk = new FakeProject(Full("sdk.csproj"), new HashSet<string> { Full("globbed.cs") }, new HashSet<string> { Full("linked.cs") });
		var projects = new[] { legacy, sdk };
		var disk = new HashSet<string> { Full("in.cs"), Full("new.cs"), Full("globbed.cs"), Full("linked.cs") };

		// Adding what the project has (explicitly or by glob) and removing what it lacks do nothing.
		var plan = Plan(projects, disk, AddChange("legacy.csproj", "in.cs"), AddChange("sdk.csproj", "globbed.cs"), RemoveChange("legacy.csproj", "absent.cs"),
			AddChange("legacy.csproj", "new.cs"), RemoveChange("legacy.csproj", "in.cs"));
		Assert.Equal(new[] { "AddFile new.cs", "RemoveFile in.cs" }, plan.Select(p => p.Change.Kind + " " + Path.GetFileName(p.Change.FilePath)));
		Assert.All(plan, p => Assert.Same(legacy, p.Project));

		// A later change sees the earlier ones: add then remove is two changes; adding twice is one.
		Assert.Equal(2, Plan(projects, disk, AddChange("legacy.csproj", "new.cs"), RemoveChange("legacy.csproj", "new.cs")).Count);
		Assert.Single(Plan(projects, disk, AddChange("legacy.csproj", "new.cs"), AddChange("legacy.csproj", "new.cs")));

		Assert.Throws<ArgumentException>(() => Plan(projects, disk, AddChange("other.csproj", "new.cs")));
		Assert.Throws<FileNotFoundException>(() => Plan(projects, disk, AddChange("legacy.csproj", "missing.cs")));
		// An SDK-style project's files can be removed, explicit ones and those its globs include (with a Remove item).
		Assert.Single(Plan(projects, disk, RemoveChange("sdk.csproj", "linked.cs")));
		Assert.Single(Plan(projects, disk, RemoveChange("sdk.csproj", "globbed.cs")));

		// A custom tool runs for a file the project has (also one added earlier in the batch); otherwise it is dropped.
		static OpenDevelop.Extensibility.Workspaces.ProjectChange RunChange(string project, string file) => new(OpenDevelop.Extensibility.Workspaces.ProjectChangeKind.RunCustomTool, Full(project), Full(file), null);
		Assert.Equal(new[] { "RunCustomTool in.cs", "AddFile new.cs", "RunCustomTool new.cs", "RunCustomTool globbed.cs" },
			Plan(projects, disk, RunChange("legacy.csproj", "in.cs"), RunChange("legacy.csproj", "absent.cs"), AddChange("legacy.csproj", "new.cs"),
				RunChange("legacy.csproj", "new.cs"), RunChange("sdk.csproj", "globbed.cs")).Select(p => p.Change.Kind + " " + Path.GetFileName(p.Change.FilePath)));
	}
}
