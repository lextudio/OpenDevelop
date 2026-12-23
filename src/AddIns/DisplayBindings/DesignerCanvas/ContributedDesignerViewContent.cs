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
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.SharpDevelop.WinForms;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

public sealed class ContributedDesignerViewContent : AbstractViewContentHandlingLoadErrors, IOutlineContentHost, IToolsHost, IHasPropertyContainer, IUndoHandler, IFilterableToolbox, IToolboxSourceDropHandler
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
	string loadedText = "";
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
	(string Type, double X, double Y)? dropPlanKey;
	long dropPlanRequest;
	readonly Border dropIndicator = new() {
		IsHitTestVisible = false, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(2),
		BorderBrush = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4)), Background = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD4)),
	};
	// Files the preview reads besides the document (DesignerSessionState.PreviewInputs).
	readonly List<FileSystemWatcher> previewWatchers = new();
	string previewInputsKey = "";
	DispatcherTimer? previewTimer;
	bool previewRestartPending;
	bool disposed;
	// The extension's code-behind provider (Designer.CodeBehind), its last message, and the handlers it added to the
	// tree on the last rebuild (cleared before the next merge, so an unbound handler disappears).
	readonly DesignerCodeBehindProvider? codeBehind;
	string? codeBehindNotice;
	readonly List<DesignerEventInfo> mergedEvents = new();
	long verbsRequest;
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
		TabPageText = descriptor.Title;
		try { codeBehind = descriptor.CreateCodeBehind(); }
		catch (Exception exception) { AddInLog.Log.Warn($"Designer {descriptor.Id}: no code-behind provider: {exception.Message}"); }
		mapper = new HostControlMapper(descriptor.Title);
		outline.IconMapper = mapper;
		tools = new DesignerToolboxScope(this, mapper);
		tools.ItemInvoked += (_, item) => Add(item);
		selection = new DesignerSelectionController(node => Adapter(node),
			nodes => new DesignerMultiPropertyAdapter(nodes.Select(node => (object)Adapter(node))));
		selection.SelectionChanged += (_, _) => { UpdateResizeHandles(); _ = RefreshVerbsAsync(); };
		commands.RegisterStandardAsync(() => host?.IsAlive == true && state.CanUndo, UndoCoreAsync,
			() => host?.IsAlive == true && state.CanRedo, RedoCoreAsync,
			() => selection.SelectedIds.Count > 0 && host?.IsAlive == true, DeleteSelectedCoreAsync);
		pads = new DesignerPadController(selection, outline.SetRoots, value => { if (!applyingFrame) properties.SelectedObject = value!; }, outline.SelectNodeById,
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
		outline.SelectionCommitted += (_, _) => pads.CommitOutlineSelection(outline.SelectedNode?.Id);
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, (_, _) => Undo(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Undo)));
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, (_, _) => Redo(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Redo)));
		grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, (_, _) => DeleteSelected(), (_, e) => e.CanExecute = commands.CanExecute(DesignerCommandNames.Delete)));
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
	public IReadOnlyList<string> SelectedIds => selection.SelectedIds;
	/// <summary>The row the Document Outline shows selected, or null.</summary>
	public string? OutlineSelectedId => outline.Snapshot().SelectedId;
	public IReadOnlyList<DesignerVerbInfo> Verbs => verbs;
	public IReadOnlyList<string> DesignThemes => state.SupportsThemeSwitch ? state.DesignThemes ?? Array.Empty<string>() : Array.Empty<string>();
	public long Version => state.Version;
	public string HostRuntime => host?.Runtime ?? "";
	public IReadOnlyList<DesignerToolboxItemInfo> ToolboxItems => (IReadOnlyList<DesignerToolboxItemInfo>?)state.Toolbox ?? host?.Toolbox ?? Array.Empty<DesignerToolboxItemInfo>();

	public bool SelectElement(string id) => SelectById(id);
	public bool SetElementProperty(string id, string name, string value) => SetProperty(id, name, value);
	public bool ResetElementProperty(string id, string name) => ResetProperty(id, name);

	public bool AddByType(string typeName)
		=> ToolboxItems.FirstOrDefault(item => item.TypeName == typeName || item.Name == typeName) is { } item && Add(item);

	/// <summary>Lists the selected element's verbs afresh, then runs the one with this text.</summary>
	public async Task<bool> InvokeVerbByTextAsync(string text)
	{
		await RefreshVerbsAsync().ConfigureAwait(true);
		var verb = verbs.FirstOrDefault(v => string.Equals(v.Text.Replace("&", ""), text, StringComparison.OrdinalIgnoreCase));
		return verb != null && InvokeVerb(VerbCommandPrefix + verb.Index.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	public bool RequestTheme(string theme)
		=> host != null && state.Accepted && Mutate(() => host.SetThemeAsync(state.Version, theme).GetAwaiter().GetResult(), edit: false);

	/// <summary>Replaces the host process of this designer's pool, as a crash would, and reopens its documents.</summary>
	public async Task<bool> RestartHostAsync()
	{
		if (host == null) return false;
		var recovered = await host.RestartPoolAsync().ConfigureAwait(true);
		state = recovered;
		Rebuild();
		await RefreshVerbsAsync().ConfigureAwait(true);
		return state.Accepted;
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
	public bool SelectElements(IEnumerable<string> ids) => SelectByIds(ids);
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

	public Task<bool> UndoAsync() => commands.ExecuteAsync(DesignerCommandNames.Undo);
	public Task<bool> RedoAsync() => commands.ExecuteAsync(DesignerCommandNames.Redo);
	public Task<bool> DeleteSelectedAsync() => commands.ExecuteAsync(DesignerCommandNames.Delete);

	/// <summary>Runs a context-menu edit command on the selection: copy, cut, paste, paste-here, duplicate or a move.
	/// The delete of a cut is only started, as from the menu: waiting for it here would block the dispatcher it completes on.</summary>
	public bool RunEditCommand(string command) => command switch {
		"copy" => CopySelection(),
		"cut" => CopySelection() && DeleteSelected(),
		"paste" => PasteIntoSelection(),
		"paste-here" => PasteHere(),
		"duplicate" => DuplicateSelection(),
		_ when DesignerStandardCommands.IsMoveCommand(command) => MoveSelected(command),
		_ => false,
	};

	public bool ReorderSelection(int delta) => ReorderSelected(delta);

	/// <summary>Moves an absolutely laid out element (a Canvas child, say) by design units, through the same bounds edit a
	/// committed pointer drag makes.</summary>
	public bool MoveElement(string id, double dx, double dy)
		=> AbsoluteElement(id) is { } node && double.IsFinite(dx) && double.IsFinite(dy)
			&& CommitCanvasDrag(Drag(node, node.X + dx, node.Y + dy, node.Width, node.Height));

	/// <summary>An arrow key moves the selected elements where their containers lay them out absolutely. If a container
	/// decides the position of one of them, none moves.</summary>
	bool NudgeSelected(double dx, double dy) => MoveElements(selection.SelectedIds, dx, dy);

	/// <summary>Moves absolutely laid out elements by the same distance, as one undo step. An element inside another one of
	/// the list moves with it.</summary>
	bool MoveElements(IReadOnlyList<string> ids, double dx, double dy)
	{
		if (state.Tree == null || host == null || !double.IsFinite(dx) || !double.IsFinite(dy)) return false;
		var moves = new List<(DesignerElementNode Node, DesignerElementNode Parent)>();
		if (!Collect(state.Tree, null) || moves.Count == 0) return false;
		if (moves.Count == 1) return MoveElement(moves[0].Node.Id, dx, dy);
		var edits = moves.Select(move => new DesignerBoundsEdit {
			ElementId = move.Node.Id, X = move.Node.X + dx - move.Parent.X, Y = move.Node.Y + dy - move.Parent.Y, Width = -1, Height = -1,
		}).ToArray();
		return Mutate(() => host.SetBoundsBatchAsync(state.Version, edits).GetAwaiter().GetResult()
			?? throw new NotSupportedException("This designer cannot move several elements at once."));

		bool Collect(DesignerElementNode node, DesignerElementNode? parent)
		{
			if (!ids.Contains(node.Id)) return node.Children.All(child => Collect(child, node));
			if (parent == null || node.LayoutMode != DesignerLayoutMode.Absolute) return false;
			moves.Add((node, parent));
			return true;
		}
	}

	/// <summary>Resizes an absolutely laid out element, through the same bounds edit a committed resize makes.</summary>
	public bool ResizeElement(string id, double width, double height)
		=> AbsoluteElement(id) is { } node && double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0
			&& CommitCanvasDrag(Drag(node, node.X, node.Y, width, height));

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
	public bool ReorderTo(string sourceId, string targetId)
	{
		if (state.Tree == null || FindById(sourceId) is not { } source || FindById(targetId) is not { } target) return false;
		var delta = DesignerStandardCommands.ReorderDelta(state.Tree, source, target);
		if (delta == 0) return false;
		Select(source);
		return ReorderSelected(delta);
	}

	public IReadOnlyList<(string Header, string Command, bool Enabled)> DescribeContextCommands() => canvas.DescribeContextCommands();
	public DesignerSurfaceGeometry SurfaceGeometry() => canvasController.SurfaceGeometry();

	/// <summary>Selects the element under a design point.</summary>
	public bool HitTest(double x, double y)
		=> state.Tree != null && NodeAt(state.Tree, new Point(x, y)) is { } hit && SelectById(hit.Id);

	/// <summary>A rendered element's bounds in screen coordinates (null when it has none, or nothing is rendered).</summary>
	public Rect? ScreenBoundsOf(string id)
	{
		if (FindById(id) is not { Width: > 0, Height: > 0 } node || !canvas.HasRender) return null;
		return new Rect(canvas.SurfacePointToScreen(node.X, node.Y), canvas.SurfacePointToScreen(node.X + node.Width, node.Y + node.Height));
	}

	/// <summary>The host's plan for dropping <paramref name="typeName"/> at a design point, as dragging over it asks.</summary>
	public DesignerDropTarget? PlanDropAt(string typeName, double x, double y)
		=> host == null || !state.Accepted ? null : host.PlanDropAsync(state.Version, typeName, x, y).GetAwaiter().GetResult();

	/// <summary>Drops a toolbox item at a design point through the planned insertion a real drop performs.</summary>
	public bool DropAt(string typeName, double x, double y)
	{
		if (ToolboxItems.FirstOrDefault(item => item.TypeName == typeName) is not { } item) return false;
		var plan = PlanDropAt(typeName, x, y);
		if (plan != null && !string.IsNullOrEmpty(plan.ContainerId)) return AddTo(plan.ContainerId, item, x, y, plan);
		if (state.Tree != null && NodeAt(state.Tree, new Point(x, y)) is { } over) Select(over);
		return Add(item);
	}

	/// <summary>Binds (or clears) an event of an element through the same path as the Events pad.</summary>
	public bool SetElementEvent(string id, string eventName, string handler) => SetEvent(id, eventName, handler);

	/// <summary>Reads something from the host with one of its own methods; the session and document ids are added.</summary>
	public T? QueryHost<T>(string method, IReadOnlyDictionary<string, object?> arguments)
		=> host == null ? default : host.InvokeHostAsync<T>(method, arguments).GetAwaiter().GetResult();

	/// <summary>Edits the document with one of the host's own methods, which takes <c>baseVersion</c> (added here) and
	/// answers a session state: an accepted edit is one undo step, like any other. An element the host reports created
	/// is selected.</summary>
	public bool MutateHost(string method, IReadOnlyDictionary<string, object?> arguments)
	{
		if (host == null) return false;
		var withVersion = new Dictionary<string, object?>(arguments) { ["baseVersion"] = state.Version };
		if (!Mutate(() => host.InvokeHostAsync<DesignerSessionState>(method, withVersion).GetAwaiter().GetResult())) return false;
		if (state.CreatedElementId is { } created) SelectById(created);
		return true;
	}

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

	public void Undo() => _ = ExecuteStandardCommandAsync(DesignerCommandNames.Undo);
	public void Redo() => _ = ExecuteStandardCommandAsync(DesignerCommandNames.Redo);
	public bool DeleteSelected()
	{
		var accepted = commands.CanExecute(DesignerCommandNames.Delete);
		if (accepted) _ = ExecuteStandardCommandAsync(DesignerCommandNames.Delete);
		return accepted;
	}

	#region Editing

	public bool Add(DesignerToolboxItemInfo item)
	{
		if (host == null || state.Tree == null) return false;
		var parent = (selected != null ? NearestContainer(selected) : null) ?? Flatten(state.Tree).FirstOrDefault(IsContainer) ?? state.Tree;
		var before = Flatten(state.Tree).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
		return AddTo(parent.Id, item, -1, -1, null, before);
	}

	/// <summary>Adds <paramref name="item"/> to <paramref name="parentId"/>; a drop passes its design point and the
	/// host's plan for it, a toolbox click passes (-1, -1) to append.</summary>
	bool AddTo(string parentId, DesignerToolboxItemInfo item, double x, double y, DesignerDropTarget? target, HashSet<string>? before = null)
	{
		if (host == null || state.Tree == null) return false;
		before ??= Flatten(state.Tree).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
		if (!Mutate(() => host.AddElementAsync(state.Version, parentId, item, "", x, y, target).GetAwaiter().GetResult())) return false;
		var added = state.CreatedElementId is { } created ? selection.Find(created) : null;
		added ??= state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(n => !before.Contains(n.Id));
		if (added != null) Select(added);
		return added != null;
	}

	ContributedDesignerPropertyAdapter Adapter(DesignerElementNode node) => new(node,
		(name, value) => SetProperty(node.Id, name, value),
		(name, handler) => SetEvent(node.Id, name, handler),
		name => ResetProperty(node.Id, name),
		(name, items) => host != null && Mutate(() => host.SetItemsAsync(state.Version, node.Id, items, name).GetAwaiter().GetResult()) && selection.Find(node.Id) != null,
		handler => NotifyCodeBehind(DesignerCodeBehindChange.EventBound, handler),
		name => host?.ListSuggestionsAsync(node.Id, name) ?? Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>()));

	/// <summary>Sets a property; "$id" is the element's identity (a rename), so the renamed element stays selected.</summary>
	bool SetProperty(string id, string name, string value)
	{
		if (host == null || !Mutate(() => host.SetPropertyAsync(state.Version, id, name, value).GetAwaiter().GetResult())) return false;
		return name == "$id" ? SelectById(value) : selection.Find(id) != null;
	}

	bool ResetProperty(string id, string name)
		=> host != null && Mutate(() => host.ResetPropertyAsync(state.Version, id, name).GetAwaiter().GetResult()) && selection.Find(id) != null;

	/// <summary>Binds (or, with an empty handler, clears) an event. A code-behind provider may bind it itself; otherwise
	/// the host writes it into the document and the provider then brings the handler code in step.</summary>
	bool SetEvent(string id, string name, string handler)
	{
		if (host == null) return false;
		if (codeBehind != null && selection.Find(id) is { } element) {
			bool handled;
			try { handled = codeBehind.TryBindEvent(NewCodeBehindContext(null), element, name, handler); }
			catch (Exception exception) { diagnostic.Text = exception.GetBaseException().Message; return false; }
			if (handled) { Rebuild(); return true; }
		}
		var bound = string.IsNullOrEmpty(handler) ? null : handler;
		return Mutate(() => host.SetEventAsync(state.Version, id, name, handler).GetAwaiter().GetResult(), boundHandler: bound) && selection.Find(id) != null;
	}

	CodeBehindContext NewCodeBehindContext(string? boundHandler) => new(this, boundHandler);

	// The host's text for the current version, asked once per version: every rebuild reads it for the provider.
	(long Version, string Text)? currentText;

	string CurrentText()
	{
		if (host == null) return loadedText;
		if (currentText is { } cached && cached.Version == state.Version) return cached.Text;
		var text = host.CurrentTextOrRecovery(state.Version, loadedText);
		currentText = (state.Version, text);
		return text;
	}

	/// <summary>Runs the provider after a change; a failure is reported, never thrown into the edit that caused it.</summary>
	void NotifyCodeBehind(DesignerCodeBehindChange change, string? boundHandler = null)
	{
		if (codeBehind == null || host?.IsAlive != true) return;
		var context = NewCodeBehindContext(boundHandler);
		try { codeBehind.DocumentChanged(context, change); }
		catch (Exception exception) {
			AddInLog.Log.Warn($"Designer {descriptor.Id}: code-behind update failed: {exception}");
			context.Report("The code behind could not be updated: " + exception.GetBaseException().Message);
		}
		if (context.Reported) diagnostic.Text = Status + Environment.NewLine + codeBehindNotice;
	}

	/// <summary>Copies the handlers the provider binds outside the document into the tree the pads show.</summary>
	void MergeCodeBehindEvents()
	{
		foreach (var merged in mergedEvents) merged.Handler = "";
		mergedEvents.Clear();
		if (codeBehind == null || state.Tree == null || host?.IsAlive != true) return;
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
		string? text;

		public CodeBehindContext(ContributedDesignerViewContent view, string? boundHandler)
		{
			this.view = view;
			BoundHandler = boundHandler;
		}

		public bool Reported { get; private set; }
		public override string FileName => view.designedFile.FileName.ToString();
		public override string Text => text ??= view.CurrentText();
		public override string? BoundHandler { get; }

		public override T InvokeHost<T>(string method, IReadOnlyDictionary<string, object?> arguments)
			=> (view.host ?? throw new InvalidOperationException("The design host is not running.")).InvokeHostAsync<T>(method, arguments).GetAwaiter().GetResult();

		public override void Report(string message)
		{
			view.codeBehindNotice = message;
			Reported = true;
		}

		public override void OpenFile(string fileName, int line)
		{
			var opened = SD.FileService.OpenFile(ICSharpCode.Core.FileName.Create(fileName));
			(opened?.GetService(typeof(ICSharpCode.SharpDevelop.Editor.ITextEditor)) as ICSharpCode.SharpDevelop.Editor.ITextEditor)?.JumpTo(Math.Max(1, line), 1);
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

	bool CopySelection()
	{
		if (host == null || selection.SelectedIds.Count == 0) return false;
		var copied = host.CopyElementsAsync(state.Version, selection.SelectedIds.ToArray()).GetAwaiter().GetResult();
		if (!copied.Accepted) { diagnostic.Text = copied.Error; return false; }
		clipboardSnippets = copied.Snippets.ToArray();
		clipboardText = string.Join(Environment.NewLine, clipboardSnippets);
		clipboardType = selection.Flatten().FirstOrDefault(node => node.Id == selection.SelectedIds.First())?.Type;
		try { Clipboard.SetText(clipboardText); } catch (Exception) { /* the designer's own copy still pastes */ }
		return true;
	}

	static string[] ClipboardSnippets()
	{
		string? text = null;
		try { text = Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch (Exception) { }
		if (text == null || text == clipboardText) return clipboardSnippets;
		return text.Length > 0 ? new[] { text } : Array.Empty<string>();
	}

	bool PasteIntoSelection()
	{
		var target = selection.SelectedIds.FirstOrDefault() ?? state.Tree?.Id;
		return target != null && Paste(target, ClipboardSnippets(), null);
	}

	bool PasteHere() => canvas.ContextMenuDesignPoint is { } point && PasteHereAt(point.X, point.Y);

	/// <summary>Paste Here at a design point: where the host would put a dropped element of the copied type, else into
	/// the element under the point.</summary>
	public bool PasteHereAt(double x, double y)
	{
		if (state.Tree == null || ClipboardSnippets() is not { Length: > 0 } snippets) return false;
		if (PlanPasteAt(snippets, x, y) is { } planned) return Paste(planned.TargetId, snippets, planned.AfterId);
		var over = NodeAt(state.Tree, new Point(x, y));
		return Paste(over?.Id ?? state.Tree.Id, snippets, null);
	}

	/// <summary>Pass as a paste's <c>afterId</c> to insert before the container's first child (the GTK and MewUI
	/// hosts take it; a host that does not know it finds no such child and appends).</summary>
	public const string PasteFirst = "$first";

	/// <summary>Where Paste Here puts the designer's own copy: the container and slot the host would give a dropped
	/// element of the copied type at that point, as the paste's target and the sibling to follow. Null when the clipboard
	/// holds other text, the host plans no drops, or the plan has no index (the paste then targets the element under
	/// the point and appends, as before).</summary>
	(string TargetId, string AfterId)? PlanPasteAt(string[] snippets, double x, double y)
	{
		if (clipboardType == null || !ReferenceEquals(snippets, clipboardSnippets) || state.Tree == null) return null;
		var plan = PlanDropAt(clipboardType, x, y);
		if (plan?.Index is not { } index || string.IsNullOrEmpty(plan.ContainerId)) return null;
		var container = Flatten(state.Tree).FirstOrDefault(node => node.Id == plan.ContainerId);
		return container == null ? null : PasteSlot(container, index);
	}

	/// <summary>The paste arguments for inserting at <paramref name="index"/> among a container's children.</summary>
	public static (string TargetId, string AfterId) PasteSlot(DesignerElementNode container, int index)
		=> index <= 0 || container.Children.Count == 0 ? (container.Id, PasteFirst)
			: (container.Id, container.Children[Math.Min(index, container.Children.Count) - 1].Id);

	bool Paste(string targetId, string[] snippets, string? afterId)
	{
		if (host == null || snippets.Length == 0) return false;
		try {
			if (!Mutate(() => host.PasteElementsAsync(state.Version, targetId, snippets, afterId).GetAwaiter().GetResult())) return false;
		} catch (Exception ex) { diagnostic.Text = ex.GetBaseException().Message; return false; }
		if (state.CreatedElementIds.Count > 0) SelectByIds(state.CreatedElementIds);
		return true;
	}

	/// <summary>Copies the selection and pastes it right after itself in the same container, without touching the
	/// clipboard.</summary>
	public bool DuplicateSelection()
	{
		if (host == null || selection.SelectedIds.Count == 0 || state.Tree == null) return false;
		var ids = selection.SelectedIds.ToArray();
		DesignerElementNode? ParentOf(string id) => Flatten(state.Tree).FirstOrDefault(node => node.Children.Any(child => child.Id == id));
		var parent = ParentOf(ids[^1]);
		// A duplicate is a sibling: a selection spanning containers has no single place to go.
		if (parent == null || ids.Any(id => ParentOf(id) != parent)) { diagnostic.Text = "Duplicate needs elements that share one container."; return false; }
		var copied = host.CopyElementsAsync(state.Version, ids).GetAwaiter().GetResult();
		if (!copied.Accepted) { diagnostic.Text = copied.Error; return false; }
		return Paste(parent.Id, copied.Snippets.ToArray(), ids[^1]);
	}

	bool MoveSelected(string command)
	{
		if (DesignerStandardCommands.SiblingPosition(state.Tree, selection.SelectedIds) is not { } position) return false;
		var delta = DesignerStandardCommands.MoveDelta(command, position.Index, position.Count);
		if (delta == 0) return false;
		try { return ReorderSelected(delta); }
		catch (Exception ex) { diagnostic.Text = ex.GetBaseException().Message; return false; }
	}

	bool ReorderSelected(int delta)
	{
		if (selected == null || host == null) return false;
		var id = selected.Id;
		return Mutate(() => host.ReorderAsync(state.Version, id, delta).GetAwaiter().GetResult()) && SelectById(id);
	}

	bool RenameSelected(string newName)
	{
		if (selected == null || host == null) return false;
		var oldId = selected.Id;
		return Mutate(() => host.RenameAsync(state.Version, oldId, newName).GetAwaiter().GetResult()) && SelectById(newName);
	}

	void RequestRename()
	{
		if (selected == null) return;
		var newName = SD.MessageService.ShowInputBox("Rename", "Enter a new element name:", selected.Name ?? selected.Id)?.Trim();
		if (!string.IsNullOrEmpty(newName) && !string.Equals(newName, selected.Name ?? selected.Id, StringComparison.Ordinal) && !RenameSelected(newName))
			SD.MessageService.ShowError(state.Error);
	}

	async Task<bool> UndoCoreAsync() => await MutateAsync(() => host!.UndoAsync(state.Version)).ConfigureAwait(true);
	async Task<bool> RedoCoreAsync() => await MutateAsync(() => host!.RedoAsync(state.Version)).ConfigureAwait(true);

	async Task<bool> DeleteSelectedCoreAsync()
	{
		if (selection.SelectedIds.Count == 0 || host == null) return false;
		var ids = selection.SelectedIds.ToArray();
		return await MutateAsync(() => host.DeleteElementsAsync(state.Version, ids)).ConfigureAwait(true);
	}

	async Task ExecuteStandardCommandAsync(string name)
	{
		try { await commands.ExecuteAsync(name).ConfigureAwait(true); }
		catch (Exception exception) { diagnostic.Text = exception.GetBaseException().Message; commands.Invalidate(); }
	}

	/// <summary>Makes this the view that saves the file. In a split document the source pane may have been activated last;
	/// it would then save its own text and drop the designer's edit without a word. False when the edit cannot go ahead:
	/// the source had changes, which the designer has only now taken over, or the window cannot activate this view.</summary>
	bool TakeOverFile()
	{
		if (designedFile.CurrentView is not { } current || current == this) return true;
		var version = state.Version;
		if (WorkbenchWindow is { } window) window.SwitchView(window.ViewContents.IndexOf(this));
		if (designedFile.CurrentView == this && state.Version == version) return true;
		diagnostic.Text = designedFile.CurrentView == this
			? "The designer has taken over changes from the source. Please repeat the edit."
			: "The source view is the active one. Activate the designer before editing in it.";
		commands.Invalidate();
		return false;
	}

	bool Mutate(Func<DesignerSessionState> action, bool edit = true, string? boundHandler = null)
	{
		// Property and canvas callbacks are synchronous. Do not block the dispatcher on a history RPC; reject the
		// overlapping edit and keep the accepted state.
		if (commands.IsExecuting) { diagnostic.Text = "A designer command is still running."; return false; }
		if (edit && !TakeOverFile()) return false;
		DesignerSessionState result;
		try { result = action(); }
		catch (Exception ex) { diagnostic.Text = ex.GetBaseException().Message; commands.Invalidate(); return false; }
		return Accept(result, state.Version, edit, boundHandler);
	}

	async Task<bool> MutateAsync(Func<Task<DesignerSessionState>> action)
	{
		if (!TakeOverFile()) return false;
		var baseVersion = state.Version;
		var result = await action().ConfigureAwait(true);
		// The local state moved while the call was in flight: adopt the host's state only when it is ahead.
		if (state.Version != baseVersion && !(result.Accepted && result.Version > state.Version)) { commands.Invalidate(); return false; }
		return Accept(result, baseVersion);
	}

	bool Accept(DesignerSessionState result, long baseVersion, bool edit = true, string? boundHandler = null)
	{
		// A refused edit leaves the document as it was (same version, not accepted, with the reason): show the reason
		// and keep the last good state.
		if (!result.Accepted && state.Accepted && result.Version == baseVersion) { diagnostic.Text = result.Error; commands.Invalidate(); return false; }
		state = result;
		if (state.Accepted && edit) {
			designedFile.MakeDirty();
			// A new edit starts a new message: the provider reports again if it still applies.
			codeBehindNotice = null;
			NotifyCodeBehind(boundHandler != null ? DesignerCodeBehindChange.EventBound : DesignerCodeBehindChange.Edited, boundHandler);
		}
		Rebuild();
		commands.Invalidate();
		_ = RefreshVerbsAsync();
		return state.Accepted;
	}

	#endregion

	#region Canvas

	void ConfigureCanvas()
	{
		canvas.Capabilities = BaseCapabilities;
		canvas.ResizeHandlesEnabled = false;
		UpdateContextCommands();
		canvas.ContextCommandCanExecute = command => command.StartsWith(VerbCommandPrefix, StringComparison.Ordinal)
			? VerbFor(command) is { Enabled: true } && host?.IsAlive == true && !commands.IsExecuting
			: DesignerStandardCommands.CanExecute(command, CommandContext(), Array.Empty<string>(), _ => false);
		// A theme preview is not an edit: the host re-renders, the document text stays as it is.
		canvas.DesignThemeRequested += (_, theme) => {
			if (host != null && state.Accepted)
				Mutate(() => host.SetThemeAsync(state.Version, theme).GetAwaiter().GetResult(), edit: false);
		};
		canvasController.ClearsSelectionOnEmptyClick = true;
		canvasController.SelectionChanged += (_, ids) => { if (!ids.SequenceEqual(selection.SelectedIds)) pads.CommitSelection(ids); };
		canvasController.ElementPicked += (_, id) => { if (!selection.SelectedIds.Contains(id)) SelectById(id); };
		canvasController.ElementDragCommitted += (_, drag) => CommitCanvasDrag(drag);
		canvasController.ElementGroupDragCommitted += (_, moves) => {
			// Every element of a group drag moves by the same distance.
			if (moves.Count == 0 || !MoveElements(moves.Select(move => move.Name).ToArray(), moves[0].DX, moves[0].DY))
				canvasController.RestoreSelection(selection.SelectedIds);
		};
		canvasController.ContextCommandRequested += (_, command) => {
			switch (command.Command) {
				case "delete": DeleteSelected(); break;
				case "copy": CopySelection(); break;
				case "cut": if (CopySelection()) DeleteSelected(); break;
				case "paste": PasteIntoSelection(); break;
				case "paste-here": PasteHere(); break;
				case "duplicate": DuplicateSelection(); break;
				case var move when DesignerStandardCommands.IsMoveCommand(move): MoveSelected(move); break;
				case var verb when verb.StartsWith(VerbCommandPrefix, StringComparison.Ordinal): InvokeVerb(verb); break;
			}
		};
		canvas.RenameRequested += (_, _) => RequestRename();
		canvasController.NudgeRequested += (_, delta) => NudgeSelected(delta.DX, delta.DY);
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
			var plan = dropPlan;
			ShowDropIndicator(null);
			if (ToolboxItemFor(e.Data) is not { } item) return;
			var design = canvas.ToDesignPoint(e.GetPosition(canvas));
			// The container and position the indicator showed; the host re-plans from its own measured bounds.
			if (plan != null && !string.IsNullOrEmpty(plan.ContainerId) && dropPlanKey is { } key && key.Type == item.TypeName)
				AddTo(plan.ContainerId, item, design.X, design.Y, plan);
			// No answer yet for this drag (the drop came before the host answered a DragOver): plan the drop point
			// now rather than adding to the first container, which may be one that takes no more children (a
			// GTK window holds a single child).
			else
				DropAt(item.TypeName, design.X, design.Y);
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
	async Task RefreshVerbsAsync()
	{
		var request = ++verbsRequest;
		var ids = selection.SelectedIds.ToArray();
		var found = Array.Empty<DesignerVerbInfo>();
		if (ids.Length > 0 && host?.IsAlive == true && !verbsUnsupported && state.Accepted) {
			try {
				var listed = await host.ListVerbsAsync(state.Version, ids).ConfigureAwait(true);
				if (listed == null) verbsUnsupported = true;
				else if (listed.Accepted) found = listed.Items.Where(verb => verb.Visible && !string.IsNullOrEmpty(verb.Text)).ToArray();
			} catch (Exception exception) {
				AddInLog.Log.Debug($"Designer {descriptor.Id}: list-verbs failed: {exception.GetBaseException().Message}");
			}
		}
		if (request != verbsRequest) return;
		var changed = found.Length > 0 || verbs.Length > 0;
		verbs = found;
		verbsElementIds = ids;
		if (changed) UpdateContextCommands();
	}

	DesignerVerbInfo? VerbFor(string command)
		=> int.TryParse(command.AsSpan(VerbCommandPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index)
			? verbs.FirstOrDefault(verb => verb.Index == index) : null;

	bool InvokeVerb(string command)
	{
		if (host == null || verbsElementIds.Length == 0 || VerbFor(command) is not { Enabled: true } verb) return false;
		string? argument = null;
		if (verb.Input is { } input) {
			argument = input.Multiline ? AskForBlock(input) : SD.MessageService.ShowInputBox(input.Title, input.Prompt, input.Default);
			if (argument == null) return false;
		}
		var ids = verbsElementIds;
		if (!Mutate(() => host.InvokeVerbAsync(state.Version, ids, verb.Index, argument).GetAwaiter().GetResult())) {
			if (verb.Input != null) SD.MessageService.ShowError(state.Accepted ? diagnostic.Text : state.Error);
			return false;
		}
		// A verb that created something (a wrapper, an action button) selects it; otherwise the selection stays.
		if (state.CreatedElementIds.Count > 0) SelectByIds(state.CreatedElementIds);
		else if (state.CreatedElementId is { } created) SelectById(created);
		else SelectByIds(ids.Where(id => selection.Find(id) != null));
		return true;
	}

	/// <summary>A plain multi-line editor for a verb that edits a block of text, until verbs can bring their own dialog.</summary>
	static string? AskForBlock(DesignerVerbInput input)
	{
		var window = new Window {
			Title = input.Title, Width = 760, Height = 520,
			WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Application.Current?.MainWindow,
		};
		var text = new TextBox {
			Text = input.Default, AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Menlo, Consolas, monospace"),
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap,
		};
		var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 6, 6, 0) };
		var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 6, 0, 0) };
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
		DesignerDropTarget? plan = null;
		try { plan = await host.PlanDropAsync(state.Version, typeName, x, y).ConfigureAwait(true); }
		catch (Exception exception) { AddInLog.Log.Debug($"Designer {descriptor.Id}: plan-drop failed: {exception.GetBaseException().Message}"); }
		if (request == dropPlanRequest && dropPlanKey != null) ShowDropIndicator(plan);
	}

	void ShowDropIndicator(DesignerDropTarget? plan)
	{
		dropPlan = plan;
		if (plan == null) { dropPlanKey = null; dropPlanRequest++; }
		if (!canvas.ExtensionLayer.Children.Contains(dropIndicator)) canvas.ExtensionLayer.Children.Add(dropIndicator);
		if (plan?.Indicator is not { Length: 4 } rect) { dropIndicator.Visibility = Visibility.Collapsed; return; }
		var origin = canvas.DesignToContentPoint(rect[0], rect[1]);
		Canvas.SetLeft(dropIndicator, origin.X);
		Canvas.SetTop(dropIndicator, origin.Y);
		dropIndicator.Width = Math.Max(2, rect[2] * canvas.ViewportScale);
		dropIndicator.Height = Math.Max(2, rect[3] * canvas.ViewportScale);
		dropIndicator.Visibility = Visibility.Visible;
	}

	bool IToolboxSourceDropHandler.CanAcceptToolboxDrop(IDataObject data) => ToolboxItemFor(data) != null;

	ToolboxSourceEdit? IToolboxSourceDropHandler.PlanToolboxDrop(IDataObject data, string sourceText, int offset)
	{
		if (host?.IsAlive != true || ToolboxItemFor(data) is not { } item) return null;
		try {
			return host.PlanSourceDropAsync(sourceText, offset, item.TypeName).GetAwaiter().GetResult() is { } edited
				? ToolboxSourceEdit.FromDifference(sourceText, edited) : null;
		} catch (Exception exception) {
			AddInLog.Log.Debug($"Designer {descriptor.Id}: plan-source-drop failed: {exception.GetBaseException().Message}");
			return null;
		}
	}

	DesignerStandardCommands.Context CommandContext() => new(host?.IsAlive == true, selection.SelectedIds.Count, ClipboardSnippets().Length > 0,
		canvas.ContextMenuDesignPoint != null, DesignerStandardCommands.SiblingPosition(state.Tree, selection.SelectedIds),
		DesignerStandardCommands.SharesOneParent(state.Tree, selection.SelectedIds),
		DesignerStandardCommands.SelectedHasChildren(state.Tree, selection.SelectedIds));

	/// <summary>A drag positions an element whose container lays it out absolutely; otherwise it reorders siblings.</summary>
	bool CommitCanvasDrag(ElementDragInfo drag)
	{
		var source = state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(n => n.Id == drag.Name);
		var parent = source == null || state.Tree == null ? null : Flatten(state.Tree).FirstOrDefault(n => n.Children.Contains(source));
		if (source != null && parent != null && host != null && source.LayoutMode == DesignerLayoutMode.Absolute) {
			var resized = !NearlyEqual(drag.StartWidth, drag.EndWidth) || !NearlyEqual(drag.StartHeight, drag.EndHeight);
			var changed = Mutate(() => host.SetBoundsAsync(state.Version, source.Id, drag.EndX - parent.X, drag.EndY - parent.Y,
				resized ? drag.EndWidth : -1, resized ? drag.EndHeight : -1).GetAwaiter().GetResult());
			if (!changed) canvasController.RestoreSelection(selection.SelectedIds);
			return changed;
		}
		var over = state.Tree == null ? null : NodeAt(state.Tree, new Point(drag.EndX + drag.EndWidth / 2, drag.EndY + drag.EndHeight / 2), source);
		var reordered = state.Tree != null && source != null && over != null && ReorderBetween(state.Tree, source, over);
		if (!reordered) canvasController.RestoreSelection(selection.SelectedIds);
		return reordered;
	}

	bool ReorderBetween(DesignerElementNode root, DesignerElementNode source, DesignerElementNode target)
	{
		var delta = DesignerStandardCommands.ReorderDelta(root, source, target);
		if (delta == 0) return false;
		Select(source);
		return ReorderSelected(delta);
	}

	void UpdateResizeHandles()
		=> canvas.ResizeHandlesEnabled = selection.PrimarySelectedNode?.LayoutMode == DesignerLayoutMode.Absolute;

	void Select(DesignerElementNode? node)
		=> selection.Select(node == null ? Array.Empty<DesignerElementNode>() : new[] { node }, DesignerSelectionOperation.Replace);

	void Rebuild()
	{
		diagnostic.Text = state.Accepted && !HasFrame && !state.RenderPending ? Status + " - the design host sent no frame for this document." : Status;
		if (state.Diagnostics.Count > 0)
			diagnostic.Text += Environment.NewLine + string.Join(Environment.NewLine, state.Diagnostics.Select(d => d.Message).Distinct());
		// A root the host marks not designable (GTK's <interface> holding several top-level objects) is only a wrapper:
		// the pads and the canvas show its children.
		if (codeBehindNotice != null) diagnostic.Text += Environment.NewLine + codeBehindNotice;
		MergeCodeBehindEvents();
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
			if (state.Version == version) diagnostic.Text = "The design host could not draw this document: " + exception.GetBaseException().Message;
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
				var watcher = new FileSystemWatcher(directory, "*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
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
			diagnostic.Text = "The design host could not refresh the preview: " + exception.GetBaseException().Message;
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
		using var reader = new StreamReader(stream, leaveOpen: true);
		var text = reader.ReadToEnd();
		if (host != null && host.IsAlive && state.Accepted && string.Equals(text, loadedText, StringComparison.Ordinal))
			return;
		loadedText = text;
		if (host == null) {
			host = ContributedDesignerHostClient.CreateAsync(descriptor.ResolveLaunch(designedFile.FileName)).GetAwaiter().GetResult();
			host.Recovered += HostRecovered;
			host.RecoveryFailed += HostRecoveryFailed;
			mapper.Update(host.ControlConcepts);
			AddInLog.Log.Info($"Designer {descriptor.Id}: host started (PID {host.ProcessId}, runtime {host.Runtime}) for {designedFile.FileName}");
		}
		state = state.Accepted && host.IsAlive
			? host.UpdateAsync(Snapshot(loadedText, state.Version + 1)).GetAwaiter().GetResult()
			: host.OpenAsync(Snapshot(loadedText, 1)).GetAwaiter().GetResult();
		Rebuild();
		_ = RefreshVerbsAsync();
	}

	protected override void SaveInternal(OpenedFile file, Stream stream)
	{
		// The host's text is the document; it may be down here, when a restart moved focus into the source view.
		var text = host == null ? loadedText : host.CurrentTextOrRecovery(state.Version, loadedText);
		using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
		writer.Write(text);
		writer.Flush();
		loadedText = text;
		// Signals may have changed in ways the provider has not seen (typed in the source pane); a save brings the code
		// behind in step whatever it cached.
		NotifyCodeBehind(DesignerCodeBehindChange.Saved);
	}

	void HostRecovered(object? sender, DesignerSessionState recovered)
	{
		// Recovery runs on the broker's worker thread while a command may be waiting on the UI thread.
		SD.MainThread.InvokeAsyncAndForget(() => {
			AddInLog.Log.Info($"Designer {descriptor.Id}: host recovered (new PID {host?.ProcessId})");
			state = recovered;
			Rebuild();
			verbsUnsupported = false;
			_ = RefreshVerbsAsync();
		});
	}

	void HostRecoveryFailed(object? sender, Exception exception)
	{
		SD.MainThread.InvokeAsyncAndForget(() => diagnostic.Text = "The design host could not be restarted: " + exception.GetBaseException().Message);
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
