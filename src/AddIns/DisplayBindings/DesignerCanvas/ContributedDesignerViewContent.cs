// The design tab of a designer an extension declared (OpenDevelop.Extensibility.Designers.Designer). It is the one
// IDE-side view every such designer shares: it leases the declared host, draws the host's frames on the shared
// canvas, and drives the Outline, Properties and Toolbox pads from the host's tree, property descriptors and
// handshake catalogue. Everything framework-specific comes from the host; nothing here names a UI framework.
// Derived from the MewUI designer's view, the smallest source-model designer. See
// doc/technotes/designer-extensibility.md.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.SharpDevelop.WinForms;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

public sealed class ContributedDesignerViewContent : AbstractViewContentHandlingLoadErrors, IOutlineContentHost, IToolsHost, IHasPropertyContainer, IUndoHandler, IFilterableToolbox, IToolboxSourceDropHandler, IPendingEdits
{
	readonly ContributedDesignerDescriptor descriptor;
	readonly OpenedFile designedFile;
	readonly DocumentOutlineControl outline = new();
	readonly HostControlMapper mapper;
	readonly PropertyContainer properties = new();
	readonly TextBlock diagnostic = new() { Foreground = Brushes.OrangeRed, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
	readonly DesignSurface canvas = new();
	readonly DesignSurfaceController canvasController;
	readonly DesignerToolboxScope tools;
	readonly DesignerSelectionController selection;
	readonly DesignerPadController pads;
	readonly DesignerCommandController commands = new();
	ContributedDesignerHostClient? host;
	DesignerSessionState state = new();
	DesignerElementNode? selected;
	// What the source view handed over or a save wrote last.
	string? loadedText = "";
	// The document as the last edit left it, or why its text is missing.
	string documentText = "";
	string? missingTextError;
	// The host orders nothing itself, and an edit is made against the version the one before it led to. So everything runs one
	// after another in this queue, on the dispatcher, which stays free meanwhile.
	readonly DesignerOperationQueue operations = new();
	readonly DesignerElementTracker elements = new();
	string? failedEdit;
	// Raised by every new source text; answers for the older one are dropped.
	int loadGeneration;
	bool loading;
	// Counts what the user chose, not what an edit selects.
	int selectionRevision;
	DesignerElementReference[] chosenSelection = Array.Empty<DesignerElementReference>();
	// Copies whose snippets are not on the clipboard yet: a paste asked for now runs after them.
	int copying;
	TextBox? typingIn;
	// The host's verbs for the single selected element, refreshed after every selection or document change.
	DesignerVerbInfo[] verbs = Array.Empty<DesignerVerbInfo>();
	string[] verbsElementIds = Array.Empty<string>();
	// The frame a state with RenderPending still needs; only the newest request applies.
	CancellationTokenSource? renderCancellation;
	bool renderUnsupported;
	// The toolbox scope of the catalogue now shown (a per-document catalogue gets its own scope).
	string toolboxScope = "";
	// The host's drop plan for the toolbox item being dragged, and the indicator drawn from it.
	DesignerDropTarget? dropPlan;
	long dropPlanVersion;
	(string Type, double X, double Y)? dropPlanKey;
	long dropPlanRequest;
	// The element being dragged among siblings its container orders, the pointer, and where it lands: what the indicator shows.
	(DesignerElementReference Element, Vector2 Pointer)? reordering;
	(DesignerStandardCommands.ReorderPlan Plan, long Version)? landing;
	readonly Border dropIndicator = new() {
		IsHitTestVisible = false, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(2),
		BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)), Background = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD4)),
	};
	// Files the preview reads besides the document (DesignerSessionState.PreviewInputs).
	readonly List<IFileWatcher> previewWatchers = new();
	string previewInputsKey = "";
	DispatcherTimer? previewTimer;
	bool previewRestartPending;
	bool disposed;
	// The extension's code-behind provider (Designer.CodeBehind), its last message, and the handlers it added to the
	// tree on the last rebuild (cleared before the next merge, so an unbound handler disappears).
	readonly DesignerCodeBehindProvider? codeBehind;
	readonly CodeBehindNotice codeBehindNotice = new();
	readonly List<DesignerEventInfo> mergedEvents = new();
	// The renames that also changed the code. The host has the history, so the texts tell which step takes one back.
	readonly List<CodeRename> codeRenames = new();
	// The selection of each text, for the same reason.
	readonly DesignerSelectionSteps selectionSteps = new();
	long verbsRequest;
	Task verbsRefresh = Task.CompletedTask;
	long verbsVersion;
	bool verbsUnsupported;
	// A late frame is of the version the Properties pad already shows. Binding the pad again would replace the row the
	// user has started to type in.
	bool applyingFrame;

	const DesignerCanvasCapabilities BaseCapabilities = DesignerCanvasCapabilities.Zoom | DesignerCanvasCapabilities.Fit
		| DesignerCanvasCapabilities.Gridlines | DesignerCanvasCapabilities.ShowNames;
	const string VerbCommandPrefix = "verb:";

	public ContributedDesignerViewContent(OpenedFile file, ContributedDesignerDescriptor descriptor) : base(file)
	{
		this.descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
		designedFile = file;
		// "Design" is what a designer is called that has no name of its own
		TabPageText = descriptor.Title == "Design" ? "${res:Designer.Tab.Design}" : descriptor.Title;
		try { codeBehind = descriptor.CreateCodeBehind(); }
		catch (Exception exception) { AddInLog.Log.Warn($"Designer {descriptor.Id}: no code-behind provider: {exception.Message}"); }
		mapper = new HostControlMapper(descriptor.Title);
		outline.IconMapper = mapper;
		outline.NameSelector = ContributedDesignerPropertyAdapter.NameOf;
		tools = new DesignerToolboxScope(this, mapper);
		tools.ItemInvoked += (_, item) => _ = AddAsync(item);
		selection = new DesignerSelectionController(node => Adapter(node),
			nodes => new DesignerMultiPropertyAdapter(nodes.Select(node => (object)Adapter(node))));
		selection.SelectionChanged += (_, _) => { UpdateResizeHandles(); _ = RefreshVerbsAsync(); };
		// Undo and Redo also while an edit is under way: the step waits for it, and then there is something to undo.
		commands.RegisterStandard(() => host?.IsAlive == true && (state.CanUndo || operations.PendingEdits > 0), () => Start(StepAsync(undo: true)),
			() => host?.IsAlive == true && (state.CanRedo || operations.PendingEdits > 0), () => Start(StepAsync(undo: false)),
			() => selection.SelectedIds.Count > 0 && host?.IsAlive == true, () => Start(DeleteElementsAsync()));
		pads = new DesignerPadController(selection, outline.SetRoots, value => { if (!applyingFrame) ShowProperties(value); }, outline.SelectNodeById,
			node => { selected = node; canvasController?.RestoreSelection(selection.SelectedIds); if (node == null) outline.ClearSelection(); });
		canvasController = new DesignSurfaceController(canvas, DesignSurfaceKeying.Id);
		ConfigureCanvas();
		var grid = new Grid();
		grid.RowDefinitions.Add(new RowDefinition());
		grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		grid.Children.Add(canvas);
		Grid.SetRow(diagnostic, 1);
		grid.Children.Add(diagnostic);
		UserContent = grid;
		outline.SelectionCommitted += (_, _) => { if (pads.CommitOutlineSelection(outline.SelectedNode?.Id)) MarkChosenSelection(); };
		outline.CommandTarget = () => canvas;
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (_, _) => Undo(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Undo)));
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, (_, _) => Redo(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Redo)));
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, (_, _) => DeleteSelected(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Delete)));
		// Edit > Cut/Copy/Paste and their keys go by the focus: on the canvas they leave the clipboard of the source editor alone.
		foreach (var (command, name) in new[] { (ApplicationCommands.Cut, "cut"), (ApplicationCommands.Copy, "copy"), (ApplicationCommands.Paste, "paste") })
			canvas.CommandBindings.Add(new CommandBinding(command, (_, _) => Start(RunEditCommandAsync(name)),
				(_, e) => e.CanExecute = canvas.ContextCommandCanExecute?.Invoke(name) == true));
	}

	public ContributedDesignerDescriptor Descriptor => descriptor;
	public object OutlineContent => outline;
	public object ToolsContent => tools.Activate();
	public PropertyContainer PropertyContainer => properties;
	public bool EnableUndo => commands.CanExecute(DesignerCommandNames.Undo);
	public bool EnableRedo => commands.CanExecute(DesignerCommandNames.Redo);
	public int HostProcessId => host?.ProcessId ?? 0;
	public int HostRecoveryCount => host?.RecoveryCount ?? 0;
	public string Status => state.Accepted ? $"Ready: {ElementCount} elements (host {host?.ProcessId})" : state.Error;
	public int ElementCount => state.Tree == null ? 0 : Flatten(state.Tree).Count(n => n.IsDesignable);
	public string DiagnosticText => diagnostic.Text;
	public bool HasFrame => state.Render is { Width: > 0, Height: > 0 } r && (!string.IsNullOrEmpty(r.Data) || !string.IsNullOrEmpty(r.PngBase64));

	// Inspection and driving surface for the od.designer.* DevFlow actions (ContributedDesignerDevFlowActions).
	public DesignerElementNode? Tree => state.Tree;
	/// <summary>The keyboard commands, such as Delete, go to the design without a click on it. A box in it that already has the
	/// keyboard keeps it.</summary>
	public override object? InitiallyFocusedControl => canvas is { IsVisible: true, IsKeyboardFocusWithin: false } ? canvas : null;

	public IReadOnlyList<string> SelectedIds => selection.SelectedIds;
	/// <summary>The row the Document Outline shows selected, or null.</summary>
	public string? OutlineSelectedId => outline.Snapshot().SelectedId;
	public IReadOnlyList<DesignerVerbInfo> Verbs => verbs;
	public IReadOnlyList<string> DesignThemes => state.SupportsThemeSwitch ? state.DesignThemes ?? Array.Empty<string>() : Array.Empty<string>();
	public long Version => state.Version;
	public string HostRuntime => host?.Runtime ?? "";
	public IReadOnlyList<DesignerToolboxItemInfo> ToolboxItems => (IReadOnlyList<DesignerToolboxItemInfo>?)state.Toolbox ?? host?.Toolbox ?? Array.Empty<DesignerToolboxItemInfo>();

	public bool SelectElement(string id) => Chosen(SelectById(id));
	public Task<bool> SetElementPropertyAsync(string id, string name, string value) => SetPropertyAsync(elements.Take(id), name, value);
	public Task<bool> ResetElementPropertyAsync(string id, string name) => ResetPropertyAsync(elements.Take(id), name);

	public async Task<bool> AddByTypeAsync(string typeName)
		=> ToolboxItems.FirstOrDefault(item => item.TypeName == typeName || item.Name == typeName) is { } item && await AddAsync(item);

	/// <summary>Lists the selected element's verbs afresh, then runs the one with this text.</summary>
	public async Task<bool> InvokeVerbByTextAsync(string text)
	{
		await RefreshVerbsAsync().ConfigureAwait(true);
		var verb = verbs.FirstOrDefault(v => string.Equals(v.Text.Replace("&", ""), text, StringComparison.OrdinalIgnoreCase));
		return verb != null && await InvokeVerbAsync(VerbCommandPrefix + verb.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	public Task<bool> RequestThemeAsync(string theme)
		=> EditAsync(async target => state.Accepted ? await target.SetThemeAsync(state.Version, theme) : null, edit: false);

	/// <summary>Replaces the host process of this designer's pool, as a crash would, and reopens its documents.</summary>
	public async Task<bool> RestartHostAsync()
	{
		// In its turn: an edit under way must not lose its host.
		var restarted = await operations.Run(async () => {
			if (host == null || disposed) return false;
			var recovered = await host.RestartPoolAsync();
			if (disposed) return false;
			state = recovered;
			Rebuild();
			return state.Accepted;
		});
		await RefreshVerbsAsync().ConfigureAwait(true);
		return restarted;
	}

	/// <summary>Kills the host process, as a crash would: the client recovers every document the host served on its own
	/// (a new process, each reopened from its last snapshot), and the view takes the recovered state.</summary>
	public void TerminateHost() => host?.TerminateHost();

	#region Automation

	// What DevFlow actions (the generic od.designer.* and an extension's own, e.g. od.gtk-designer.*) drive and read.
	// Each goes through the same path as the UI gesture it stands for.

	public string SelectedId => selected?.Id ?? "";
	public string RootId => DrawnRoot?.Id ?? "";
	public string[] ElementIds => state.Tree == null ? Array.Empty<string>() : Flatten(state.Tree).Where(n => n.IsDesignable).Select(n => n.Id).ToArray();
	public DesignerElementNode? FindById(string id) => selection.Find(id);
	public bool SelectElements(IEnumerable<string> ids) => Chosen(SelectByIds(ids));
	public string[] Diagnostics => state.Diagnostics.Select(d => d.Message).ToArray();
	public string LoadError => HasLoadError && Control is ContentPresenter { Content: TextBox error } ? error.Text : "";
	public string DesignTheme => state.DesignTheme ?? "";
	public string CanvasTheme => canvas.ThemeState;
	public bool IsHostAlive => host?.IsAlive == true;
	public bool DocumentCanUndo => state.CanUndo;
	public bool DocumentCanRedo => state.CanRedo;
	public bool CanvasHasKeyboardFocus => canvas.IsKeyboardFocusWithin;
	public bool CanvasFrameShown => canvas.FrameShown;
	public string CanvasDisplayDiagnostic => canvas.DisplayDiagnostic();
	/// <summary>The window frame drawn around the design; null without one.</summary>
	public DesignerDeviceChrome? WindowFrame => canvas.DeviceChrome;
	public int ZoomComboSelectedIndex => canvas.ZoomCombo.SelectedIndex;
	public bool IsOutlineHosted => ReferenceEquals((SD.Services.GetService(typeof(IOutlinePadHost)) as IOutlinePadHost)?.HostedContent, outline);
	public bool RenderPending => state.RenderPending;
	public int BoundsCount => state.Tree == null ? 0 : Flatten(state.Tree).Count(n => n.Width > 0 && n.Height > 0);
	public string FrameFingerprint => RenderFramePng() is { } png ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png)) : "";
	public string HostSessionId => host?.SessionId ?? "";
	public string HostDocumentId => host?.DocumentId ?? "";
	public string HostPoolKey => descriptor.PoolKey;
	public static int ActiveHostLeases => ContributedDesignerHostClient.ActiveLeaseCount;
	public IReadOnlyList<string> ToolbarItems => canvas.VisibleToolbarItems;
	public string ToolbarCapabilities => canvas.Capabilities.ToString();
	public double Zoom { get => canvas.ViewportScale; set => canvas.SetViewport(Math.Clamp(value, .25, 2), 0, 0); }
	public bool FitMeasured { get; private set; }
	public void FitDesign() { canvas.FitView(); FitMeasured = canvas.HasRender && canvas.IsFitMode; }
	public bool Gridlines => canvas.Gridlines;
	public void ShowGridlines(bool show) { canvas.IsGridEnabled = show; canvas.SetGridlines(show); }

	public int ToolboxItemCount => tools.VisibleItemCount;
	public bool IsToolboxHosted => tools.IsHosted;
	public string ToolboxFilterText => tools.FilterText;
	public string? SelectedToolboxType => tools.SelectedItem?.TypeName;
	public void FilterToolbox(string text) => tools.Filter(text);
	/// <summary>The toolbox row for <paramref name="type"/>, scrolled into view and settled, for driving a real drag.</summary>
	public FrameworkElement? ToolboxRow(string type, out string error) => tools.SettledRow(type, out error);
	public bool IsToolboxType(string? type) => type != null && ToolboxItems.Any(item => item.TypeName == type);

	/// <summary>Completes when the document has loaded, everything asked for so far has ended and the context menu shows the
	/// commands for the result. Never fails.</summary>
	public async Task WhenIdleAsync()
	{
		await operations.WhenIdle();
		// A newer request replaces the one that is waited for.
		while (!verbsRefresh.IsCompleted)
			await verbsRefresh;
	}

	public Task<bool> UndoAsync() => commands.CanExecute(DesignerCommandNames.Undo) ? StepAsync(undo: true) : Task.FromResult(false);
	public Task<bool> RedoAsync() => commands.CanExecute(DesignerCommandNames.Redo) ? StepAsync(undo: false) : Task.FromResult(false);
	public Task<bool> DeleteSelectedAsync() => commands.CanExecute(DesignerCommandNames.Delete) ? DeleteElementsAsync() : Task.FromResult(false);

	/// <summary>Runs a context-menu edit command on the selection: copy, cut, paste, paste-here, duplicate or a move.</summary>
	public Task<bool> RunEditCommandAsync(string command) => command switch {
		"copy" => CopySelectionAsync(),
		"cut" => CutSelectionAsync(),
		"paste" => PasteIntoSelectionAsync(),
		"paste-here" => canvas.ContextMenuDesignPoint is { } point ? PasteHereAtAsync(point.X, point.Y) : Task.FromResult(false),
		"duplicate" => DuplicateSelectionAsync(),
		_ when DesignerStandardCommands.IsMoveCommand(command) => ReorderSelectedAsync(id =>
			DesignerStandardCommands.SiblingPosition(state.Tree, new[] { id }) is { } position ? DesignerStandardCommands.MoveDelta(command, position.Index, position.Count) : 0),
		_ => Task.FromResult(false),
	};

	public Task<bool> ReorderSelectionAsync(int delta) => ReorderSelectedAsync(_ => delta);

	/// <summary>Moves an absolutely laid out element (a Canvas child, say) by design units, through the same bounds edit a
	/// committed pointer drag makes.</summary>
	public Task<bool> MoveElementAsync(string id, double dx, double dy) => MoveElementsAsync(new[] { id }, dx, dy);

	/// <summary>Moves absolutely laid out elements by the same distance, as one undo step. An element inside another one of
	/// the list moves with it. If a container decides the position of one of them, none moves.</summary>
	Task<bool> MoveElementsAsync(IReadOnlyList<string> ids, double dx, double dy)
	{
		var moved = ids.Select(elements.Take).ToArray();
		return EditAsync(target => MoveAsync(target, moved.Select(IdOf).ToArray(), dx, dy));
	}

	/// <summary>An arrow key moves the selected elements where their containers lay them out absolutely.</summary>
	Task<bool> NudgeSelectedAsync(double dx, double dy)
	{
		var chosen = TakeSelection();
		return EditAsync(target => MoveAsync(target, SelectionNow(chosen), dx, dy));
	}

	async Task<DesignerSessionState?> MoveAsync(ContributedDesignerHostClient target, IReadOnlyList<string> ids, double dx, double dy)
	{
		if (state.Tree == null || !double.IsFinite(dx) || !double.IsFinite(dy)) return null;
		var moves = new List<(DesignerElementNode Node, DesignerElementNode Parent)>();
		if (!Collect(state.Tree, null) || moves.Count == 0) return null;
		if (moves.Count == 1)
			return await target.SetBoundsAsync(state.Version, moves[0].Node.Id, moves[0].Node.X + dx - moves[0].Parent.X, moves[0].Node.Y + dy - moves[0].Parent.Y, -1, -1);
		return await target.SetBoundsBatchAsync(state.Version, moves.Select(move => new DesignerBoundsEdit {
			ElementId = move.Node.Id, X = move.Node.X + dx - move.Parent.X, Y = move.Node.Y + dy - move.Parent.Y, Width = -1, Height = -1,
		}).ToArray()) ?? throw new NotSupportedException("This designer cannot move several elements at once.");

		bool Collect(DesignerElementNode node, DesignerElementNode? parent)
		{
			if (!ids.Contains(node.Id)) return node.Children.All(child => Collect(child, node));
			if (parent == null || node.LayoutMode != DesignerLayoutMode.Absolute) return false;
			moves.Add((node, parent));
			return true;
		}
	}

	/// <summary>Resizes an absolutely laid out element, through the same bounds edit a committed resize makes.</summary>
	public async Task<bool> ResizeElementAsync(string id, double width, double height)
		=> AbsoluteElement(id) is { } node && double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0
			&& await CommitCanvasDragAsync(Drag(node, node.X, node.Y, width, height));

	DesignerElementNode? AbsoluteElement(string id)
		=> state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(n => n.Id == id && n.LayoutMode == DesignerLayoutMode.Absolute);

	static ElementDragInfo Drag(DesignerElementNode node, double x, double y, double width, double height) => new() {
		Name = node.Id, StartX = node.X, StartY = node.Y, StartWidth = node.Width, StartHeight = node.Height,
		EndX = x, EndY = y, EndWidth = width, EndHeight = height,
	};

	public bool ShowNames { get => canvas.IsShowingNames; set => canvas.IsShowingNames = value; }

	/// <summary>Whether the whole rendered frame lies inside the visible canvas, which is what Fit promises.</summary>
	public bool FrameFitsViewport
	{
		get {
			canvas.UpdateLayout();
			var geometry = canvas.SurfaceGeometry();
			if (geometry.Viewport.IsEmpty) return false;
			var visible = geometry.Viewport;
			visible.Inflate(1, 1);
			return visible.Contains(geometry.Frame);
		}
	}

	/// <summary>Moves <paramref name="sourceId"/> to <paramref name="targetId"/>'s place among their siblings, as a
	/// pointer drag between them does.</summary>
	public async Task<bool> ReorderToAsync(string sourceId, string targetId)
		=> FindById(sourceId) != null && FindById(targetId) != null && await ReorderBetweenAsync(elements.Take(sourceId), elements.Take(targetId));

	public IReadOnlyList<(string Header, string Command, bool Enabled)> DescribeContextCommands() => canvas.DescribeContextCommands();
	public DesignerSurfaceGeometry SurfaceGeometry() => canvasController.SurfaceGeometry();

	/// <summary>Selects the element under a design point.</summary>
	public bool HitTest(double x, double y)
		=> state.Tree != null && NodeAt(state.Tree, new Point(x, y)) is { } hit && Chosen(SelectById(hit.Id));

	/// <summary>A rendered element's bounds in screen coordinates (null when it has none, or nothing is rendered).</summary>
	public Rect? ScreenBoundsOf(string id)
	{
		if (FindById(id) is not { Width: > 0, Height: > 0 } node || !canvas.HasRender) return null;
		return new Rect(canvas.SurfacePointToScreen(node.X, node.Y), canvas.SurfacePointToScreen(node.X + node.Width, node.Y + node.Height));
	}

	/// <summary>The host's plan for dropping <paramref name="typeName"/> at a design point, as dragging over it asks.</summary>
	public Task<DesignerDropTarget?> PlanDropAtAsync(string typeName, double x, double y)
		=> operations.Run(async () => host == null || disposed || !state.Accepted ? null : await host.PlanDropAsync(state.Version, typeName, x, y));

	/// <summary>Drops a toolbox item at a design point through the planned insertion a real drop performs.</summary>
	public async Task<bool> DropAtAsync(string typeName, double x, double y)
		=> ToolboxItems.FirstOrDefault(item => item.TypeName == typeName) is { } item && await DropAsync(item, x, y, null);

	/// <summary>Adds a dropped item where the host plans it, asking again when <paramref name="plan"/> is for an older document.</summary>
	Task<bool> DropAsync(DesignerToolboxItemInfo item, double x, double y, (DesignerDropTarget Target, long Version)? plan)
		=> AddToAsync(async target => {
			var planned = plan is { } shown && shown.Version == state.Version ? shown.Target : await target.PlanDropAsync(state.Version, item.TypeName, x, y);
			if (planned != null && !string.IsNullOrEmpty(planned.ContainerId))
				return await target.AddElementAsync(state.Version, planned.ContainerId, item, "", x, y, planned);
			var over = state.Tree == null ? null : NodeAt(state.Tree, new Point(x, y));
			return await target.AddElementAsync(state.Version, ContainerFor(over ?? selected).Id, item, "", -1, -1);
		});

	/// <summary>Binds (or clears) an event of an element through the same path as the Events pad.</summary>
	public Task<bool> SetElementEventAsync(string id, string eventName, string handler) => SetEventAsync(elements.Take(id), eventName, handler);

	/// <summary>Reads something from the host with one of its own methods; the session and document ids are added.</summary>
	public Task<T?> QueryHostAsync<T>(string method, IReadOnlyDictionary<string, object?> arguments)
		=> operations.Run(async () => host == null || disposed ? default : (T?)await host.InvokeHostAsync<T>(method, arguments));

	/// <summary>Edits the document with one of the host's own methods, which takes <c>baseVersion</c> (added here) and
	/// answers a session state: an accepted edit is one undo step, like any other. An element the host reports created
	/// is selected.</summary>
	public Task<bool> MutateHostAsync(string method, IReadOnlyDictionary<string, object?> arguments)
		=> EditAsync(async target => await target.InvokeHostAsync<DesignerSessionState>(method, new Dictionary<string, object?>(arguments) { ["baseVersion"] = state.Version }),
			movesElements: true, select: () => { if (state.CreatedElementId is { } created) SelectById(created); });

	/// <summary>Draws the current document again without changing its history.</summary>
	public void RefreshDesign() => QueueRender();

	/// <summary>The host's PNG of the design content, when its frame carries one.</summary>
	public byte[]? RenderFramePng()
	{
		var png = state.Render?.PngBase64;
		if (string.IsNullOrEmpty(png)) return null;
		try { return Convert.FromBase64String(png); } catch (FormatException) { return null; }
	}

	/// <summary>The size of the host's frame, whatever form it came in; null without one.</summary>
	public (int Width, int Height)? FrameSize => HasFrame ? (state.Render!.Width, state.Render.Height) : null;

	public (int Width, int Height)? RenderFrameSize => string.IsNullOrEmpty(state.Render?.PngBase64) ? null : (state.Render!.Width, state.Render.Height);

	/// <summary>Switches the document's window to its source view.</summary>
	public void ShowSource()
	{
		var window = WorkbenchWindow;
		if (window == null) return;
		for (var i = 0; i < window.ViewContents.Count; i++)
			if (!ReferenceEquals(window.ViewContents[i], this)) { window.SwitchView(i); return; }
	}

	#endregion

	void IFilterableToolbox.Filter(string text) => tools.Filter(text);
	int IFilterableToolbox.VisibleItemCount => tools.VisibleItemCount;
	string IFilterableToolbox.FilterText => tools.FilterText;

	public void Undo() => commands.Execute(DesignerCommandNames.Undo);
	public void Redo() => commands.Execute(DesignerCommandNames.Redo);
	public bool DeleteSelected() => commands.Execute(DesignerCommandNames.Delete);

	/// <summary>Leaves an edit to the queue: a failure is shown where it happens.</summary>
	static bool Start(Task<bool> edit)
	{
		_ = edit;
		return true;
	}

	#region Editing

	Task<bool> AddAsync(DesignerToolboxItemInfo item)
		=> AddToAsync(target => target.AddElementAsync(state.Version, ContainerFor(selected).Id, item, "", -1, -1));

	/// <summary>The container a new element goes to when no drop plan names one; inside a turn of the queue.</summary>
	DesignerElementNode ContainerFor(DesignerElementNode? node)
		=> (node != null ? NearestContainer(node) : null) ?? Flatten(state.Tree!).FirstOrDefault(IsContainer) ?? state.Tree!;

	/// <summary>Adds an element and selects it. False when the host accepted the edit but no new element appeared.</summary>
	async Task<bool> AddToAsync(Func<ContributedDesignerHostClient, Task<DesignerSessionState>> add)
	{
		HashSet<string> before = new(StringComparer.Ordinal);
		DesignerElementNode? added = null;
		var accepted = await EditAsync(async target => {
			if (state.Tree == null) return null;
			before = Flatten(state.Tree).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
			return await add(target);
		}, movesElements: true, accepted: () => added = (state.CreatedElementId is { } created ? selection.Find(created) : null)
			?? (state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(n => !before.Contains(n.Id))),
			select: () => { if (added != null) Select(added); });
		return accepted && added != null;
	}

	ContributedDesignerPropertyAdapter Adapter(DesignerElementNode node)
	{
		// The pad keeps this adapter while edits change the document: it means the element, not whatever has its id later.
		var element = elements.Take(node.Id);
		return new(node,
			(name, value) => SetPropertyAsync(element, name, value),
			(name, handler) => SetEventAsync(element, name, handler),
			name => ResetPropertyAsync(element, name),
			(name, items) => EditAsync(async target => await target.SetItemsAsync(state.Version, IdOf(element), items, name)),
			handler => _ = GoToHandlerAsync(handler),
			name => host?.ListSuggestionsAsync(node.Id, name) ?? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()),
			() => { if (!disposed) ShowProperties(NewPropertyObject()); });
	}

	/// <summary>Sets a property; "$id" is the element's identity (a rename), so the renamed element stays selected.</summary>
	Task<bool> SetPropertyAsync(DesignerElementReference element, string name, string value)
		=> name == "$id" ? RenameAsync(element, value, (target, id) => target.SetPropertyAsync(state.Version, id, name, value))
			: EditAsync(async target => await target.SetPropertyAsync(state.Version, IdOf(element), name, value));

	sealed record CodeRename(DesignerCodeRename Code, string Before, string After);

	/// <summary>Renames an element in the document and, through the code-behind provider, in the code.</summary>
	Task<bool> RenameAsync(DesignerElementReference element, string newName, Func<ContributedDesignerHostClient, string, Task<DesignerSessionState>> rename)
	{
		DesignerCodeRename? code = null;
		var before = "";
		return EditAsync(async target => {
			var id = IdOf(element);
			if (codeBehind != null && missingTextError == null && selection.Find(id) is { } node) {
				before = documentText;
				code = await codeBehind.PrepareRenameAsync(NewCodeBehindContext(null), node, newName);
			}
			return await rename(target, id);
		}, select: () => SelectById(newName), textTaken: () => {
			if (code == null) return;
			codeRenames.Add(new(code, before, documentText));
			code.Apply();
		});
	}

	Task<bool> ResetPropertyAsync(DesignerElementReference element, string name)
		=> EditAsync(async target => await target.ResetPropertyAsync(state.Version, IdOf(element), name));

	/// <summary>Binds (or, with an empty handler, clears) an event. A code-behind provider may bind it itself; otherwise
	/// the host writes it into the document and the provider then brings the handler code in step.</summary>
	async Task<bool> SetEventAsync(DesignerElementReference element, string name, string handler)
	{
		var handled = false;
		var accepted = await EditAsync(async target => {
			var id = IdOf(element);
			if (codeBehind != null && missingTextError == null && selection.Find(id) is { } node
				&& await codeBehind.TryBindEventAsync(NewCodeBehindContext(null), node, name, handler)) {
				handled = true;
				if (!disposed) Rebuild();
				return null;
			}
			return await target.SetEventAsync(state.Version, id, name, handler);
		}, boundHandler: string.IsNullOrEmpty(handler) ? null : handler);
		return accepted || handled;
	}

	/// <summary>Goes to the handler an event already has.</summary>
	Task<bool> GoToHandlerAsync(string handler)
		=> operations.Run(async () => { await NotifyCodeBehindAsync(DesignerCodeBehindChange.EventBound, handler); return true; });

	CodeBehindContext NewCodeBehindContext(string? boundHandler) => new(this, boundHandler);

	/// <summary>Takes the text the host holds now, inside a turn. Until it is here, a save says that the text is missing.</summary>
	async Task TakeTextAsync(ContributedDesignerHostClient target)
	{
		missingTextError = "The design host has not returned it.";
		var generation = loadGeneration;
		try {
			// No fallback: an older text must not pass for this one.
			var text = await target.GetCurrentTextOrRecoveryAsync(state.Version, null!) ?? throw new InvalidOperationException("The design host returned no text.");
			if (generation != loadGeneration) return;
			documentText = text;
			missingTextError = null;
			SourcePane.ShowText(designedFile, this, text);
		} catch (Exception exception) when (generation == loadGeneration) {
			missingTextError = exception.GetBaseException().Message;
			throw;
		}
	}

	/// <summary>Runs the provider after a change; a failure is reported, never thrown into the edit that caused it.</summary>
	async Task NotifyCodeBehindAsync(DesignerCodeBehindChange change, string? boundHandler = null)
	{
		if (codeBehind == null || host?.IsAlive != true || missingTextError != null) return;
		var context = NewCodeBehindContext(boundHandler);
		var changed = false;
		try {
			await codeBehind.DocumentChangedAsync(context, change);
			changed = context.Reported || codeBehindNotice.Succeeded();
		} catch (Exception exception) {
			AddInLog.Log.Warn($"Designer {descriptor.Id}: code-behind update failed: {exception}");
			codeBehindNotice.Fail("The code behind could not be updated: " + exception.GetBaseException().Message);
			changed = true;
		}
		if (changed && !disposed) ShowDiagnostics();
	}

	/// <summary>Copies the handlers the provider binds outside the document into the tree the pads show.</summary>
	void MergeCodeBehindEvents()
	{
		foreach (var merged in mergedEvents) merged.Handler = "";
		mergedEvents.Clear();
		if (codeBehind == null || state.Tree == null || host?.IsAlive != true || missingTextError != null) return;
		try {
			var nodes = Flatten(state.Tree).ToDictionary(n => n.Id, StringComparer.Ordinal);
			foreach (var (elementId, eventName, handler) in codeBehind.ReadBoundEvents(NewCodeBehindContext(null), state.Tree))
				if (nodes.TryGetValue(elementId, out var node) && node.Events.FirstOrDefault(e => e.Name == eventName) is { } item && string.IsNullOrEmpty(item.Handler)) {
					item.Handler = handler;
					mergedEvents.Add(item);
				}
		} catch (Exception exception) {
			AddInLog.Log.Warn($"Designer {descriptor.Id}: could not read bound events: {exception.Message}");
		}
	}

	sealed class CodeBehindContext : DesignerCodeBehindContext
	{
		readonly ContributedDesignerViewContent view;

		public CodeBehindContext(ContributedDesignerViewContent view, string? boundHandler)
		{
			this.view = view;
			BoundHandler = boundHandler;
			Text = view.documentText;
		}

		public bool Reported { get; private set; }
		public override string FileName => view.designedFile.FileName.ToString();
		public override string Text { get; }
		public override string? BoundHandler { get; }

		public override Task<T> InvokeHostAsync<T>(string method, IReadOnlyDictionary<string, object?> arguments)
			=> (view.host ?? throw new InvalidOperationException("The design host is not running.")).InvokeHostAsync<T>(method, arguments);

		public override void Report(string message)
		{
			view.codeBehindNotice.Report(message);
			Reported = true;
		}

		public override void OpenFile(string fileName, int line)
		{
			var opened = SD.FileService.OpenFile(ICSharpCode.Core.FileName.Create(fileName));
			if (opened?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) is not ICSharpCode.SharpDevelop.Editor.ITextEditor editor)
				return;
			line = Math.Clamp(line, 1, editor.Document.LineCount);
			var text = editor.Document.GetText(editor.Document.GetLineByNumber(line));
			// Where the text of the line begins, or after the indentation of an empty one.
			editor.JumpTo(line, text.Length - text.TrimStart().Length + 1);
		}
	}

	bool SelectById(string id)
	{
		var node = selection.Flatten().FirstOrDefault(n => n.Id == id || n.Name == id);
		return node != null && selection.Select(node);
	}

	bool SelectByIds(IEnumerable<string> ids)
	{
		var found = ids.Select(id => selection.Flatten().FirstOrDefault(node => node.Id == id || node.Name == id)?.Id).OfType<string>().ToArray();
		return found.Length > 0 && pads.CommitSelection(found);
	}

	// The designer's own copy, kept beside the system clipboard so a multi-element copy round-trips as separate
	// snippets; other text on the clipboard pastes as one snippet.
	static string[] clipboardSnippets = Array.Empty<string>();
	static string? clipboardText;
	// The element type of the first copied element, so Paste Here can ask the host where such an element would go.
	static string? clipboardType;

	async Task<bool> CopySelectionAsync()
	{
		if (host == null || selection.SelectedIds.Count == 0) return false;
		var chosen = TakeSelection();
		var copied = false;
		copying++;
		try {
			// Counts as an edit: closing the document must not lose the copy. It leaves the document as it is.
			await EditAsync(async target => { await CopyToClipboardAsync(target, SelectionNow(chosen)); copied = true; return null; }, takeOver: false);
		} finally {
			copying--;
		}
		return copied;
	}

	/// <summary>Copies, then deletes, the selection. The delete is the one undo step.</summary>
	Task<bool> CutSelectionAsync()
	{
		if (host == null || selection.SelectedIds.Count == 0) return Task.FromResult(false);
		return RemoveSelectionAsync(async (target, ids) => { await CopyToClipboardAsync(target, ids); return true; });
	}

	async Task CopyToClipboardAsync(ContributedDesignerHostClient target, string[] ids)
	{
		if (ids.Length == 0) throw new InvalidOperationException("Nothing is selected.");
		var copied = await target.CopyElementsAsync(state.Version, ids);
		if (!copied.Accepted) throw new InvalidOperationException(copied.Error);
		clipboardSnippets = copied.Snippets.ToArray();
		clipboardText = string.Join(Environment.NewLine, clipboardSnippets);
		clipboardType = selection.Flatten().FirstOrDefault(node => node.Id == ids[0])?.Type;
		try { Clipboard.SetText(clipboardText); } catch (Exception) { /* the designer's own copy still pastes */ }
	}

	static string[] ClipboardSnippets()
	{
		string? text = null;
		try { text = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch (Exception) { }
		if (text == null || text == clipboardText) return clipboardSnippets;
		return text.Length > 0 ? new[] { text } : Array.Empty<string>();
	}

	Task<bool> PasteIntoSelectionAsync()
	{
		var chosen = TakeSelection();
		return PasteAsync(async target => (SelectionNow(chosen).FirstOrDefault() ?? state.Tree?.Id) is { } id && ClipboardSnippets() is { Length: > 0 } snippets
			? await target.PasteElementsAsync(state.Version, id, snippets) : null);
	}

	/// <summary>Paste Here at a design point: where the host would put a dropped element of the copied type, else into
	/// the element under the point.</summary>
	public Task<bool> PasteHereAtAsync(double x, double y)
		=> PasteAsync(async target => {
			if (state.Tree == null || ClipboardSnippets() is not { Length: > 0 } snippets) return null;
			if (await PlanPasteAtAsync(target, snippets, x, y) is { } planned)
				return await target.PasteElementsAsync(state.Version, planned.TargetId, snippets, planned.AfterId);
			return await target.PasteElementsAsync(state.Version, (NodeAt(state.Tree, new Point(x, y)) ?? state.Tree).Id, snippets);
		});

	Task<bool> PasteAsync(Func<ContributedDesignerHostClient, Task<DesignerSessionState?>> paste)
		=> EditAsync(paste, movesElements: true, select: () => { if (state.CreatedElementIds.Count > 0) SelectByIds(state.CreatedElementIds); });

	/// <summary>Pass as a paste's <c>afterId</c> to insert before the container's first child (the GTK and MewUI
	/// hosts take it; a host that does not know it finds no such child and appends).</summary>
	public const string PasteFirst = "$first";

	/// <summary>Where Paste Here puts the designer's own copy: the container and slot the host would give a dropped
	/// element of the copied type at that point, as the paste's target and the sibling to follow. Null when the clipboard
	/// holds other text, the host plans no drops, or the plan has no index (the paste then targets the element under
	/// the point and appends, as before).</summary>
	async Task<(string TargetId, string AfterId)?> PlanPasteAtAsync(ContributedDesignerHostClient target, string[] snippets, double x, double y)
	{
		if (clipboardType == null || !ReferenceEquals(snippets, clipboardSnippets) || state.Tree == null) return null;
		var plan = await target.PlanDropAsync(state.Version, clipboardType, x, y);
		if (plan?.Index is not { } index || string.IsNullOrEmpty(plan.ContainerId)) return null;
		var container = Flatten(state.Tree).FirstOrDefault(node => node.Id == plan.ContainerId);
		return container == null ? null : PasteSlot(container, index);
	}

	/// <summary>The paste arguments for inserting at <paramref name="index"/> among a container's children.</summary>
	public static (string TargetId, string AfterId) PasteSlot(DesignerElementNode container, int index)
		=> index <= 0 || container.Children.Count == 0 ? (container.Id, PasteFirst)
			: (container.Id, container.Children[Math.Min(index, container.Children.Count) - 1].Id);

	/// <summary>Copies the selection and pastes it right after itself in the same container, without touching the
	/// clipboard.</summary>
	public Task<bool> DuplicateSelectionAsync()
	{
		if (host == null || selection.SelectedIds.Count == 0) return Task.FromResult(false);
		var chosen = TakeSelection();
		return PasteAsync(async target => {
			var ids = SelectionNow(chosen);
			if (state.Tree == null || ids.Length == 0) return null;
			DesignerElementNode? ParentOf(string id) => Flatten(state.Tree).FirstOrDefault(node => node.Children.Any(child => child.Id == id));
			var parent = ParentOf(ids[^1]);
			// A duplicate is a sibling: a selection spanning containers has no single place to go.
			if (parent == null || ids.Any(id => ParentOf(id) != parent)) throw new InvalidOperationException("Duplicate needs elements that share one container.");
			var copied = await target.CopyElementsAsync(state.Version, ids);
			if (!copied.Accepted) throw new InvalidOperationException(copied.Error);
			return await target.PasteElementsAsync(state.Version, parent.Id, copied.Snippets.ToArray(), ids[^1]);
		});
	}

	/// <summary>Moves the primary selected element among its siblings by what <paramref name="delta"/> says for its id.</summary>
	Task<bool> ReorderSelectedAsync(Func<string, int> delta)
	{
		if (selected == null) return Task.FromResult(false);
		return ReorderAsync(elements.Take(selected.Id), delta);
	}

	Task<bool> ReorderAsync(DesignerElementReference element, Func<string, int> delta)
	{
		var id = "";
		return EditAsync(async target => delta(id = IdOf(element)) is not 0 and var by ? await target.ReorderAsync(state.Version, id, by) : null,
			movesElements: true, select: () => SelectById(id));
	}

	async void RequestRename()
	{
		if (selected == null) return;
		var (element, oldName) = (elements.Take(selected.Id), ContributedDesignerPropertyAdapter.NameOf(selected));
		var newName = SD.MessageService.ShowInputBox("${res:SharpDevelop.Refactoring.Rename}", "${res:Designer.Rename.NewName}", oldName)?.Trim();
		if (string.IsNullOrEmpty(newName) || string.Equals(newName, oldName, StringComparison.Ordinal)) return;
		if (!await RenameAsync(element, newName, (target, id) => target.RenameAsync(state.Version, id, newName)) && !disposed)
			SD.MessageService.ShowError(diagnostic.Text);
	}

	Task<bool> StepAsync(bool undo)
	{
		var before = "";
		return EditAsync(async target => {
			before = documentText;
			return undo ? (state.CanUndo ? await target.UndoAsync(state.Version) : null) : state.CanRedo ? await target.RedoAsync(state.Version) : null;
		}, movesElements: true, isStep: true, select: () => SelectByIds(selectionSteps.Find(undo, before, documentText)), textTaken: () => {
			if (undo)
				codeRenames.FindLast(rename => rename.After == before && rename.Before == documentText)?.Code.Undo();
			else
				codeRenames.FindLast(rename => rename.Before == before && rename.After == documentText)?.Code.Apply();
		});
	}

	Task<bool> DeleteElementsAsync() => RemoveSelectionAsync((_, ids) => Task.FromResult(ids.Length > 0));

	// The selection that is being removed.
	int removing = -1;

	/// <summary>Deletes the selection and selects the container it was in, so that a Paste goes there.</summary>
	async Task<bool> RemoveSelectionAsync(Func<ContributedDesignerHostClient, string[], Task<bool>> prepare)
	{
		// Delete pressed twice: in its turn the second one would find the container selected and take that, too.
		var revision = selectionRevision;
		if (removing == revision) return false;
		removing = revision;
		var chosen = TakeSelection();
		DesignerElementNode? before = null;
		var removed = Array.Empty<string>();
		try {
			return await EditAsync(async target => {
				(before, removed) = (state.Tree, SelectionNow(chosen));
				return await prepare(target, removed) ? await target.DeleteElementsAsync(state.Version, removed) : null;
			}, movesElements: true, select: () => Select(DesignerSelectionSteps.ContainerOf(before, removed, state.Tree) is { } container ? selection.Find(container) : null));
		} finally {
			if (removing == revision) removing = -1;
		}
	}

	void MakeCurrentView()
	{
		if (designedFile.CurrentView is { } current && current != this && WorkbenchWindow is { } window)
			window.SwitchView(window.ViewContents.IndexOf(this));
	}

	/// <summary>Makes this the view that saves the file. In a split document the source pane may have been activated last;
	/// it would then save its own text and drop the designer's edit without a word. False when the edit cannot go ahead:
	/// the source had changes, which the designer has only now taken over, or the window cannot activate this view.</summary>
	bool TakeOverFile()
	{
		if (loading || loadedText == null) {
			// The load is behind this edit in the queue, or it has failed and the host may still have the design before it.
			diagnostic.Text = DesignerText.Get("Designer.Surface.SourceTookOver", "The designer has taken over changes from the source. Please repeat the edit.");
			return false;
		}
		if (designedFile.CurrentView is not { } current || current == this) return true;
		var generation = loadGeneration;
		MakeCurrentView();
		if (designedFile.CurrentView == this && generation == loadGeneration) return true;
		diagnostic.Text = designedFile.CurrentView == this
			? DesignerText.Get("Designer.Surface.SourceTookOver", "The designer has taken over changes from the source. Please repeat the edit.")
			: "The source view is the active one. Activate the designer before editing in it.";
		commands.Invalidate();
		return false;
	}

	/// <summary>Makes one edit in its turn: takes over the file, calls the host, takes the new text, brings the code behind in
	/// step and shows the result. Never fails: false when the edit was not made, and the reason is shown.</summary>
	/// <param name="call">Everything that depends on the design (selection, bounds, <see cref="Version"/>) belongs in here, because
	/// an earlier edit can change it between the user's request and the turn. Null means there was nothing to do.</param>
	/// <param name="edit">False for a call that leaves the document as it is.</param>
	/// <param name="movesElements">The edit can give an element's id to another element.</param>
	/// <param name="accepted">Runs once the new tree is shown.</param>
	/// <param name="select">Selects what the edit made, unless the user has chosen something else meanwhile.</param>
	/// <param name="textTaken">Runs once the new text is here, before the code behind is brought in step and the tree is shown.</param>
	Task<bool> EditAsync(Func<ContributedDesignerHostClient, Task<DesignerSessionState?>> call, bool edit = true, string? boundHandler = null,
		bool movesElements = false, Action? select = null, Action? accepted = null, bool takeOver = true, Action? textTaken = null, bool isStep = false)
	{
		if (edit && operations.PendingEdits == 0) failedEdit = null;
		var requested = selectionRevision;
		if (edit && takeOver && !disposed && host != null) {
			// Before the edit is queued: what was typed in the source is loaded first, and the edit is made in the new text.
			try {
				MakeCurrentView();
			} catch (Exception exception) {
				// The edit tries it again in its turn and reports the reason.
				AddInLog.Log.Warn($"Designer {descriptor.Id}: activating the design before an edit failed: {exception.Message}");
			}
		}
		return operations.Run(async () => {
			if (disposed || host is not { } target) return false;
			if (edit && takeOver && !TakeOverFile()) { failedEdit ??= diagnostic.Text; return false; }
			var (generation, baseVersion) = (loadGeneration, state.Version);
			var (textBefore, selectedBefore) = (documentText, selection.SelectedIds);
			// A closed designer shows nothing, and a newer source text is about to replace this document.
			bool Stale() => disposed || generation != loadGeneration;
			try {
				var result = await call(target);
				if (result == null || disposed) return false;
				if (generation != loadGeneration) {
					// The update with the newer text must follow this version.
					if (result.Accepted && result.Version > state.Version) state = result;
					return false;
				}
				// The state moved while the call was in flight (a recovered host): adopt the answer only when it is ahead.
				if (state.Version != baseVersion && !(result.Accepted && result.Version > state.Version)) { commands.Invalidate(); return false; }
				// A refused edit leaves the document as it was (same version, not accepted, with the reason): show the reason
				// and keep the last good state.
				if (!result.Accepted && state.Accepted && result.Version == baseVersion) {
					if (edit) failedEdit ??= result.Error;
					diagnostic.Text = result.Error;
					commands.Invalidate();
					return false;
				}
				state = result;
				if (state.Accepted && edit) {
					designedFile.MakeDirty();
					// A new edit starts a new message: the provider reports again if it still applies.
					codeBehindNotice.Clear();
					try {
						await TakeTextAsync(target);
						if (Stale()) return false;
						textTaken?.Invoke();
						await NotifyCodeBehindAsync(boundHandler != null ? DesignerCodeBehindChange.EventBound : DesignerCodeBehindChange.Edited, boundHandler);
					} finally {
						// The edit is made, whatever became of its text.
						if (!Stale()) ShowEdited();
					}
					if (movesElements && !isStep)
						selectionSteps.Add(textBefore, documentText, selectedBefore, selection.SelectedIds);
				} else
					ShowEdited();
				return !Stale() && state.Accepted;
			} catch (Exception exception) {
				var reason = exception.GetBaseException().Message;
				if (edit) failedEdit ??= reason;
				if (!disposed) {
					diagnostic.Text = reason;
					commands.Invalidate();
				}
				return false;
			}
		}, edit);

		void ShowEdited()
		{
			Rebuild(movesElements);
			accepted?.Invoke();
			if (selectionRevision == requested)
				select?.Invoke();
			else if (chosenSelection.Select(elements.Resolve).OfType<string>().ToArray() is var ids && !ids.SequenceEqual(selection.SelectedIds))
				pads.CommitSelection(ids);
			commands.Invalidate();
			_ = RefreshVerbsAsync();
		}
	}

	/// <summary>The id the element has in this turn. An edit of an element that cannot be found any more is not made.</summary>
	string IdOf(DesignerElementReference element)
		=> elements.Resolve(element) ?? throw new InvalidOperationException(DesignerText.Get("Designer.Surface.DesignChanged", "The design changed before this edit could be made. Please repeat the edit."));

	void MarkChosenSelection()
	{
		selectionRevision++;
		chosenSelection = selection.SelectedIds.Select(elements.Take).ToArray();
	}

	bool Chosen(bool changed)
	{
		if (changed) MarkChosenSelection();
		return changed;
	}

	(int Revision, DesignerElementReference[] Elements) TakeSelection() => (selectionRevision, selection.SelectedIds.Select(elements.Take).ToArray());

	/// <summary>What a selection command works on in its turn: the selection that the edits before it left, or the one the user
	/// saw if the user has chosen something else since.</summary>
	string[] SelectionNow((int Revision, DesignerElementReference[] Elements) taken)
		=> taken.Revision == selectionRevision ? selection.SelectedIds.ToArray() : taken.Elements.Select(IdOf).ToArray();

	bool IPendingEdits.HasPendingEdits => operations.PendingEdits > 0;

	async Task IPendingEdits.WhenEditsLandedAsync()
	{
		await operations.WhenIdle();
		if (failedEdit != null) throw new InvalidOperationException(failedEdit);
	}

	/// <summary>Binds the Properties pad, which replaces its rows. An answer of the host can come while the user types in the next
	/// row: then the pad is bound when the user leaves it, so that what is typed is not lost.</summary>
	void ShowProperties(object? value)
	{
		var sameElement = value != null && selection.SelectedIds.Count == 1 && properties.SelectedObject is ContributedDesignerPropertyAdapter bound
			&& bound.Node.Id == selection.SelectedIds[0];
		if (typingIn is { } typing) {
			if (sameElement) return;
			typing.LostKeyboardFocus -= TypingEnded;
			typingIn = null;
		}
		if (sameElement && Keyboard.FocusedElement is TextBox { IsReadOnly: false } box && box.GetBindingExpression(TextBox.TextProperty)?.IsDirty == true
			&& (SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid is { SelectedObject: ContributedDesignerPropertyAdapter shown } grid
			&& grid.IsAncestorOf(box) && ReferenceEquals(properties.SelectedObject, shown)) {
			typingIn = box;
			box.LostKeyboardFocus += TypingEnded;
			return;
		}
		properties.SelectedObject = value!;
	}

	/// <summary>The grid reads its rows again only for another object.</summary>
	object? NewPropertyObject()
	{
		var nodes = selection.SelectedIds.Select(selection.Find).OfType<DesignerElementNode>().ToArray();
		return nodes.Length switch { 0 => null, 1 => Adapter(nodes[0]), _ => new DesignerMultiPropertyAdapter(nodes.Select(node => (object)Adapter(node))) };
	}

	void TypingEnded(object sender, KeyboardFocusChangedEventArgs e)
	{
		((TextBox)sender).LostKeyboardFocus -= TypingEnded;
		// After the row has committed what was typed.
		canvas.Dispatcher.BeginInvoke(new Action(() => {
			if (!ReferenceEquals(typingIn, sender)) return;
			typingIn = null;
			if (!disposed) ShowProperties(NewPropertyObject());
		}), DispatcherPriority.Background);
	}

	#endregion

	#region Canvas

	void ConfigureCanvas()
	{
		canvas.Capabilities = BaseCapabilities;
		canvas.ResizeHandlesEnabled = false;
		// A host describes a frame only for a design whose root is a window.
		canvas.WindowTitleBarSelectsRoot = true;
		UpdateContextCommands();
		canvas.ContextCommandCanExecute = command => command.StartsWith(VerbCommandPrefix, StringComparison.Ordinal)
			? VerbFor(command) is { Enabled: true } && host?.IsAlive == true
			: DesignerStandardCommands.CanExecute(command, CommandContext(), Array.Empty<string>(), _ => false);
		// A theme preview is not an edit: the host re-renders, the document text stays as it is.
		canvas.DesignThemeRequested += (_, theme) => _ = RequestThemeAsync(theme);
		canvasController.ClearsSelectionOnEmptyClick = true;
		canvasController.SelectionChanged += (_, ids) => { if (!ids.SequenceEqual(selection.SelectedIds)) { pads.CommitSelection(ids); MarkChosenSelection(); } };
		canvasController.ElementPicked += (_, id) => { if (!selection.SelectedIds.Contains(id)) Chosen(SelectById(id)); };
		canvasController.ElementDoubleClicked += (_, element) => {
			if (codeBehind != null && element != null && selection.Find(element.Name) is { } node) Adapter(node).BindDefaultEvent();
		};
		canvasController.ElementsMoving += (_, moves) => FollowReorder(moves);
		canvasController.ElementDragCommitted += (_, drag) => _ = CommitCanvasDragAsync(drag);
		canvas.SurfaceElementDragStarted += (_, _) => EndReorder();
		canvas.SurfaceElementDragCancelled += (_, _) => EndReorder();
		// A drag whose release never came ends without an event at the next press.
		canvas.AddHandler(UIElement.PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => EndReorder()), handledEventsToo: true);
		canvasController.ElementGroupDragCommitted += (_, moves) => {
			// Every element of a group drag moves by the same distance.
			_ = OrRestoreAsync(moves.Count == 0 ? Task.FromResult(false) : MoveElementsAsync(moves.Select(move => move.Name).ToArray(), moves[0].DX, moves[0].DY));
		};
		canvasController.ContextCommandRequested += (_, command) => {
			if (command.Command == "delete") DeleteSelected();
			else if (command.Command.StartsWith(VerbCommandPrefix, StringComparison.Ordinal)) _ = InvokeVerbAsync(command.Command);
			else _ = RunEditCommandAsync(command.Command);
		};
		canvas.RenameRequested += (_, _) => RequestRename();
		canvasController.NudgeRequested += (_, delta) => _ = NudgeSelectedAsync(delta.DX, delta.DY);
		canvasController.UndoRedoRequested += (_, undo) => { if (undo) Undo(); else Redo(); };
		canvas.AllowDrop = true;
		canvas.DragOver += (_, e) => {
			var item = ToolboxItemFor(e.Data);
			e.Effects = item != null ? DragDropEffects.Copy : DragDropEffects.None;
			if (item != null) {
				var design = canvas.ToDesignPoint(e.GetPosition(canvas));
				_ = PlanDropAsync(item.TypeName, design.X, design.Y);
			} else ShowDropIndicator(null);
			e.Handled = true;
		};
		canvas.DragLeave += (_, _) => ShowDropIndicator(null);
		canvas.Drop += (_, e) => {
			var (plan, plannedType) = (dropPlan, dropPlanKey?.Type);
			ShowDropIndicator(null);
			if (ToolboxItemFor(e.Data) is not { } item) return;
			var design = canvas.ToDesignPoint(e.GetPosition(canvas));
			// The container and position the indicator showed; the host re-plans from its own measured bounds. Without an answer
			// yet for this drag, the drop point is planned now rather than adding to the first container, which may be one that
			// takes no more children (a GTK window holds a single child).
			_ = DropAsync(item, design.X, design.Y, plan != null && plannedType == item.TypeName ? (plan, dropPlanVersion) : null);
			e.Handled = true;
		};
	}

	void UpdateContextCommands()
	{
		IEnumerable<(string Header, string Command)> items = DesignerStandardCommands.EditMenu(pasteHere: true)
			.Append(("-", "")).Concat(DesignerStandardCommands.MoveMenu);
		if (verbs.Length > 0)
			items = items.Append(("-", "")).Concat(verbs.Select(verb => (verb.Text, VerbCommandPrefix + verb.Index.ToString(System.Globalization.CultureInfo.InvariantCulture))));
		canvas.SetContextCommands(items);
	}

	/// <summary>Asks the host for the selection's verbs. A host without <c>design/list-verbs</c> is asked once. Only the
	/// newest request applies, so a slow answer for an earlier selection is dropped.</summary>
	Task RefreshVerbsAsync() => verbsRefresh = AskForVerbsAsync();

	async Task AskForVerbsAsync()
	{
		var request = ++verbsRequest;
		var ids = selection.SelectedIds.ToArray();
		var version = state.Version;
		var found = Array.Empty<DesignerVerbInfo>();
		var tooOld = false;
		if (ids.Length > 0 && host?.IsAlive == true && !verbsUnsupported && state.Accepted) {
			try {
				var listed = await host.ListVerbsAsync(state.Version, ids).ConfigureAwait(true);
				if (listed == null) verbsUnsupported = true;
				else if (!listed.Accepted) tooOld = operations.PendingEdits > 0 || version != state.Version;
				else found = listed.Items.Where(verb => verb.Visible && !string.IsNullOrEmpty(verb.Text)).ToArray();
			} catch (Exception exception) {
				AddInLog.Log.Debug($"Designer {descriptor.Id}: list-verbs failed: {exception.GetBaseException().Message}");
				tooOld = operations.PendingEdits > 0 || version != state.Version;
			}
		}
		if (request != verbsRequest || disposed) return;
		if (tooOld) {
			// An edit was under way. The menu keeps what it has until the edit has ended, and is then asked for again.
			await operations.WhenIdle();
			if (request == verbsRequest && !disposed) await RefreshVerbsAsync();
			return;
		}
		var changed = found.Length > 0 || verbs.Length > 0;
		verbs = found;
		verbsElementIds = ids;
		verbsVersion = version;
		if (changed) UpdateContextCommands();
	}

	DesignerVerbInfo? VerbFor(string command)
		=> int.TryParse(command.AsSpan(VerbCommandPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
			? verbs.FirstOrDefault(verb => verb.Index == index) : null;

	async Task<bool> InvokeVerbAsync(string command)
	{
		if (host == null || verbsElementIds.Length == 0 || VerbFor(command) is not { Enabled: true } verb) return false;
		var targets = verbsElementIds.Select(elements.Take).ToArray();
		var version = verbsVersion;
		string? argument = null;
		if (verb.Input is { } input) {
			argument = input.Multiline ? AskForBlock(input) : SD.MessageService.ShowInputBox(input.Title, input.Prompt, input.Default);
			if (argument == null) return false;
		}
		// A verb that created something (a wrapper, an action button) selects it; otherwise the selection stays.
		var invoked = await EditAsync(async target => {
			var ids = targets.Select(IdOf).ToArray();
			var index = verb.Index;
			// The index is that of the list for the version it was asked for.
			if (version != state.Version && await target.ListVerbsAsync(state.Version, ids) is { } listed)
				index = listed.Items.FirstOrDefault(item => item.Text == verb.Text && item.Enabled)?.Index
					?? throw new InvalidOperationException("\"" + verb.Text.Replace("&", "") + "\" is not available any more.");
			return await target.InvokeVerbAsync(state.Version, ids, index, argument);
		}, movesElements: true, select: () => {
			if (state.CreatedElementIds.Count > 0) SelectByIds(state.CreatedElementIds);
			else if (state.CreatedElementId is { } created) SelectById(created);
			else SelectByIds(targets.Select(target => target.Id).Where(id => selection.Find(id) != null).ToArray());
		});
		if (!invoked && verb.Input != null && !disposed) SD.MessageService.ShowError(state.Accepted ? diagnostic.Text : state.Error);
		return invoked;
	}

	/// <summary>A plain multi-line editor for a verb that edits a block of text, until verbs can bring their own dialog.</summary>
	static string? AskForBlock(DesignerVerbInput input)
	{
		var window = new Window {
			Title = input.Title, Width = 760, Height = 520,
			WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = DialogOwner.ActiveOr(Application.Current?.MainWindow),
		};
		var text = new TextBox {
			Text = input.Default, AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Menlo, Consolas, monospace"),
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap,
		};
		var ok = new Button { Content = DesignerText.Button("Global.OKButtonText", "OK"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 6, 6, 0) };
		var cancel = new Button { Content = DesignerText.Button("Global.CancelButtonText", "Cancel"), IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 6, 0, 0) };
		var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		buttons.Children.Add(ok);
		buttons.Children.Add(cancel);
		var panel = new DockPanel { Margin = new Thickness(8) };
		if (!string.IsNullOrEmpty(input.Prompt)) {
			var prompt = new TextBlock { Text = input.Prompt, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
			DockPanel.SetDock(prompt, Dock.Top);
			panel.Children.Add(prompt);
		}
		DockPanel.SetDock(buttons, Dock.Bottom);
		panel.Children.Add(buttons);
		panel.Children.Add(text);
		window.Content = panel;
		var accepted = false;
		ok.Click += (_, _) => { accepted = true; window.Close(); };
		window.ShowDialog();
		return accepted && text.Text != input.Default ? text.Text : null;
	}

	DesignerToolboxItemInfo? ToolboxItemFor(IDataObject data)
		=> ToolboxDragData.GetTypeName(data) is { } type ? ToolboxItems.FirstOrDefault(item => item.TypeName == type) : null;

	/// <summary>Asks the host where the dragged item would go and draws its indicator. A drag fires many DragOver
	/// events: a point within a pixel of the last one is not asked again, and only the newest answer is drawn.</summary>
	async Task PlanDropAsync(string typeName, double x, double y)
	{
		if (host == null || !state.Accepted) return;
		if (dropPlanKey is { } last && last.Type == typeName && Math.Abs(last.X - x) < 1 && Math.Abs(last.Y - y) < 1) return;
		dropPlanKey = (typeName, x, y);
		var request = ++dropPlanRequest;
		var version = state.Version;
		DesignerDropTarget? plan = null;
		try { plan = await host.PlanDropAsync(state.Version, typeName, x, y).ConfigureAwait(true); }
		catch (Exception exception) { AddInLog.Log.Debug($"Designer {descriptor.Id}: plan-drop failed: {exception.GetBaseException().Message}"); }
		if (request == dropPlanRequest && dropPlanKey != null) { dropPlanVersion = version; ShowDropIndicator(plan); }
	}

	void ShowDropIndicator(DesignerDropTarget? plan)
	{
		dropPlan = plan;
		if (plan == null) { dropPlanKey = null; dropPlanRequest++; }
		DrawIndicator(plan?.Indicator);
	}

	void DrawIndicator(double[]? bounds)
	{
		if (!canvas.ExtensionLayer.Children.Contains(dropIndicator)) canvas.ExtensionLayer.Children.Add(dropIndicator);
		if (bounds is not { Length: 4 } rect) { dropIndicator.Visibility = Visibility.Collapsed; return; }
		var origin = canvas.DesignToContentPoint(rect[0], rect[1]);
		Canvas.SetLeft(dropIndicator, origin.X);
		Canvas.SetTop(dropIndicator, origin.Y);
		dropIndicator.Width = Math.Max(2, rect[2] * canvas.ViewportScale);
		dropIndicator.Height = Math.Max(2, rect[3] * canvas.ViewportScale);
		dropIndicator.Visibility = Visibility.Visible;
	}

	bool IToolboxSourceDropHandler.CanAcceptToolboxDrop(IDataObject data) => ToolboxItemFor(data) != null;

	async Task<ToolboxSourceEdit?> IToolboxSourceDropHandler.PlanToolboxDropAsync(IDataObject data, string sourceText, int offset)
	{
		if (host?.IsAlive != true || ToolboxItemFor(data) is not { } item) return null;
		try {
			return await host.PlanSourceDropAsync(sourceText, offset, item.TypeName) is { } edited
				? ToolboxSourceEdit.FromDifference(sourceText, edited) : null;
		} catch (Exception exception) {
			AddInLog.Log.Debug($"Designer {descriptor.Id}: plan-source-drop failed: {exception.GetBaseException().Message}");
			return null;
		}
	}

	DesignerStandardCommands.Context CommandContext() => new(host?.IsAlive == true, selection.SelectedIds.Count, copying > 0 || ClipboardSnippets().Length > 0,
		canvas.ContextMenuDesignPoint != null, DesignerStandardCommands.SiblingPosition(state.Tree, selection.SelectedIds),
		DesignerStandardCommands.SharesOneParent(state.Tree, selection.SelectedIds),
		DesignerStandardCommands.SelectedHasChildren(state.Tree, selection.SelectedIds));

	/// <summary>Shows where an element dragged among ordered siblings lands. The lines that align it with its siblings go: they
	/// say nothing about its place.</summary>
	void FollowReorder(IReadOnlyList<(string Name, double DX, double DY)> moves)
	{
		if (state.Tree == null || moves.Count == 0 || DesignerStandardCommands.ParentOf(state.Tree, moves[0].Name)?.ChildOrder == null) return;
		canvas.SetSnapGuides(Array.Empty<(bool, double)>());
		if (moves.Count > 1) return;
		reordering = (reordering?.Element ?? elements.Take(moves[0].Name), canvas.DragPointer);
		PlanLanding();
	}

	/// <summary>Finds the landing place in the tree shown now; a new tree during a drag can have other bounds, or lack the
	/// element.</summary>
	void PlanLanding()
	{
		if (reordering is not { } drag) return;
		var plan = state.Tree != null && elements.Resolve(drag.Element) is { } id && DesignerStandardCommands.Flatten(state.Tree).FirstOrDefault(node => node.Id == id) is { } source
			? DesignerStandardCommands.PlanReorder(state.Tree, source, drag.Pointer.X, drag.Pointer.Y) : null;
		landing = plan == null ? null : (plan, state.Version);
		DrawIndicator(plan == null ? null : new[] { plan.X, plan.Y, plan.Width, plan.Height });
	}

	void EndReorder()
	{
		if (reordering == null) return;
		(reordering, landing) = (null, null);
		DrawIndicator(null);
	}

	/// <summary>A drag positions an element whose container lays it out absolutely; otherwise it reorders siblings.</summary>
	Task<bool> CommitCanvasDragAsync(ElementDragInfo drag)
	{
		var element = reordering?.Element ?? elements.Take(drag.Name);
		var shown = landing;
		EndReorder();
		var id = "";
		return OrRestoreAsync(EditAsync(async target => {
			id = IdOf(element);
			if (state.Tree == null || Flatten(state.Tree).FirstOrDefault(n => n.Id == id) is not { } source) return null;
			var parent = Flatten(state.Tree).FirstOrDefault(n => n.Children.Contains(source));
			if (parent != null && source.LayoutMode == DesignerLayoutMode.Absolute) {
				var resized = !NearlyEqual(drag.StartWidth, drag.EndWidth) || !NearlyEqual(drag.StartHeight, drag.EndHeight);
				return await target.SetBoundsAsync(state.Version, source.Id, drag.EndX - parent.X, drag.EndY - parent.Y,
					resized ? drag.EndWidth : -1, resized ? drag.EndHeight : -1);
			}
			// Only the place the line showed: without a line, or in another version of the document, the element stays.
			if (parent?.ChildOrder != null)
				return shown is { } place && place.Version == state.Version ? await target.ReorderAsync(state.Version, id, place.Plan.Delta) : null;
			return NodeAt(state.Tree, new Point(drag.EndX + drag.EndWidth / 2, drag.EndY + drag.EndHeight / 2), source) is { } over
				&& DesignerStandardCommands.ReorderDelta(state.Tree, source, over) is not 0 and var delta ? await target.ReorderAsync(state.Version, id, delta) : null;
		}, movesElements: true, select: () => SelectById(id)));
	}

	/// <summary>Puts the outline of a dragged element back when it did not move.</summary>
	async Task<bool> OrRestoreAsync(Task<bool> edit)
	{
		var made = await edit;
		if (!made && !disposed) canvasController.RestoreSelection(selection.SelectedIds);
		return made;
	}

	Task<bool> ReorderBetweenAsync(DesignerElementReference source, DesignerElementReference over)
		=> ReorderAsync(source, id => state.Tree != null && selection.Find(id) is { } from && selection.Find(IdOf(over)) is { } to
			? DesignerStandardCommands.ReorderDelta(state.Tree, from, to) : 0);

	void UpdateResizeHandles()
		=> canvas.ResizeHandlesEnabled = selection.PrimarySelectedNode?.LayoutMode == DesignerLayoutMode.Absolute;

	void Select(DesignerElementNode? node)
		=> selection.Select(node == null ? Array.Empty<DesignerElementNode>() : new[] { node }, DesignerSelectionOperation.Replace);

	/// <summary>Shows the status, the faults of the document and the message of the code-behind provider.</summary>
	void ShowDiagnostics()
	{
		diagnostic.Text = state.Accepted && !HasFrame && !state.RenderPending ? Status + " - the design host sent no frame for this document." : Status;
		if (state.Diagnostics.Count > 0)
			diagnostic.Text += Environment.NewLine + string.Join(Environment.NewLine, state.Diagnostics.Select(d => d.Message).Distinct());
		if (codeBehindNotice.Text != null) diagnostic.Text += Environment.NewLine + codeBehindNotice.Text;
	}

	/// <summary>Shows <see cref="state"/>. <paramref name="idsMoved"/>: see <see cref="DesignerElementTracker.Update"/>.</summary>
	void Rebuild(bool idsMoved = false)
	{
		elements.Update(state.Tree, idsMoved);
		ShowDiagnostics();
		MergeCodeBehindEvents();
		// A root the host marks not designable (GTK's <interface> holding several top-level objects) is only a wrapper:
		// the pads and the canvas show its children.
		pads.UpdateRoots(Roots());
		UpdateToolbox();
		UpdatePreviewInputs();
		if (!string.IsNullOrEmpty(state.DesignTheme) && !string.Equals(canvas.ThemeState, state.DesignTheme, StringComparison.OrdinalIgnoreCase))
			canvas.SetTheme(state.DesignTheme);
		if (state.Accepted && state.RenderPending) QueueRender();
		// The theme combo lists exactly the themes the host reports for this document; none hides it.
		var themes = state.DesignThemes ?? Array.Empty<string>();
		canvas.Capabilities = BaseCapabilities | (state.SupportsThemeSwitch && themes.Length > 0 ? DesignerCanvasCapabilities.Theme : DesignerCanvasCapabilities.None);
		if (canvas.Capabilities.HasFlag(DesignerCanvasCapabilities.Theme))
			canvas.SetDesignThemes(themes);
		// The host describes the window around its root only once it has rendered; keep the frame until then.
		if (!state.RenderPending) canvas.ApplyWindowChrome(state.WindowChrome);
		canvasController.ApplySnapshot(CanvasSnapshot());
		canvasController.RestoreSelection(selection.SelectedIds);
		PlanLanding();
	}

	IReadOnlyList<DesignerElementNode> Roots()
		=> state.Tree == null ? Array.Empty<DesignerElementNode>()
			: state.Tree.IsDesignable ? new[] { state.Tree } : state.Tree.Children;

	/// <summary>The root the frame shows, which is the one with bounds: a GTK file may put objects that are not widgets
	/// before its window.</summary>
	DesignerElementNode? DrawnRoot => Roots().FirstOrDefault(root => root.Width > 0 && root.Height > 0) ?? Roots().FirstOrDefault();

	/// <summary>Registers the toolbox the session offers: the handshake catalogue, or the document's own one. Each
	/// distinct catalogue is its own scope, since the shared Toolbox registers a scope once.</summary>
	void UpdateToolbox()
	{
		// A type the host maps to a shared concept goes in that concept's category (Containers, Inputs, ...); one it does
		// not map keeps the host's own group, which is how a framework-only widget family stays together.
		var items = ToolboxItems.Select(item => {
			var shared = mapper.IsEmpty ? DesignerToolboxCatalog.OtherCategory : DesignerToolboxCatalog.ResolveCategory(mapper, item.TypeName);
			if (shared == DesignerToolboxCatalog.OtherCategory) return item;
			return new DesignerToolboxItemInfo {
				Name = item.Name, DisplayName = item.DisplayName, Category = shared, Template = item.Template,
				XamlNamespace = item.XamlNamespace, TypeName = item.TypeName, Filters = item.Filters,
			};
		}).ToList();
		var key = descriptor.Id + "#" + string.Join("|", items.Select(i => i.TypeName + "@" + i.Category)).GetHashCode().ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
		if (key == toolboxScope) return;
		toolboxScope = key;
		tools.Register(key, items);
		tools.SetScopes(key);
	}

	/// <summary>Draws the frame of a state the host answered without one (RenderPending). An edit that lands meanwhile
	/// cancels the request; its own state asks again.</summary>
	void QueueRender()
	{
		if (host == null || renderUnsupported) return;
		renderCancellation?.Cancel();
		renderCancellation?.Dispose();
		renderCancellation = new CancellationTokenSource();
		_ = RenderAsync(host, state.Version, renderCancellation.Token);
	}

	async Task RenderAsync(ContributedDesignerHostClient renderingHost, long version, CancellationToken token)
	{
		try {
			var rendered = await renderingHost.RenderAsync(version, token).ConfigureAwait(true);
			if (token.IsCancellationRequested || disposed || host != renderingHost || state.Version != version || rendered.Version != version) return;
			rendered.RenderPending = false;
			state = rendered;
			applyingFrame = true;
			try { Rebuild(); } finally { applyingFrame = false; }
		} catch (OperationCanceledException) {
		} catch (StreamJsonRpc.RemoteMethodNotFoundException) {
			renderUnsupported = true;
		} catch (Exception exception) when (!token.IsCancellationRequested) {
			// A newer edit refuses this version as stale; any other failure is shown, and the next edit asks again.
			if (state.Version == version) diagnostic.Text = string.Format(DesignerText.Get("Designer.Surface.CannotDraw", "The design host could not draw this document: {0}"), exception.GetBaseException().Message);
		}
	}

	/// <summary>Watches the files the preview reads besides the document. A change redraws (or, for loaded code,
	/// restarts the host) after a short quiet period: builds replace an assembly as several delete/create/write events.</summary>
	void UpdatePreviewInputs()
	{
		var inputs = state.PreviewInputs ?? new List<DesignerPreviewInput>();
		var key = string.Join("|", inputs.Select(i => i.Path + (i.RestartsHost ? "!" : "")));
		if (key == previewInputsKey) return;
		previewInputsKey = key;
		foreach (var watcher in previewWatchers) watcher.Dispose();
		previewWatchers.Clear();
		var byPath = inputs.Where(i => !string.IsNullOrEmpty(i.Path))
			.GroupBy(i => Path.GetFullPath(i.Path), StringComparer.OrdinalIgnoreCase)
			.ToDictionary(g => g.Key, g => g.Any(i => i.RestartsHost), StringComparer.OrdinalIgnoreCase);
		foreach (var directory in byPath.Keys.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)) {
			if (!Directory.Exists(directory)) continue;
			try {
				var watcher = FileWatchers.Create(directory);
				watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
				void Changed(string path) { if (byPath.TryGetValue(Path.GetFullPath(path), out var restart)) SchedulePreviewRefresh(restart); }
				watcher.Changed += (_, e) => Changed(e.FullPath);
				watcher.Created += (_, e) => Changed(e.FullPath);
				watcher.Deleted += (_, e) => Changed(e.FullPath);
				watcher.Renamed += (_, e) => { Changed(e.FullPath); Changed(e.OldFullPath); };
				// An overflow or a stopped watcher may have hidden a change to any input in this directory:
				// refresh as if they all changed, then start it again.
				bool restartsHost = byPath.Any(p => string.Equals(Path.GetDirectoryName(p.Key), directory, StringComparison.OrdinalIgnoreCase) && p.Value);
				watcher.Error += (_, e) => {
					SchedulePreviewRefresh(restartsHost);
					FileSystemWatcherRecovery.Restart(watcher, e, $"Designer {descriptor.Id}");
				};
				watcher.EnableRaisingEvents = true;
				previewWatchers.Add(watcher);
			} catch (Exception exception) {
				AddInLog.Log.Warn($"Designer {descriptor.Id}: could not watch {directory}: {exception.Message}");
			}
		}
	}

	void SchedulePreviewRefresh(bool restartHost)
	{
		SD.MainThread.InvokeAsyncAndForget(() => {
			if (disposed) return;
			previewRestartPending |= restartHost;
			if (previewTimer == null) {
				previewTimer = new DispatcherTimer();
				previewTimer.Tick += (_, _) => _ = PreviewRefreshAsync();
			}
			previewTimer.Interval = previewRestartPending ? TimeSpan.FromSeconds(1) : TimeSpan.FromMilliseconds(180);
			previewTimer.Stop();
			previewTimer.Start();
		});
	}

	async Task PreviewRefreshAsync()
	{
		previewTimer?.Stop();
		if (disposed || host?.IsAlive != true) return;
		var restart = previewRestartPending;
		previewRestartPending = false;
		try {
			if (restart) await RestartHostAsync().ConfigureAwait(true);
			else QueueRender();
		} catch (Exception exception) {
			diagnostic.Text = string.Format(DesignerText.Get("Designer.Surface.CannotRefresh", "The design host could not refresh the preview: {0}"), exception.GetBaseException().Message);
		}
	}

	/// <summary>The session as the canvas shows it: the frame, and the tree with a path on every node, which the canvas's
	/// hit test answers with.</summary>
	DesignerSessionState CanvasSnapshot()
	{
		DesignerElementNode Copy(DesignerElementNode node, string path)
		{
			var copy = new DesignerElementNode {
				Id = node.Id, Name = node.Name, Type = node.Type, X = node.X, Y = node.Y, Width = node.Width, Height = node.Height,
				ZIndex = node.ZIndex, BaselineOffset = node.BaselineOffset, Path = path, IsDesignable = node.IsDesignable,
				IsVisible = node.IsVisible, LayoutMode = node.LayoutMode,
			};
			for (var index = 0; index < node.Children.Count; index++)
				copy.Children.Add(Copy(node.Children[index], path.Length == 0
					? index.ToString(System.Globalization.CultureInfo.InvariantCulture)
					: path + "," + index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
			return copy;
		}
		return new DesignerSessionState {
			Accepted = true, Version = state.Version, Render = HasFrame ? state.Render : null,
			Tree = DrawnRoot is { } root ? Copy(root, "") : null, WindowChrome = state.WindowChrome,
		};
	}

	static DesignerElementNode? NodeAt(DesignerElementNode root, Point point, DesignerElementNode? except = null)
		=> Flatten(root).Where(n => !ReferenceEquals(n, except) && n.Width > 0 && n.Height > 0
			&& point.X >= n.X && point.Y >= n.Y && point.X <= n.X + n.Width && point.Y <= n.Y + n.Height)
			.OrderBy(n => n.Width * n.Height).FirstOrDefault();

	static bool IsContainer(DesignerElementNode node) => node.HasContentCollection;

	DesignerElementNode? NearestContainer(DesignerElementNode node) => DesignerStandardCommands.NearestContainer(state.Tree, node, IsContainer);

	static IEnumerable<DesignerElementNode> Flatten(DesignerElementNode node) => DesignerStandardCommands.Flatten(node);

	static bool NearlyEqual(double left, double right) => Math.Abs(left - right) < .001;

	#endregion

	#region Document

	DesignerDocumentSnapshot Snapshot(string text, long version) => new() {
		Version = version,
		PrimaryFileName = PrimaryFile?.FileName.ToString() ?? "",
		DesignerFileName = designedFile.FileName.ToString(),
		Files = { new DesignerSourceFileSnapshot { FileName = designedFile.FileName.ToString(), Kind = descriptor.Id, Text = text } },
	};

	// The split layout hands the file between the source editor and this designer on every view switch. Re-opening
	// the host document for text it produced itself would reset its undo history, so only a real source change does.
	protected override void LoadInternal(OpenedFile file, Stream stream)
	{
		var data = new MemoryStream();
		stream.CopyTo(data);
		data.Position = 0;
		using var reader = new StreamReader(data, leaveOpen: true);
		var text = reader.ReadToEnd();
		if ((loading || host != null && host.IsAlive && state.Accepted) && string.Equals(text, loadedText, StringComparison.Ordinal))
			return;
		var keepsPlaces = !loading && loadedText != null && missingTextError == null && state.Accepted && DesignerElementTracker.KeepsPlaces(documentText, text);
		loadedText = documentText = text;
		missingTextError = null;
		loading = true;
		if (host == null) canvas.SetLoading(true, ResourceService.GetString("Designer.Status.StartingHost"));
		_ = LoadAsync(++loadGeneration, text, data.ToArray(), keepsPlaces);
	}

	/// <summary>Starts the host for the first text, and hands it the text. An error replaces the design as one in
	/// <see cref="LoadInternal"/> does.</summary>
	/// <param name="keepsPlaces">The elements have the ids that they have in the design shown now: an edit that waits for this load
	/// finds an element without a name again.</param>
	async Task LoadAsync(int generation, string text, byte[] data, bool keepsPlaces)
	{
		bool Stale() => disposed || generation != loadGeneration;
		try {
			await operations.Run(async () => {
				if (Stale()) return false;
				if (host == null) {
					var started = await ContributedDesignerHostClient.CreateAsync(descriptor.ResolveLaunch(designedFile.FileName), designedFile.FileName);
					if (disposed) { started.Dispose(); return false; }
					host = started;
					host.Recovered += HostRecovered;
					host.RecoveryFailed += HostRecoveryFailed;
					mapper.Update(host.ControlConcepts);
					AddInLog.Log.Info($"Designer {descriptor.Id}: host started (PID {host.ProcessId}, runtime {host.Runtime}) for {designedFile.FileName}");
					if (Stale()) return false;
				}
				var loaded = state.Accepted && host.IsAlive
					? await host.UpdateAsync(Snapshot(text, state.Version + 1))
					: await host.OpenAsync(Snapshot(text, 1));
				if (disposed) return false;
				// Also when a newer text is waiting: its update must follow this version.
				state = loaded;
				if (Stale()) return false;
				// The message was about the text before.
				codeBehindNotice.Clear();
				if (state.Accepted) await TakeTextAsync(host);
				if (Stale()) return false;
				// In this turn: an edit that waits for the next one must find the load finished.
				loading = false;
				Rebuild(idsMoved: !keepsPlaces);
				commands.Invalidate();
				_ = RefreshVerbsAsync();
				return true;
			});
		} catch (Exception exception) {
			if (Stale()) return;
			AddInLog.Log.Warn($"Designer {descriptor.Id}: could not load {designedFile.FileName}: {exception}");
			// The design does not show this text: the same text again is worth another try.
			loadedText = null;
			ReportLoadError(designedFile, exception, data);
		} finally {
			if (!Stale()) {
				loading = false;
				canvas.SetLoading(false);
			}
		}
	}

	protected override void SaveInternal(OpenedFile file, Stream stream)
	{
		// The save commands have waited already. Switching to the source view also comes here.
		if (operations.PendingEdits > 0) PendingEdits.Finish(new IViewContent[] { this });
		// Every edit brings this text up to date before it counts as done, so there is nothing to ask the host for.
		var text = missingTextError == null ? documentText
			: throw new InvalidOperationException("The designer does not have the text of the last change. " + missingTextError);
		using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
		writer.Write(text);
		writer.Flush();
		loadedText = text;
		// Signals may have changed in ways the provider has not seen (typed in the source pane); a save brings the code
		// behind in step whatever it cached.
		if (codeBehind == null || host?.IsAlive != true) return;
		// Waited for already, and reported.
		failedEdit = null;
		// As an edit, and waited for as one: a build that saves first must find the code behind in step.
		_ = operations.Run(async () => { if (!disposed) await NotifyCodeBehindAsync(DesignerCodeBehindChange.Saved); return true; }, isEdit: true);
		PendingEdits.Finish(new IViewContent[] { this });
	}

	void HostRecovered(object? sender, DesignerSessionState recovered)
	{
		// Recovery runs on the broker's worker thread while a command may be waiting on the UI thread.
		SD.MainThread.InvokeAsyncAndForget(() => {
			AddInLog.Log.Info($"Designer {descriptor.Id}: host recovered (new PID {host?.ProcessId})");
			if (disposed) return;
			state = recovered;
			// The new host was opened with the text of the last edit that the old one accepted.
			if (missingTextError != null && host?.RecoveryText is { } text) {
				documentText = text;
				missingTextError = null;
				SourcePane.ShowText(designedFile, this, text);
			}
			Rebuild();
			verbsUnsupported = false;
			_ = RefreshVerbsAsync();
		});
	}

	void HostRecoveryFailed(object? sender, Exception exception)
	{
		SD.MainThread.InvokeAsyncAndForget(() => diagnostic.Text = string.Format(DesignerText.Get("Designer.Host.CannotRestart", "The design host could not be restarted: {0}"), exception.GetBaseException().Message));
	}

	public override void Dispose()
	{
		disposed = true;
		previewTimer?.Stop();
		foreach (var watcher in previewWatchers) watcher.Dispose();
		previewWatchers.Clear();
		renderCancellation?.Cancel();
		renderCancellation?.Dispose();
		pads.Dispose();
		properties.Clear();
		if (host != null) {
			host.Recovered -= HostRecovered;
			host.RecoveryFailed -= HostRecoveryFailed;
			host.Dispose();
		}
		base.Dispose();
	}

	#endregion
}
