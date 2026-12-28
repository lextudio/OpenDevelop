#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Widgets;
using ICSharpCode.WpfDesign.SurfaceHost;
using LeXtudio.DevFlow.Agent.Core;
using ICSharpCode.SharpDevelop.Designer.Shell;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>How a Properties-pad edit ended, with the state it led to.</summary>
	internal sealed record WpfPropertyEditOutcome(bool Accepted, string? Error, DesignerSessionState? State = null);

	/// <summary>
	/// The WPF designer's surface: the shared design canvas (<see cref="DesignSurface"/> plus a
	/// <see cref="DesignSurfaceController"/>, ICSharpCode.DesignerCanvas addin - see
	/// doc/technotes/designer-canvas-addin.md) driven through <see cref="WpfSurfaceHostClient"/>,
	/// the out-of-process WPF/LibreWPF design host.
	///
	/// The canvas owns everything framework-neutral - frame, zoom/fit/pan, selection outlines,
	/// click/Ctrl-click/marquee selection, move/resize with snapping, Grid guides, tab order,
	/// gridlines, keyboard - and this class supplies the WPF half: the host's hit test, turning
	/// committed gestures into DDP mutations, and WPF's own design-time chrome in the canvas's
	/// <see cref="DesignSurface.ExtensionLayer"/> (the detached-ContextMenu/submenu tray, the
	/// Menu/StatusBar/ToolBar "Type Here" hotspot and the inline editor they share).
	///
	/// Elements are keyed by their DDP <see cref="DesignerElementNode.Id"/> (the tree path; the
	/// document root is "", so "no selection" is null, never ""). Every call to
	/// the host runs in one queue (<see cref="EditAsync"/>), so nothing here waits for an answer on the UI thread.
	/// </summary>
	public sealed class WpfSurfaceDesignerControl : DesignSurface
	{
		readonly WpfSurfaceHostClient client;
		readonly DesignSurfaceController controller;

		DesignerSessionState? state;
		Task<WpfPropertyEditOutcome> propertyEditTail = Task.FromResult(new WpfPropertyEditOutcome(true, null));
		long propertyEditSequence;

		/// <summary>The document root's tree path/id (<c>WpfSurfaceHostService.BuildNode</c>).</summary>
		const string RootElementId = "";

		const DesignerCanvasCapabilities BaseCapabilities = DesignerCanvasCapabilities.Zoom | DesignerCanvasCapabilities.Fit |
			DesignerCanvasCapabilities.Gridlines | DesignerCanvasCapabilities.ShowNames | DesignerCanvasCapabilities.StatusBar |
			DesignerCanvasCapabilities.Snapping;

		// The in-process WPF designer's zoom-bar placement options (DesignPanel.UseRasterPlacement,
		// UseSnaplinePlacement and RasterWidth). Both are on at first, and the raster is 8 wide: Fluent sizes and
		// margins are multiples of 4.
		const string UseRasterPlacementProperty = "WpfDesigner.UseRasterPlacement";
		const string UseSnaplinePlacementProperty = "WpfDesigner.UseSnaplinePlacement";
		const string RasterWidthProperty = "WpfDesigner.RasterWidth";
		const string ShowRasterProperty = "WpfDesigner.ShowRasterWhileDragging";

		// The Grid whose divider guides are shown, with its track START offsets as the host
		// reports them (design/query-grid-guides) - what a divider drag's new size is derived from.
		string? gridGuideElementId;
		Rect gridGuideRect;
		double[] gridRowOffsets = Array.Empty<double>();
		double[] gridColOffsets = Array.Empty<double>();

		// Inline text editing. One editor for every WPF edit - an element's Text/Content/Header in
		// the frame, a tray row's Header, a "Type Here" slot - living in the canvas's extension
		// layer, so it scrolls and zooms with the design. Committed via Enter or focus loss;
		// Escape cancels.
		readonly TextBox textEditor = new TextBox {
			Visibility = Visibility.Collapsed,
			BorderBrush = Brushes.DodgerBlue,
			BorderThickness = new Thickness(1),
			Padding = new Thickness(2),
			AcceptsReturn = false
		};
		// This is deliberately a separate overlay from the scalar TextBox above.  A TextBlock's
		// inline graph is a different edit contract: flattening it through Text would silently
		// discard the authored character formatting.
		readonly RichTextBox richTextEditor = new RichTextBox {
			AcceptsReturn = true,
			BorderThickness = new Thickness(0),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			Document = new FlowDocument()
		};
		readonly StackPanel richTextTools = new() { Orientation = Orientation.Horizontal, Background = Brushes.Gainsboro };
		readonly Border richTextOverlay = new() {
			Visibility = Visibility.Collapsed,
			Background = Brushes.White,
			BorderBrush = Brushes.DodgerBlue,
			BorderThickness = new Thickness(1)
		};
		bool richTextEditing;
		Rect richTextEditRect;
		string? richTextElementId;
		/// <summary>What the editor was opened with, as it gives it back.</summary>
		List<DesignerRichTextRun>? richTextBefore;
		DesignerElementReference richTextTarget;
		bool textEditing;
		/// <summary>Whether the open edit is multi-line text (a TextBlock's Text), where
		/// Shift+Enter inserts a newline instead of committing.</summary>
		bool textEditAcceptsNewlines;
		Rect textEditRect;
		string? textEditElementId;
		/// <summary>The edited element, or the container of a new item, as it was when the editor opened.</summary>
		DesignerElementReference textEditTarget;
		/// <summary>Changes when the editor opens or closes, so that a late answer does not touch another edit.</summary>
		int textEditSession;
		string? textEditPropertyName;
		string textEditBefore = "";
		/// <summary>True when <see cref="anchoredTextEditRect"/> (extension-layer coordinates of a
		/// tray row or hotspot) places the editor, rather than a design rect.</summary>
		bool textEditIsAnchored;
		Rect anchoredTextEditRect;
		/// <summary>Non-null while editing a "Type Here" slot rather than an existing element's
		/// Header: the id of the Menu/ContextMenu/MenuItem the committed text should be added to as a
		/// brand-new item. See <see cref="BeginNewMenuItemEdit"/>/<see cref="EndInlineEdit"/>.</summary>
		string? textEditNewItemParentId;
		/// <summary>The element Type of <see cref="textEditNewItemParentId"/>'s container, deciding
		/// which RPC <see cref="EndInlineEdit"/> commits a new item through.</summary>
		string? textEditNewItemContainerType;

		// WPF ContextMenu is detached from its owner's visual tree, so it cannot be clicked in
		// the rendered frame. When the strip itself is selected from Outline, expose its items in
		// this deliberately narrow design-time tray. It is not a general HeaderedControl overlay.
		readonly Border contextMenuTray = new() {
			Visibility = Visibility.Collapsed,
			Background = Brushes.White,
			BorderBrush = Brushes.DodgerBlue,
			BorderThickness = new Thickness(1),
			Padding = new Thickness(2)
		};
		readonly StackPanel contextMenuTrayItems = new();
		// A Grid, not contextMenuTray.Child = contextMenuTrayItems directly, so
		// contextMenuTrayInsertionLine can float above the rows during a drag - a Border only
		// supports one child.
		readonly Grid contextMenuTrayRoot = new();
		readonly Border contextMenuTrayInsertionLine = new() {
			Height = 2,
			Background = Brushes.DodgerBlue,
			HorizontalAlignment = HorizontalAlignment.Stretch,
			VerticalAlignment = VerticalAlignment.Top,
			IsHitTestVisible = false,
			Visibility = Visibility.Collapsed
		};
		string? contextMenuTrayRootId;
		/// <summary>Each real item's reorder-grip visual, keyed by element id, so
		/// <see cref="ContextMenuTrayStatus"/> can report their screen centers for pointer-driven
		/// integration tests.</summary>
		readonly Dictionary<string, Border> contextMenuTrayReorderGrips = new(StringComparer.Ordinal);
		// Drag-to-reorder state, through ReorderGestureCalculator's shared axis-agnostic math.
		bool trayReorderPending;
		string? trayReorderElementId;
		int trayReorderOriginalIndex;
		double trayReorderStartY;
		/// <summary>The tray's own trailing "Type Here" slot and the ContextMenu it belongs to, kept
		/// so a re-arm after committing a new item can re-open editing on the freshly-rebuilt slot.</summary>
		FrameworkElement? contextMenuTrayNewItemVisual;
		DesignerElementNode? contextMenuTrayContextMenuNode;

		/// <summary>A top-level Menu, StatusBar or ToolBar renders its items directly in the frame
		/// bitmap (unlike a detached ContextMenu or MenuItem submenu popup), so adding another item
		/// needs only one small floating "Type Here" hotspot placed just past the container's own
		/// content, not a whole tray duplicating items that are already visible.</summary>
		readonly Border menuTypeHereHotspot = new() {
			Visibility = Visibility.Collapsed,
			Background = Brushes.White,
			// Gray border, plain 11pt DimGray text, I-beam cursor: matches RemoteFormsDesignerControl's
			// own typeHereCell, so the two designers' "Type Here" affordance looks like one feature.
			BorderBrush = Brushes.Gray,
			BorderThickness = new Thickness(1),
			Padding = new Thickness(6, 2, 6, 2),
			Cursor = Cursors.IBeam,
			ToolTip = "Type a name to add a new item; Enter keeps adding, Esc cancels.",
			Child = new TextBlock { Text = "Type Here", FontSize = 11, Foreground = Brushes.DimGray }
		};
		string? menuTypeHereHotspotMenuId;
		double menuTypeHereHotspotContainerLeft, menuTypeHereHotspotContainerRight;
		/// <summary>The element Type of <see cref="menuTypeHereHotspotMenuId"/>'s container - decides
		/// which RPC a commit through this hotspot uses (see <see cref="BeginNewMenuItemEdit"/>).</summary>
		string? menuTypeHereHotspotContainerType;
		/// <summary>The hotspot's design-space anchor (just past the container's last child).</summary>
		Point menuTypeHereHotspotDesignPoint;

		readonly List<Border> outlines = new();
		static readonly Brush outlineBrush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC));

		readonly WpfSuggestedActions suggestedActions;
		internal WpfSuggestedActions SuggestedActions => suggestedActions;

		public WpfSurfaceDesignerControl(WpfSurfaceHostClient client, string backendName)
		{
			this.client = client ?? throw new ArgumentNullException(nameof(client));
			BackendName = backendName;
			showsWindowsForms = backendName != WpfSurfaceHostClient.GetBackendName(WpfSurfaceHostBackend.MicrosoftWpf);
			// A WPF Page/UserControl/Window has no Background of its own unless the design sets
			// one; without an opaque page the canvas pattern shows through its transparent parts.
			FrameBackground = Brushes.White;
			controller = new DesignSurfaceController(this, DesignSurfaceKeying.Id) {
				// A plain click that hits nothing clears the selection, as in every WPF designer.
				ClearsSelectionOnEmptyClick = true
			};
			controller.GridCellSize = Math.Max(1, SD.PropertyService.Get(RasterWidthProperty, 8));
			controller.SnapToGrid = SD.PropertyService.Get(UseRasterPlacementProperty, true);
			controller.SnapToGuides = SD.PropertyService.Get(UseSnaplinePlacementProperty, true);
			ShowsRasterWhileDragging = true;
			IsGridEnabled = SD.PropertyService.Get(ShowRasterProperty, true);
			GridRequested += (_, enabled) => SD.PropertyService.Set(ShowRasterProperty, enabled);
			SnapToGridRequested += (_, enabled) => SD.PropertyService.Set(UseRasterPlacementProperty, enabled);
			SnapToGuidesRequested += (_, enabled) => SD.PropertyService.Set(UseSnaplinePlacementProperty, enabled);
			RasterWidthRequested += (_, width) => SD.PropertyService.Set(RasterWidthProperty, width);

			contextMenuTrayRoot.Children.Add(contextMenuTrayItems);
			contextMenuTrayRoot.Children.Add(contextMenuTrayInsertionLine);
			contextMenuTray.Child = contextMenuTrayRoot;
			ExtensionLayer.Children.Add(contextMenuTray);
			menuTypeHereHotspot.MouseLeftButtonDown += (_, e) => {
				if (menuTypeHereHotspotMenuId is { } menuId && menuTypeHereHotspotContainerType is { } containerType)
					BeginNewMenuItemEdit(menuId, containerType, menuTypeHereHotspot);
				e.Handled = true;
			};
			ExtensionLayer.Children.Add(menuTypeHereHotspot);
			suggestedActions = new WpfSuggestedActions(() => SelectedPropertyAdapter);
			ExtensionLayer.Children.Add(suggestedActions.Glyph);
			textEditor.KeyDown += OnTextEditorKeyDown;
			textEditor.LostKeyboardFocus += OnTextEditorLostFocus;
			ExtensionLayer.Children.Add(textEditor);
			var richTextPanel = new DockPanel();
			var fontFamily = new ComboBox { Width = 135, Margin = new Thickness(2), ToolTip = "Font family", ItemsSource = Fonts.SystemFontFamilies };
			fontFamily.SelectionChanged += (_, _) => {
				if (fontFamily.SelectedItem is FontFamily value)
					richTextEditor.Selection.ApplyPropertyValue(TextElement.FontFamilyProperty, value);
			};
			richTextTools.Children.Add(fontFamily);
			var fontSize = new ComboBox { Width = 52, Margin = new Thickness(2), ToolTip = "Font size", IsEditable = true,
				ItemsSource = new[] { "8", "9", "10", "11", "12", "14", "16", "18", "20", "24", "28", "36" } };
			fontSize.SelectionChanged += (_, _) => ApplyRichTextFontSize(fontSize.Text);
			fontSize.LostKeyboardFocus += (_, _) => ApplyRichTextFontSize(fontSize.Text);
			richTextTools.Children.Add(fontSize);
			richTextTools.Children.Add(RichTextTool("B", "Bold (Ctrl+B)", () => EditingCommands.ToggleBold.Execute(null, richTextEditor)));
			richTextTools.Children.Add(RichTextTool("I", "Italic (Ctrl+I)", () => EditingCommands.ToggleItalic.Execute(null, richTextEditor)));
			richTextTools.Children.Add(RichTextTool("U", "Underline (Ctrl+U)", () => EditingCommands.ToggleUnderline.Execute(null, richTextEditor)));
			richTextTools.Children.Add(RichTextTool("S", "Strikethrough", ToggleStrikethrough));
			DockPanel.SetDock(richTextTools, Dock.Top);
			richTextPanel.Children.Add(richTextTools);
			richTextPanel.Children.Add(richTextEditor);
			richTextOverlay.Child = richTextPanel;
			// Before the editor, which makes a paragraph of Enter.
			richTextEditor.PreviewKeyDown += OnRichTextEditorKeyDown;
			richTextEditor.LostKeyboardFocus += OnRichTextEditorLostFocus;
			ExtensionLayer.Children.Add(richTextOverlay);
			ViewportChanged += (_, _) => LayoutExtensions();
			sharpZoom = new SharpZoom(this, RedrawAsync);

			// Two toolbar entries stay hidden because they are other backends' concepts: design
			// size presets (a WPF Window/UserControl carries its own size in the XAML) and visual
			// states. The theme combo is per-project (DesignerSessionState.DesignThemes, see Show).
			Capabilities = BaseCapabilities;
			StatusText = string.Format(ResourceService.GetString("WpfDesign.Status.StartingHost"), BackendName);
			// The in-process designer's RightClickContextMenu (z-order) and ArrangeItemsContextMenu
			// (alignment to the primary selection).
			SetContextCommands(DesignerStandardCommands.EditMenu(pasteHere: true).Concat(new[] {
				("-", ""),
				("Align/Left", "align-left"), ("Align/Center", "align-center"), ("Align/Right", "align-right"),
				("Align/Top", "align-top"), ("Align/Middle", "align-middle"), ("Align/Bottom", "align-bottom"),
				("Order/Bring to Front", "order-front"), ("Order/Bring Forward", "order-forward"),
				("Order/Send Backward", "order-backward"), ("Order/Send to Back", "order-back"),
				("-", "") })
				.Concat(DesignerStandardCommands.WrapMenu("Canvas", "Grid", "Viewbox"))
				.Concat(new[] {
				("Edit Style/Go to Definition", "go-to-style"),
				("Edit Style/Create Empty", "create-empty-style"),
				("Edit Style/Create Based On Current", "create-based-on-style"),
				("Edit Style/Edit a Copy (Project Theme)", "copy-theme-style"),
				("Edit Template/Go to Definition", "go-to-template"),
				("Edit Template/Edit a Copy", "copy-template"),
				("Edit Template/Create Empty", "create-empty-template"),
				("-", "") })
				// The in-process QuickOperationMenu's single-element property shortcuts.
				.Concat(DesignerStandardCommands.AlignmentMenu)
				.Concat(new[] {
				("Orientation/Horizontal", "set:Orientation:Horizontal"), ("Orientation/Vertical", "set:Orientation:Vertical"),
				("Dock/Left", "set:DockPanel.Dock:Left"), ("Dock/Top", "set:DockPanel.Dock:Top"),
				("Dock/Right", "set:DockPanel.Dock:Right"), ("Dock/Bottom", "set:DockPanel.Dock:Bottom"),
				("-", "") })
				// The in-process Grid rail's GridUnitSelector, for the track under the pointer.
				.Concat(DesignerStandardCommands.GridUnitMenu));
			ContextCommandCanExecute = command => command switch {
				"cut" or "copy" => CanCopySelection,
				"paste" => CanPaste,
				"paste-here" => CanPasteHere,
				"duplicate" => CanDuplicateSelection,
				_ when command.StartsWith("align-", StringComparison.Ordinal) => controller.SelectedNames.Count >= 2,
				_ when command.StartsWith("order-", StringComparison.Ordinal) => controller.SelectedNames.Count == 1,
				"wrap-Viewbox" => controller.SelectedNames.Count == 1 && !controller.SelectedNames.Contains(RootElementId),
				_ when command.StartsWith("wrap-", StringComparison.Ordinal) => controller.SelectedNames.Count > 0 && !controller.SelectedNames.Contains(RootElementId),
				// Unwrap acts on exactly one element: that single selection must be a non-root Grid/Canvas.
				"create-empty-style" or "create-based-on-style" or "copy-theme-style" or "create-empty-template" or "copy-template" => controller.SelectedNames.Count == 1 && controller.SelectedNames[0] != RootElementId,
				"go-to-style" => NavigationOfSelection("Style") != null,
				"go-to-template" => NavigationOfSelection("Template") != null,
				"unwrap" => controller.SelectedNames.Count == 1 && NodeById(controller.SelectedNames[0]) is { Type: "Grid" or "Canvas" } node && node.Id != RootElementId,
				_ when ParseQuickPropertyCommand(command) is { } quick => CanSetQuickProperty(quick.Property, quick.Value),
				_ when ParseGridUnitCommand(command) is { } unitCommand => GridTrackAtContextPoint(unitCommand.IsRow) is { } track && track.Unit != unitCommand.Unit,
				_ => controller.SelectedNames.Count > 0
			};
			RenameRequested += (_, _) => RequestRename();
			// Edit > Cut/Copy/Paste and Ctrl+X/C/V route by focus, so binding them on the surface
			// (as the Forms designer does) leaves the XAML source pane's own text clipboard alone.
			void Bind(System.Windows.Input.RoutedUICommand command, Action execute, Func<bool> canExecute)
				=> CommandBindings.Add(new System.Windows.Input.CommandBinding(command,
					(_, args) => { execute(); args.Handled = true; },
					(_, args) => { args.CanExecute = canExecute(); args.Handled = true; }));
			Bind(System.Windows.Input.ApplicationCommands.Cut, () => Report(CutSelectionAsync()), () => CanCopySelection);
			Bind(System.Windows.Input.ApplicationCommands.Copy, () => Report(CopySelectionAsync()), () => CanCopySelection);
			Bind(System.Windows.Input.ApplicationCommands.Paste, () => Report(PasteIntoSelectionAsync()), () => CanPaste);
			Bind(duplicateCommand, () => Report(DuplicateSelectionAsync()), () => CanDuplicateSelection);
			// As in the WinForms designer.
			Bind(suggestedActionsCommand, () => suggestedActions.Open(), () => suggestedActions.Glyph.Visibility == Visibility.Visible);
			InputBindings.Add(new System.Windows.Input.KeyBinding(suggestedActionsCommand, System.Windows.Input.Key.OemPeriod, System.Windows.Input.ModifierKeys.Control));
			InputBindings.Add(new System.Windows.Input.KeyBinding(duplicateCommand, System.Windows.Input.Key.D, System.Windows.Input.ModifierKeys.Control));

			controller.SelectionChanged += (_, _) => {
				MarkChosenSelection();
				OnCanvasSelectionChanged();
			};
			controller.ElementPicked += (_, id) => {
				// A drag started on an element that is not selected yet selects it first, so the
				// Properties pad and outline follow the element being dragged.
				if (!controller.SelectedNames.Contains(id))
				{
					controller.RestoreSelection(new[] { id });
					MarkChosenSelection();
					OnCanvasSelectionChanged();
				}
			};
			controller.ElementDragCommitted += (_, drag) =>
				CommitBounds(drag.Name, new Rect(drag.EndX, drag.EndY, drag.EndWidth, drag.EndHeight));
			controller.LayoutInsetEditCommitted += (_, edit) => CommitLayoutInset(edit);
			controller.BrushHandleEditCommitted += (_, edit) => CommitBrushHandle(edit);
			controller.LayoutInsetAnchorToggleRequested += (_, toggle) => CommitLayoutInsetAnchorToggle(toggle);
			controller.ElementGroupDragCommitted += (_, moves) => Report(EditElementsAsync(moves.Select(move => move.Name),
				async (version, ids) => await SetBoundsForEachAsync(version, ids
					.Select((id, index) => (Node: NodeById(id), moves[index].DX, moves[index].DY))
					.Where(move => move.Node != null)
					.Select(move => (move.Node!.Id, new Rect(move.Node.X + move.DX, move.Node.Y + move.DY, move.Node.Width, move.Node.Height)))
					.ToList())));
			controller.NudgeRequested += (_, delta) => Report(NudgeSelectionAsync(delta.DX, delta.DY));
			controller.ElementDoubleClicked += (_, info) => OnElementDoubleClicked(info);
			controller.GridGuideDragCommitted += (_, guide) => CommitGridGuide(guide.IsRow, guide.Index, guide.Position);
			controller.GridTrackSplitRequested += (_, split) => CommitGridTrackSplit(split.IsRow, split.Position);
			controller.ContextCommandRequested += (_, command) => {
				if (command.Command == "delete")
					Report(DeleteSelectedAsync());
				else if (command.Command == "copy")
					Report(CopySelectionAsync());
				else if (command.Command == "cut")
					Report(CutSelectionAsync());
				else if (command.Command == "paste")
					Report(PasteIntoSelectionAsync());
				else if (command.Command == "paste-here")
					Report(PasteAtContextPointAsync());
				else if (command.Command == "duplicate")
					Report(DuplicateSelectionAsync());
				else if (command.Command.StartsWith("align-", StringComparison.Ordinal))
					AlignSelection(command.Command.Substring("align-".Length));
				else if (command.Command.StartsWith("order-", StringComparison.Ordinal))
					CommitZOrder(command.Command.Substring("order-".Length));
				else if (command.Command.StartsWith("wrap-", StringComparison.Ordinal))
					CommitWrap(command.Command.Substring("wrap-".Length));
				else if (command.Command == "unwrap")
					CommitUnwrap();
				else if (command.Command is "go-to-style" or "go-to-template")
					NavigationOfSelection(command.Command == "go-to-style" ? "Style" : "Template")?.Invoke();
				else if (command.Command == "create-empty-style")
					CommitCreateEmpty(client.CreateEmptyStyleAsync);
				else if (command.Command == "create-based-on-style")
					CommitCreateEmpty(client.CreateBasedOnStyleAsync);
				else if (command.Command == "copy-theme-style")
					CommitCreateEmpty(client.CopyThemeStyleAsync);
				else if (command.Command == "copy-template")
					CommitCreateEmpty(client.CopyTemplateAsync);
				else if (command.Command == "create-empty-template")
					CommitCreateEmpty(client.CreateEmptyTemplateAsync);
				else if (ParseQuickPropertyCommand(command.Command) is { } quick)
					CommitQuickProperty(quick.Property, quick.Value);
				else if (ParseGridUnitCommand(command.Command) is { } unitCommand)
					CommitGridTrackUnit(unitCommand.IsRow, unitCommand.Unit);
			};
			DesignThemeRequested += (_, theme) => Report(SetThemeAsync(theme));
			ComponentTraySelectionRequested += (_, id) => SelectElementId(id);

			AllowDrop = true;
			DragOver += OnDragOver;
			Drop += OnDrop;
			ChosenTool = () => state?.Accepted == true ? SharedToolbox.Instance.SelectedItem?.Payload as DesignerToolboxItemInfo : null;
			ToolPlaced += (_, placed) => CommitDrop((DesignerToolboxItemInfo)placed.Tool, placed.Press, placed.Area);
		}

		public DesignerSessionState? State => state;

		#region Calls to the host

		// The host orders nothing itself, and an edit is made against the version the one before it led to. So everything runs one
		// after another in this queue, on the dispatcher, which stays free meanwhile.
		readonly DesignerOperationQueue operations = new();
		readonly DesignerElementTracker elements = new();
		bool closed;
		string? failedEdit;
		long lastAcceptedUpdateVersion;

		const string DesignChanged = "The design changed before this edit could be made. Please repeat the edit.";

		/// <summary>Edits that are not part of the document yet.</summary>
		internal bool HasPendingEdits => operations.PendingEdits > 0;

		/// <summary>Completes when the host has answered everything asked for so far. Never fails.</summary>
		internal Task WhenIdleAsync() => operations.WhenIdle();

		/// <summary>The same, but fails when one of the edits did.</summary>
		internal async Task WhenEditsLandedAsync()
		{
			await operations.WhenIdle();
			if (failedEdit != null)
				throw new InvalidOperationException(failedEdit);
		}

		/// <summary>The view has been closed: no late answer may reach this surface any more.</summary>
		internal void Close()
		{
			closed = true;
			sharpZoom.Dispose();
		}

		readonly SharpZoom sharpZoom;

		/// <summary>See <see cref="SharpZoom"/>.</summary>
		Task<DesignerRenderFrame?> RedrawAsync(int scale, int editScale) => RunInTurnAsync(async () => {
			if (state == null || !client.IsAlive || client.IsRecovering)
				return null;
			var answer = await client.RenderAsync(Version, scale, editScale);
			EnsureOpen();
			if (!answer.Accepted)
				return null;
			var frame = answer.Render ?? new DesignerRenderFrame();
			// A drag that has begun meanwhile goes on: only the picture is another one.
			if (!frame.IsTemporary && frame.Data.Length > 0) {
				state.Render = frame;
				SetRender(frame);
			}
			return frame;
		});

		internal bool IsClosed => closed;

		void EnsureOpen()
		{
			if (closed)
				throw new OperationCanceledException("The WPF designer was closed before its host answered.");
		}

		/// <summary>The base version of the next call, inside a turn of the queue.</summary>
		long Version => state == null
			? throw new InvalidOperationException("No document is open - call OpenAsync first.")
			: Math.Max(state.Version, lastAcceptedUpdateVersion);

		/// <summary>Runs <paramref name="operation"/> when everything asked for before it has ended.</summary>
		internal Task<T> RunInTurnAsync<T>(Func<Task<T>> operation, bool isEdit = false)
		{
			if (isEdit && operations.PendingEdits == 0)
				failedEdit = null;
			return operations.Run(async () => {
				EnsureOpen();
				try {
					return await operation();
				} catch (Exception exception) when (isEdit) {
					failedEdit ??= exception.Message;
					throw;
				}
			}, isEdit);
		}

		/// <summary>Makes one edit in its turn: takes over the file, calls the host, shows the result and lets the view take the
		/// new text. The task has null when there was nothing to do, and a state that is not accepted when the edit was refused.</summary>
		/// <param name="call">Gets the version to edit. Everything that depends on the design (selection, bounds) belongs in here,
		/// because an earlier edit can change it between the user's request and the turn.</param>
		/// <param name="movesElements">The edit can give an element's id to another element.</param>
		/// <param name="select">What is selected afterwards, unless the user has chosen something else meanwhile.</param>
		/// <param name="commit">False when the document stays as it is.</param>
		Task<DesignerSessionState?> EditAsync(Func<long, Task<DesignerSessionState?>> call, bool movesElements = false,
			Func<DesignerSessionState, IReadOnlyList<string>?>? select = null, Action? beforeShow = null, Action? shown = null, bool commit = true)
		{
			var requested = selectionRevision;
			return RunInTurnAsync(async () => {
				if (state == null)
					return null;
				var result = PrepareEdit?.Invoke() is { } refusal ? Refused(refusal) : await call(Version);
				EnsureOpen();
				if (result == null)
					return null;
				if (!result.Accepted) {
					failedEdit ??= string.IsNullOrEmpty(result.Error) ? ResourceService.GetString("WpfDesign.Status.OperationRejected") : result.Error;
					Show(result);
					return result;
				}
				beforeShow?.Invoke();
				Show(result, movesElements);
				shown?.Invoke();
				var userChose = selectionRevision != requested;
				// Its first part, up to the outline, runs at once: the selection below is announced to the new tree.
				var committed = commit ? DocumentCommitted?.Invoke(result) : null;
				if (userChose)
					RestoreChosenSelection();
				else if (select?.Invoke(result) is { } ids)
					SelectAfterEdit(ids);
				else if (commit && shown == null)
					// The Properties pad reads a snapshot: show it the values that a drag has changed.
					SelectionChanged?.Invoke(this, EventArgs.Empty);
				if (committed != null)
					await committed;
				return result;
			}, isEdit: true);
		}

		/// <summary>An edit of elements that the user pointed at. It is refused when they cannot be found any more.</summary>
		Task<DesignerSessionState?> EditElementsAsync(IEnumerable<string> elementIds, Func<long, string[], Task<DesignerSessionState?>> call,
			bool movesElements = false, Func<DesignerSessionState, IReadOnlyList<string>?>? select = null, Action? beforeShow = null)
			=> EditElementsAsync(elementIds.Select(elements.Take).ToArray(), call, movesElements, select, beforeShow);

		Task<DesignerSessionState?> EditElementsAsync(DesignerElementReference[] targets, Func<long, string[], Task<DesignerSessionState?>> call,
			bool movesElements = false, Func<DesignerSessionState, IReadOnlyList<string>?>? select = null, Action? beforeShow = null)
			=> EditAsync(async version => Resolve(targets) is { } ids ? await call(version, ids) : Refused(DesignChanged), movesElements, select, beforeShow);

		/// <summary>An edit of the selection: the one that the edits before it left, or the one the user saw if the user has
		/// chosen something else since.</summary>
		Task<DesignerSessionState?> EditSelectionAsync(Func<long, string[], Task<DesignerSessionState?>> call,
			bool movesElements = false, Func<DesignerSessionState, IReadOnlyList<string>?>? select = null)
		{
			var selection = TakeSelection();
			return EditAsync(async version => SelectionNow(selection) is { } ids ? await call(version, ids) : Refused(DesignChanged), movesElements, select);
		}

		DesignerSessionState Refused(string reason) => new() { Version = state?.Version ?? 0, Accepted = false, Error = reason };

		string[]? Resolve(IEnumerable<DesignerElementReference> references)
		{
			var ids = references.Select(elements.Resolve).ToArray();
			return ids.Contains(null) ? null : ids!;
		}

		// Counts what the user chose, not what an edit selects.
		int selectionRevision;
		DesignerElementReference[] chosenSelection = Array.Empty<DesignerElementReference>();

		void MarkChosenSelection()
		{
			selectionRevision++;
			chosenSelection = controller.SelectedNames.Select(elements.Take).ToArray();
		}

		(int Revision, DesignerElementReference[] Elements) TakeSelection()
			=> (selectionRevision, controller.SelectedNames.Select(elements.Take).ToArray());

		string[]? SelectionNow((int Revision, DesignerElementReference[] Elements) selection)
			=> selection.Revision == selectionRevision ? controller.SelectedNames.ToArray() : Resolve(selection.Elements);

		/// <summary>The user chose elements of the design that an edit has just replaced: keeps them selected under their new ids.</summary>
		void RestoreChosenSelection()
		{
			var ids = chosenSelection.Select(elements.Resolve).Where(id => id != null).Select(id => id!).ToArray();
			if (!ids.SequenceEqual(controller.SelectedNames))
				SelectAfterEdit(ids);
		}

		void SelectAfterEdit(IReadOnlyList<string> ids)
		{
			controller.RestoreSelection(ids);
			NotifySelectionChanged();
			UpdateSelectionChrome();
		}

		/// <summary>Shows the failure of an operation that a gesture or command started and nobody waits for.</summary>
		async void Report(Task operation)
		{
			try {
				await operation;
			} catch (Exception exception) {
				if (!closed)
					ShowFailure(exception.Message);
			}
		}

		void ShowFailure(string error)
		{
			StatusText = string.Format(ResourceService.GetString("WpfDesign.Status.HostError"), BackendName, error);
			ICSharpCode.SharpDevelop.Designer.DesignerOutput.AppendLine(ICSharpCode.SharpDevelop.Designer.DesignerOutput.Channel("WPF Designer"),
				BackendName + " designer operation failed: " + error);
		}

		/// <summary>Runs <paramref name="action"/> now, or when the mouse is released: a new frame would move the outline that
		/// the user is dragging.</summary>
		internal void RunAfterDrag(Action action)
		{
			if (!IsMouseCaptured) {
				action();
				return;
			}
			void Released(object sender, MouseEventArgs e)
			{
				LostMouseCapture -= Released;
				// After the drag has asked for its edit.
				Dispatcher.BeginInvoke(new Action(() => {
					if (!closed)
						action();
				}), System.Windows.Threading.DispatcherPriority.Background);
			}
			LostMouseCapture += Released;
		}

		/// <summary>Opens a document from a host-owned snapshot. Call it in a turn (<see cref="RunInTurnAsync"/>). Does NOT render
		/// the returned frame: call <see cref="Show"/>.</summary>
		internal async Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default)
		{
			pendingPropertyValues.Clear();
			var opened = await client.OpenAsync(snapshot, cancellationToken);
			EnsureOpen();
			return state = opened;
		}

		/// <summary>Delivers newer source (undo, or an external change). Call it in a turn (<see cref="RunInTurnAsync"/>). Does NOT
		/// render: call <see cref="Show"/>.</summary>
		internal async Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default)
		{
			var updated = await client.UpdateAsync(snapshot, cancellationToken);
			EnsureOpen();
			if (updated.Accepted)
				lastAcceptedUpdateVersion = updated.Version;
			// session/update is allowed to be incremental just like design/select.  Do not assign it
			// to state here: callers deliberately hand the result to Show(), and overwriting state
			// first loses the last complete tree before Show() has a chance to merge it.  That was
			// exposed by redo followed by a selection from the Source half: the frame updated, but
			// the Properties pad could no longer construct an adapter for the selected element.
			updated.Tree ??= state?.Tree;
			return updated;
		}

		#endregion

		/// <summary>Renders <paramref name="newState"/>'s frame and re-places the selection.
		/// Runs on the dispatcher. <paramref name="idsMoved"/>: see <see cref="DesignerElementTracker.Update"/>.</summary>
		internal void Show(DesignerSessionState newState, bool idsMoved = false)
		{
			// Every host rejection or load failure also goes to the Output pad (the status line shows only the
			// latest and is replaced by the next render), so a failed open or edit can be diagnosed afterwards.
			if (!newState.Accepted && !string.IsNullOrEmpty(newState.Error))
				ICSharpCode.SharpDevelop.Designer.DesignerOutput.AppendLine(ICSharpCode.SharpDevelop.Designer.DesignerOutput.Channel("WPF Designer"),
					BackendName + " design host rejected the document: " + newState.Error);
			// A rejected mutation deliberately has no Render payload: the child did not change its
			// document. Keep the last accepted frame and surface the rejection as status instead.
			if (!newState.Accepted && state?.Render is { Data.Length: > 0 })
			{
				StatusText = string.Format(ResourceService.GetString("WpfDesign.Status.HostError"), BackendName, newState.Error ?? ResourceService.GetString("WpfDesign.Status.OperationRejected"));
				return;
			}
			state = newState;
			shownFrames++;
			elements.Update(newState.Tree, idsMoved);
			// The theme combo lists exactly the themes the project's assembly embeds (its
			// themes/*.xaml resources); a project without any embedded theme hides the combo.
			Capabilities = BaseCapabilities |
				(newState.DesignThemes.Length > 0 ? DesignerCanvasCapabilities.Theme : DesignerCanvasCapabilities.None);
			if (Capabilities.HasFlag(DesignerCanvasCapabilities.Theme))
				SetDesignThemes(newState.DesignThemes);
			WindowTitleBarSelectsRoot = true;
			ApplyWindowChrome(newState.WindowChrome);
			controller.ApplySnapshot(newState);
			var render = newState.Render;
			if (render == null || string.IsNullOrEmpty(render.Data) || render.Width <= 0 || render.Height <= 0)
			{
				StatusText = string.Format(ResourceService.GetString("WpfDesign.Status.NothingRenderedYet"), BackendName);
				controller.RestoreSelection(Array.Empty<string>());
				HideContextMenuTray();
				HideMenuTypeHereHotspot();
				EndInlineEdit(commit: false);
				SetGridGuideOverlay(null, default, Array.Empty<double>(), Array.Empty<double>());
				return;
			}
			ShowFrameStatus();
			// A reload shows the loading overlay on this surface (WpfViewContent.LoadInternal); a
			// frame is what ends it. Left up, it dims the design and swallows every press.
			SetLoading(false);
			if (!render.IsTemporary)
				realFrameTries = 0;
			else if (realFrameTries < MaximumRealFrameTries)
				_ = AskForRealFrameAsync(shownFrames);
			// The tree was rebuilt: redraw the selection from its new bounds (dropping elements
			// that no longer exist) without re-announcing it.
			controller.RestoreSelection();
			UpdateSelectionChrome();
		}

		/// <summary>The status line of the shown picture.</summary>
		internal void ShowFrameStatus()
		{
			if (state?.Render is { Width: > 0, Height: > 0 } render)
				StatusText = string.Format(ResourceService.GetString(render.MayDifferFromProgram ? "WpfDesign.Status.RenderedDifferently" : "WpfDesign.Status.RenderedByHost"), BackendName, render.Width / Math.Max(1, render.Dpi), render.Height / Math.Max(1, render.Dpi));
		}

		/// <summary>Says why the picture stays behind the text that is being typed in the source.</summary>
		internal void ShowSourceIsUnfinished(string reason)
			=> StatusText = string.Format(ResourceService.GetString("WpfDesign.Status.SourceUnfinished"), reason);

		/// <summary>Whether the tab-order badge overlay is currently shown.</summary>
		public bool ShowTabOrder => controller.ShowTabOrder;

		/// <summary>Toggles the tab-order badges: a numbered badge near every visible element
		/// reporting a TabIndex (<c>WpfSurfaceHostService.BuildProperties</c> reflects it for every
		/// Control).</summary>
		public void SetTabOrderMode(bool show) => controller.SetTabOrderMode(show);

		#region Selection

		internal DesignerElementNode? SelectedNode => NodeById(controller.SelectedElementName);
		internal bool SnapToGrid => controller.SnapToGrid;
		internal bool SnapToGuides => controller.SnapToGuides;
		internal double GridCellSizeForDrag => controller.GridCellSize;

		/// <summary>The node with this <see cref="DesignerElementNode.Id"/> (falling back to a tree
		/// path, which is the same thing for every WPF element but a header group), or null.</summary>
		DesignerElementNode? NodeById(string? id)
		{
			if (id == null || state?.Tree is not { } tree)
				return null;
			return FindNode(tree, node => node.Id == id) ?? FindNode(tree, node => node.Path == id);
		}

		static DesignerElementNode? FindNode(DesignerElementNode node, Func<DesignerElementNode, bool> match)
		{
			if (match(node))
				return node;
			foreach (var child in node.Children)
			{
				if (FindNode(child, match) is { } found)
					return found;
			}
			return null;
		}

		/// <summary>The canvas changed the selection (click, Ctrl-click, marquee, drag start).</summary>
		void OnCanvasSelectionChanged()
		{
			NotifySelectionChanged();
			UpdateSelectionChrome();
		}

		/// <summary>Everything that follows the selection: the Grid guides of a selected Grid, the
		/// ContextMenu tray and the "Type Here" hotspot.</summary>
		void UpdateSelectionChrome()
		{
			RefreshGridGuides(SelectedNode);
			UpdateContextMenuTray();
			UpdateMenuTypeHereHotspot();
			suggestedActions.Update(controller.SelectedNames.Count == 1 && SelectedNode is { } node && node.Id != RootElementId ? node : null);
			PlaceSuggestedActions();
			PlaceOutlines();
			LayoutTextEditor();
			LayoutRichTextEditor();
		}

		/// <summary>Re-places the extension-layer chrome after a zoom, fit, pan or new frame.</summary>
		void LayoutExtensions()
		{
			if (contextMenuTray.Visibility == Visibility.Visible)
				PlaceContextMenuTray();
			if (menuTypeHereHotspot.Visibility == Visibility.Visible)
				PlaceMenuTypeHereHotspot();
			PlaceSuggestedActions();
			PlaceOutlines();
			LayoutTextEditor();
			LayoutRichTextEditor();
		}

		/// <summary>An Image without a source draws nothing, so one could neither see nor find it: it has a thin gray outline, as in
		/// the designer's earlier in-process surface. So have a MediaElement and a WindowsFormsHost that draws nothing, with their names or that of the control.</summary>
		void PlaceOutlines()
		{
			var images = new List<DesignerElementNode>();
			if (state?.Tree is { } root)
				CollectUndrawn(root, images, showsWindowsForms);
			while (outlines.Count > images.Count)
			{
				ExtensionLayer.Children.Remove(outlines[^1]);
				outlines.RemoveAt(outlines.Count - 1);
			}
			while (outlines.Count < images.Count)
			{
				var outline = new Border { BorderBrush = outlineBrush, BorderThickness = new Thickness(1), IsHitTestVisible = false, ClipToBounds = true };
				outlines.Add(outline);
				ExtensionLayer.Children.Insert(0, outline);
			}
			for (var i = 0; i < images.Count; i++)
			{
				var start = DesignToContentPoint(images[i].X, images[i].Y);
				var end = DesignToContentPoint(images[i].X + images[i].Width, images[i].Y + images[i].Height);
				var name = images[i].Type == nameof(Image) ? null : images[i].Children.FirstOrDefault()?.Type ?? images[i].Type;
				if ((outlines[i].Child as TextBlock)?.Text != name)
					outlines[i].Child = name == null ? null : new TextBlock {
						Text = name, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
					};
				outlines[i].Width = end.X - start.X;
				outlines[i].Height = end.Y - start.Y;
				Canvas.SetLeft(outlines[i], start.X);
				Canvas.SetTop(outlines[i], start.Y);
			}
		}

		/// <summary>The Images, MediaElements and WindowsFormsHosts that the host does not draw. Only OpenAvalon draws a Windows Forms control: Microsoft's
		/// is a window of its own, which a page that is not in a window does not have.</summary>
		internal static void CollectUndrawn(DesignerElementNode node, List<DesignerElementNode> undrawn, bool showsWindowsForms)
		{
			if (node.IsVisible && node.IsDesignTimeHidden != true && node.Width > 0 && node.Height > 0
				&& (node.Type == nameof(Image) && node.Properties.FirstOrDefault(property => property.Name == nameof(Image.Source)) is { IsNull: true }
					|| node.Type == nameof(MediaElement)
					|| node.Type == WindowsFormsHost && !(showsWindowsForms && node.Children.Count > 0)))
				undrawn.Add(node);
			foreach (var child in node.Children)
				CollectUndrawn(child, undrawn, showsWindowsForms);
		}

		const string WindowsFormsHost = "WindowsFormsHost";
		readonly bool showsWindowsForms;

		/// <summary>Says whether the project uses Windows Forms, without which it has no WindowsFormsHost.</summary>
		internal Func<bool>? UsesWindowsForms;

		/// <summary>Beside the top right corner of the element, but not outside the design, where it could not be reached.</summary>
		void PlaceSuggestedActions()
		{
			if (suggestedActions.Glyph.Visibility != Visibility.Visible || SelectedNode is not { } node || state?.Tree is not { } root)
				return;
			var corner = DesignToContentPoint(node.X + node.Width, node.Y);
			var origin = DesignToContentPoint(root.X, root.Y);
			var end = DesignToContentPoint(root.X + root.Width, root.Y + root.Height);
			var size = suggestedActions.Glyph.Width;
			// Clear of the resize handle at the corner.
			Canvas.SetLeft(suggestedActions.Glyph, Math.Max(origin.X, Math.Min(corner.X + 8, end.X - size)));
			Canvas.SetTop(suggestedActions.Glyph, Math.Max(origin.Y, Math.Min(corner.Y + 4, end.Y - size)));
		}

		public event EventHandler? SelectionChanged;
		/// <summary>Raised for F2 after the canvas has confirmed that an element is selected. The
		/// view owns the modal name editor and keeps this bitmap-only control free of shell UI.</summary>
		public event EventHandler? RenameRequestedByUser;

		void RequestRename() => RenameRequestedByUser?.Invoke(this, EventArgs.Empty);

		/// <summary>Raises <see cref="SelectionChanged"/> and round-trips the new selection to the
		/// child (<c>design/select</c>) so a collapsed <c>Expander</c> ancestor of the selection
		/// temporarily expands - Blend's "select inside a collapsed Expander" behavior (see
		/// <c>WpfSurfaceHostService.Select</c>). Every selection change goes through this; the
		/// re-render it may trigger goes through <see cref="Show"/>, which restores the selection
		/// without raising it again, so there is no recursion.
		///
		/// Nobody waits for the answer. A no-op response (no <c>Render</c> payload - most selections touch no
		/// Expander) is deliberately NOT passed to <see cref="Show"/>. Any failure is swallowed - this is a
		/// design-time convenience affordance, never something a selection change should be broken by.</summary>
		void NotifySelectionChanged()
		{
			SelectionChanged?.Invoke(this, EventArgs.Empty);
			// A dead or still-reopening child cannot expand anything; the selection itself is already resolved
			// from the IDE's tree.
			if (state != null && client.IsAlive && !client.IsRecovering)
				_ = SelectInHostAsync(++selectRequest);
		}

		int selectRequest;
		// Frames shown so far: a frame that had to wait is dropped when a newer one came first.
		int shownFrames;

		const int MaximumRealFrameTries = 6;
		int realFrameTries;

		/// <summary>The host showed a replacement, because the GPU was slow: asks for the real frame after 2, 4, 8 ... s, until a
		/// newer frame is shown.</summary>
		async Task AskForRealFrameAsync(int temporaryFrame)
		{
			try {
				while (realFrameTries < MaximumRealFrameTries) {
					await Task.Delay(TimeSpan.FromSeconds(1 << ++realFrameTries));
					var done = false;
					await RunInTurnAsync(async () => {
						done = closed || temporaryFrame != shownFrames;
						if (done || state == null || !client.IsAlive || client.IsRecovering)
							return false;
						var newState = await client.SelectAsync(Version, controller.SelectedElementName);
						EnsureOpen();
						if (newState.Render == null)
							return false;
						done = true;
						newState.Tree ??= state?.Tree;
						RunAfterDrag(() => {
							if (temporaryFrame == shownFrames)
								Show(newState);
						});
						return true;
					});
					if (done)
						return;
				}
			} catch (Exception) {
				// The next change brings the real frame too.
			}
		}

		async Task SelectInHostAsync(int request)
		{
			try {
				await RunInTurnAsync(async () => {
					// Only the last of several quick selections matters.
					if (request != selectRequest || state == null || !client.IsAlive || client.IsRecovering)
						return false;
					var newState = await client.SelectAsync(Version, controller.SelectedElementName);
					EnsureOpen();
					if (newState.Render == null)
						return false;
					var frame = shownFrames;
					RunAfterDrag(() => {
						if (frame == shownFrames)
							ShowSelectionFrame(newState);
					});
					return true;
				});
			} catch (Exception) {
				// Best-effort design-time affordance - see NotifySelectionChanged.
			}
		}

		void ShowSelectionFrame(DesignerSessionState newState)
		{
			// design/select is normally an incremental response.  When selecting inside a
			// collapsed Expander it includes a new frame, but the host need not repeat
			// the unchanged design tree.  Replacing the full state with that frame-only
			// response made Show() index an empty tree and drop the very selection that
			// initiated the call (notably after undo/redo, when a render is common).
			newState.Tree ??= state?.Tree;
			Show(newState);
			// Show() reapplies the controller selection against the newly committed tree.
			// The first notification occurred before this incremental frame arrived;
			// it can therefore have given Properties an adapter from the pre-update controller (or
			// none at all after undo/redo). Notify again only after Show has made the new
			// tree and selection authoritative.
			SelectionChanged?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>Called after an actual accepted mutation (bounds/add/delete/rename/property
		/// edit) commits and renders - distinct from <see cref="SelectionChanged"/>, which also
		/// fires for a plain selection. <c>WpfViewContent</c> uses this, not
		/// <see cref="DesignerSessionState.Version"/> comparisons, to decide when to mark the file
		/// dirty: every mutation RPC echoes back the caller's own version unchanged.
		/// The view's task completes when it has the new text; the next edit waits for it. It must do its synchronous part, such as
		/// the outline, before the first await.</summary>
		internal Func<DesignerSessionState, Task>? DocumentCommitted { get; set; }

		/// <summary>Asked on the dispatcher thread before every edit: makes the designer the view that saves the file and
		/// returns null, or returns why the edit must not be made now.</summary>
		internal Func<string?>? PrepareEdit { get; set; }

		/// <summary>Asked before an event is bound: finds or creates its method in the code, or throws with the reason why
		/// there can be none.</summary>
		internal Func<DesignerEventInfo, WpfEventMethod>? CreateEventMethod { get; set; }

		WpfEventMethod? EventMethodOf(DesignerEventInfo @event)
		{
			try {
				return CreateEventMethod?.Invoke(@event);
			} catch {
				// The box of the event still shows the refused name.
				_ = Dispatcher.BeginInvoke(() => { if (!closed) NotifyPropertiesPadSelectionChanged(); });
				throw;
			}
		}

		/// <summary>The currently selected element's id (its tree path), or null.</summary>
		public string? SelectedElementId => controller.SelectedElementName;

		/// <summary>Every selected element's id, primary first.</summary>
		public IReadOnlyList<string> SelectedElementIds => controller.SelectedNames;

		/// <summary>The current element tree, ready to hand straight to
		/// <see cref="DocumentOutlineControl.SetRoot"/> - WPF's DDP shape already IS the tree the
		/// Outline pad wants.</summary>
		public DesignerElementNode? OutlineRoot => state?.Tree;

		/// <summary>Selects an element by id, or clears the selection when <paramref name="id"/>
		/// is null. The empty string is NOT "no selection" - it is the document root's own id, so
		/// passing it selects the Window/UserControl itself.</summary>
		public void SelectElementId(string? id)
		{
			// A preceding incremental host response (for example after redo followed by
			// design/select) may have updated the displayed frame without repopulating the
			// controller's lookup table.  Programmatic selection is addressed by the current
			// session tree, so make that tree authoritative before RestoreSelection consults
			// its index.
			if (state != null)
				controller.ApplySnapshot(state);
			controller.RestoreSelection(id == null ? Array.Empty<string>() : new[] { NodeById(id)?.Id ?? id });
			MarkChosenSelection();
			NotifySelectionChanged();
			UpdateSelectionChrome();
		}

		/// <summary>Sets the multi-selection to exactly the named elements (by
		/// <see cref="DesignerElementNode.Name"/>, resolved via <see cref="FindNodeByName"/>), the
		/// first becoming the primary. Unresolvable names are skipped.</summary>
		public void SetMultiSelection(IReadOnlyList<string> names)
		{
			controller.RestoreSelection(names
				.Select(FindNodeByName)
				.Where(node => node != null)
				.Select(node => node!.Id)
				.ToList());
			MarkChosenSelection();
			NotifySelectionChanged();
			UpdateSelectionChrome();
		}

		/// <summary>Sets the selection by current protocol ids. The Document Outline already owns
		/// ids (including unnamed elements), so resolving by display name here would lose rows.</summary>
		internal void SelectElementIds(IEnumerable<string> ids)
		{
			controller.RestoreSelection((ids ?? Array.Empty<string>())
				.Select(NodeById)
				.Where(node => node != null)
				.Select(node => node!.Id)
				.ToArray());
			MarkChosenSelection();
			NotifySelectionChanged();
			UpdateSelectionChrome();
		}

		/// <summary>Finds a node by its <c>x:Name</c> (depth-first), falling back to matching the
		/// TYPE name of an unnamed element - without it the document root (normally carrying no
		/// x:Name) is unreachable by name. First match wins; the root is visited first.</summary>
		public DesignerElementNode? FindNodeByName(string name)
			=> state?.Tree is { } tree
				? FindNode(tree, node => node.Name == name) ?? FindNode(tree, node => node.Name == null && node.Type == name)
				: null;

		#endregion

		#region Geometry probes

		/// <summary>The current selection's rendered bounds in screen coordinates, or null when
		/// nothing is selected (<c>od.wpf-designer.surface-geometry</c>).</summary>
		public Rect? ScreenBoundsOfSelected() => ScreenBoundsOf(SelectedNode);

		/// <summary>Screen-coordinate bounds of an arbitrary node by id, not just the selection
		/// (<c>od.wpf-designer.query-element-screen-bounds</c>).</summary>
		public Rect? ScreenBoundsOf(string? elementId) => ScreenBoundsOf(NodeById(elementId));

		Rect? ScreenBoundsOf(DesignerElementNode? node)
		{
			if (node == null || !IsVisible)
				return null;
			var topLeft = SurfacePointToScreen(node.X, node.Y);
			var bottomRight = SurfacePointToScreen(node.X + node.Width, node.Y + node.Height);
			// SurfacePointToScreen is correctly relative to the canvas, but LibreWPF can expose
			// that point in client coordinates while its portable presentation source is active.
			// DevFlow's raw pointer endpoints use Quartz screen coordinates, so calibrate both
			// corners against the native content origin just as the Toolbox bounds probe does.
			if (OperatingSystem.IsMacOS()
				&& Window.GetWindow(this) is { } window
				&& MacOSWindowOrigin.TryGetContentOrigin() is { } nativeOrigin)
			{
				var reportedOrigin = window.PointToScreen(new Point());
				var delta = new Vector(nativeOrigin.X - reportedOrigin.X, nativeOrigin.Y - reportedOrigin.Y);
				topLeft += delta;
				bottomRight += delta;
			}
			return new Rect(topLeft, bottomRight);
		}

		/// <summary>State of the real on-canvas text editor, exposed only for pointer-driven
		/// integration tests: screen coordinates, not just visible/focused booleans, because the
		/// tray/hotspot flow has a real class of bug where the editor is focused but mispositioned.</summary>
		internal object InlineEditorStatus {
			get {
				var center = textEditor.PointToScreen(
					new Point(textEditor.ActualWidth / 2, textEditor.ActualHeight / 2));
				return new {
					editing = textEditing,
					visible = textEditor.IsVisible,
					focused = textEditor.IsKeyboardFocusWithin,
					elementId = textEditElementId,
					propertyName = textEditPropertyName,
					text = textEditor.Text,
					screenCenterX = center.X,
					screenCenterY = center.Y
				};
			}
		}

		internal bool InputInlineEditor(string text, bool cancel)
		{
			if (!textEditing || !textEditor.IsKeyboardFocusWithin)
				return false;
			textEditor.SelectAll();
			textEditor.SelectedText = text;
			// Leave the caret after the typed text, as typing would; SelectedText keeps the
			// replacement selected, and a following Shift+Enter would otherwise replace it.
			textEditor.SelectionLength = 0;
			textEditor.CaretIndex = textEditor.Text.Length;
			textEditor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(textEditor),
				Environment.TickCount, cancel ? Key.Escape : Key.Enter) { RoutedEvent = Keyboard.KeyDownEvent });
			return true;
		}

		/// <summary>Read-only geometry for the ContextMenu tray's pointer-driven integration test.
		/// Production selection and editing still go through the actual WPF routed mouse events.</summary>
		internal object ContextMenuTrayStatus => new {
			visible = contextMenuTray.IsVisible,
			contextMenuId = contextMenuTrayRootId,
			items = contextMenuTrayItems.Children.OfType<FrameworkElement>().Select(item => {
				var center = item.PointToScreen(new Point(item.ActualWidth / 2, item.ActualHeight / 2));
				var elementId = item.Tag as string;
				var grip = elementId != null && contextMenuTrayReorderGrips.TryGetValue(elementId, out var g) ? g : null;
				var gripCenter = grip != null ? grip.PointToScreen(new Point(grip.ActualWidth / 2, grip.ActualHeight / 2)) : (Point?)null;
				return new {
					elementId,
					centerX = center.X,
					centerY = center.Y,
					reorderGripCenterX = gripCenter?.X,
					reorderGripCenterY = gripCenter?.Y
				};
			}).ToArray()
		};

		/// <summary>Read-only geometry for the top-level Menu "Type Here" hotspot's pointer-driven
		/// integration test.</summary>
		internal object MenuTypeHereHotspotStatus {
			get {
				var center = menuTypeHereHotspot.PointToScreen(
					new Point(menuTypeHereHotspot.ActualWidth / 2, menuTypeHereHotspot.ActualHeight / 2));
				return new { visible = menuTypeHereHotspot.IsVisible, menuId = menuTypeHereHotspotMenuId, centerX = center.X, centerY = center.Y };
			}
		}

		#endregion

		#region Grid row/column guides

		/// <summary>Re-queries and re-shows the Grid guides for the current selection - hidden
		/// when nothing/a non-Grid is selected.</summary>
		void RefreshGridGuides(DesignerElementNode? node)
		{
			var request = ++gridGuideRequest;
			// The guides of the same Grid stay until the answer is there; those of another one would be wrong.
			if (node == null || node.Type != "Grid" || state == null || gridGuideElementId != node.Id)
				SetGridGuideOverlay(null, default, Array.Empty<double>(), Array.Empty<double>());
			if (node is { Type: "Grid" } && state != null)
				Report(QueryGridGuidesAsync(request, node));
		}

		// Raised by every refresh, that is by every selection and frame: an older answer is dropped.
		int gridGuideRequest;

		async Task QueryGridGuidesAsync(int request, DesignerElementNode node)
			=> await RunInTurnAsync(async () => {
				if (request != gridGuideRequest)
					return false;
				var guides = await client.QueryGridGuidesAsync(Version, node.Id);
				EnsureOpen();
				RunAfterDrag(() => {
					if (request != gridGuideRequest)
						return;
					if (!guides.Accepted)
						SetGridGuideOverlay(null, default, Array.Empty<double>(), Array.Empty<double>());
					else
						SetGridGuideOverlay(node.Id, new Rect(node.X, node.Y, node.Width, node.Height),
							guides.RowTracks.Select(t => t.Offset).ToArray(),
							guides.ColumnTracks.Select(t => t.Offset).ToArray());
				});
				return true;
			});

		/// <summary>Shows the dividers between the given track start offsets. The canvas takes
		/// boundary offsets (every track's start plus the far edge), so the Grid's own size is
		/// appended - a Grid with N rows gets N-1 interior dividers.</summary>
		void SetGridGuideOverlay(string? elementId, Rect gridRect, double[] rowOffsets, double[] colOffsets)
		{
			gridGuideElementId = elementId;
			gridGuideRect = gridRect;
			gridRowOffsets = rowOffsets;
			gridColOffsets = colOffsets;
			if (elementId == null)
			{
				SetGridGuides(null!, 0, 0, 0, 0, Array.Empty<double>(), Array.Empty<double>());
				return;
			}
			SetGridGuides(elementId, gridRect.X, gridRect.Y, gridRect.Width, gridRect.Height,
				rowOffsets.Length > 0 ? rowOffsets.Append(gridRect.Height).ToArray() : Array.Empty<double>(),
				colOffsets.Length > 0 ? colOffsets.Append(gridRect.Width).ToArray() : Array.Empty<double>());
		}

		/// <summary>Commits a divider drag: the row/column BEFORE the divider gets the size from its
		/// own start to the divider's new design position.</summary>
		void CommitGridGuide(bool isRow, int index, double position)
		{
			if (gridGuideElementId is not { } elementId || state == null)
				return;
			var offsets = isRow ? gridRowOffsets : gridColOffsets;
			if (index < 0 || index >= offsets.Length)
				return;
			var trackStart = (isRow ? gridGuideRect.Y : gridGuideRect.X) + offsets[index];
			var newSize = Math.Max(1, position - trackStart);
			Report(EditElementsAsync(new[] { elementId }, async (version, ids) => await client.SetGridTrackSizeAsync(version, ids[0], isRow, index, newSize)));
		}

		/// <summary>Ctrl-clicking a highlighted insertion rail atomically splits its measured row;
		/// Ctrl+Shift-click does the same for a column.  The host owns child-cell adjustment so the
		/// client only ever submits the Grid-local coordinate the pointer identified.</summary>
		void CommitGridTrackSplit(bool isRow, double localPosition)
		{
			if (gridGuideElementId is not { } elementId || state == null)
				return;
			Report(EditElementsAsync(new[] { elementId }, async (version, ids) => await client.SplitGridTrackAsync(version, ids[0], isRow, localPosition)));
		}

		/// <summary>The host's answer to the last Outline move, for automation; null before one.</summary>
		internal DesignerSessionState? LastMoveResult { get; private set; }

		/// <summary>The Outline's drag and drop: moves an element into a container after one of its
		/// children (null = first) and keeps it selected under its new path id.</summary>
		internal void MoveInto(string elementId, string targetId, string? afterId)
			=> MoveInto(new[] { elementId }, targetId, afterId);

		/// <summary>Moves the selected Outline rows as one host transaction. The child validates the
		/// complete set before changing the document, so a multi-row drop cannot partially move.</summary>
		internal void MoveInto(IReadOnlyList<string> elementIds, string targetId, string? afterId)
		{
			LastMoveResult = null;
			if (state == null || elementIds == null || elementIds.Count == 0)
				return;
			var count = elementIds.Count;
			var named = elementIds.Append(targetId);
			// The Outline keeps the id from before the move, which now names another element (or none): select the new one.
			Report(EditElementsAsync(afterId == null ? named : named.Append(afterId),
				async (version, ids) => LastMoveResult = await client.MoveIntoAsync(version, ids.Take(count).ToArray(), ids[count], ids.ElementAtOrDefault(count + 1)),
				movesElements: true, select: result => result.MovedElementId == null ? null : new[] { result.MovedElementId }));
		}

		/// <summary>The host's answer to the last Outline Ctrl-drag copy, for automation; null before one.</summary>
		internal DesignerSessionState? LastCopyResult { get; private set; }

		/// <summary>The Outline's Ctrl-drag and drop: atomically clones an element into a container after
		/// one of its children (null = first), then selects the clone under its new path id.</summary>
		internal void CopyInto(string elementId, string targetId, string? afterId)
		{
			LastCopyResult = null;
			if (state == null)
				return;
			var named = new[] { elementId, targetId };
			Report(EditElementsAsync(afterId == null ? named : named.Append(afterId),
				async (version, ids) => LastCopyResult = await client.CloneIntoAsync(version, ids[0], ids[1], ids.ElementAtOrDefault(2)),
				movesElements: true, select: result => result.CreatedElementIds.Count == 0 ? null : result.CreatedElementIds.Take(1).ToArray()));
		}

		/// <summary>The Outline's eye/lock toggles: sets or clears <c>d:IsHidden</c>/<c>d:IsLocked</c>.</summary>
		internal void SetDesignTimeFlag(string elementId, string flag, bool value)
		{
			if (state == null)
				return;
			Report(EditElementsAsync(new[] { elementId }, async (version, ids) => await client.SetDesignTimeFlagAsync(version, ids[0], flag, value)));
		}

		static (bool IsRow, string Unit)? ParseGridUnitCommand(string command) => DesignerStandardCommands.GridUnit(command);

		/// <summary>The row or column of the single selected Grid that contains the point the context
		/// menu was opened at, from the snapshot's measured tracks; null if there is none.</summary>
		(string GridId, int Index, string? Unit)? GridTrackAtContextPoint(bool isRow)
		{
			if (ContextMenuDesignPoint is not { } point || controller.SelectedNames.Count != 1
				|| NodeById(controller.SelectedNames[0]) is not { Type: "Grid", GridTracks: { } tracks } grid)
				return null;
			if (point.X < grid.X || point.X >= grid.X + grid.Width || point.Y < grid.Y || point.Y >= grid.Y + grid.Height)
				return null;
			var local = isRow ? point.Y - grid.Y : point.X - grid.X;
			var list = isRow ? tracks.RowTracks : tracks.ColumnTracks;
			var index = list.FindIndex(track => local >= track.Offset && local < track.Offset + track.Size);
			return index < 0 ? null : (grid.Id, index, list[index].Unit);
		}

		void CommitGridTrackUnit(bool isRow, string unit)
		{
			if (GridTrackAtContextPoint(isRow) is not { } track || state == null)
				return;
			Report(EditElementsAsync(new[] { track.GridId }, async (version, ids) => await client.SetGridTrackUnitAsync(version, ids[0], isRow, track.Index, unit)));
		}

		#endregion

		#region Inline text editing

		/// <summary>The element's Text/Content property, if it holds a plain string value safe to
		/// edit inline - "Text" is preferred (TextBlock/TextBox/etc.), then "Content", then the
		/// string "Header" of a MenuItem (the WPF counterpart of a WinForms menu-strip item).
		/// Deliberately not every HeaderedControl: TabItem, TreeViewItem, Expander and GroupBox have
		/// distinct editing semantics. Returns null when none applies, e.g. a layout panel.</summary>
		static string? ResolveTextPropertyName(DesignerElementNode? node)
		{
			if (node == null)
				return null;
			bool IsEditableString(DesignerPropertyInfo p) => !p.IsReadOnly && p.Kind == "String";
			if (node.Properties.FirstOrDefault(p => p.Name == "Text" && IsEditableString(p)) != null)
				return "Text";
			if (node.Properties.FirstOrDefault(p => p.Name == "Content" && IsEditableString(p)) != null)
				return "Content";
			if (node.Type == "MenuItem"
				&& node.Properties.FirstOrDefault(p => p.Name == "Header" && IsEditableString(p)) != null)
				return "Header";
			return null;
		}

		void OnElementDoubleClicked(ElementDoubleClickInfo? info)
		{
			var hitNode = info != null ? NodeById(info.Name) : null;
			// MenuItem is rendered inside its Menu's fallback/host visual, which commonly wins the
			// child-side hit test. When the user has explicitly selected a MenuItem, retain that
			// intent for a double-click so Header remains editable.
			if (ResolveTextPropertyName(hitNode) == null && SelectedNode?.Type == "MenuItem")
				hitNode = SelectedNode;
			var richText = hitNode?.Properties.FirstOrDefault(property => property.EditorKind == "RichText" && property.RichTextRuns != null);
			var textProperty = hitNode?.Properties.FirstOrDefault(property => property.Name == "Text");
			if (richText != null && textProperty?.ShouldSerialize != true) {
				BeginRichTextEdit(hitNode!.Id, new Rect(hitNode.X, hitNode.Y, hitNode.Width, hitNode.Height), richText.RichTextRuns!);
				return;
			}
			var isRoot = hitNode != null && ReferenceEquals(hitNode, state?.Tree);
			var defaultEvent = hitNode == null ? null : WpfDefaultEvent.Of(hitNode.Events.Select(@event => @event.Name), isRoot);
			if (hitNode != null && !WpfDefaultEvent.ComesBeforeText(hitNode.Type, defaultEvent, isRoot) && ResolveTextPropertyName(hitNode) is { } propertyName)
			{
				var currentValue = hitNode.Properties.First(p => p.Name == propertyName).Value;
				BeginInlineEdit(hitNode.Id, propertyName, new Rect(hitNode.X, hitNode.Y, hitNode.Width, hitNode.Height), currentValue);
				// The in-process InPlaceEditor offered Shift+Enter line breaks for TextBlock text.
				textEditAcceptsNewlines = propertyName == "Text" && hitNode.Type == "TextBlock";
				textEditor.ToolTip = textEditAcceptsNewlines ? InlineTextEditKeys.MultilineToolTip : null;
				return;
			}
			// The design root (a double-click on its body or on the IDE-drawn window title bar)
			// opens its Loaded handler, as Visual Studio's designer does: bind Loaded="<Name>_Loaded"
			// if unbound, then create or find the code-behind method through the same path the
			// Properties pad's Events view uses. A Button (Click), a Slider or a ListBox opens the
			// handler of its default event in the same way.
			if (hitNode != null && defaultEvent != null)
				new WpfSurfaceElementPropertyAdapter(client, hitNode, PropertyEditQueueOf(hitNode), EventMethodOf).BindEvent(defaultEvent);
		}

		Button RichTextTool(string text, string toolTip, Action action)
		{
			var button = new Button {
				Content = text, ToolTip = toolTip, MinWidth = 26, Padding = new Thickness(4, 1, 4, 1),
				FontWeight = text == "B" ? FontWeights.Bold : FontWeights.Normal,
				FontStyle = text == "I" ? FontStyles.Italic : FontStyles.Normal
			};
			button.Click += (_, _) => {
				action();
				richTextEditor.Focus();
			};
			return button;
		}

		/// <summary>Shows the inline editor over the given design rect, pre-filled with
		/// <paramref name="text"/>.</summary>
		void BeginInlineEdit(string elementId, string propertyName, Rect designRect, string? text)
		{
			textEditAcceptsNewlines = false;
			textEditor.ToolTip = null;
			textEditIsAnchored = false;
			textEditNewItemParentId = null;
			textEditNewItemContainerType = null;
			textEditElementId = elementId;
			textEditPropertyName = propertyName;
			textEditRect = designRect;
			OpenTextEditor(text);
		}

		void OpenTextEditor(string? text)
		{
			textEditing = true;
			textEditSession++;
			textEditTarget = elements.Take(textEditNewItemParentId ?? textEditElementId ?? RootElementId);
			textEditor.Text = textEditBefore = text ?? "";
			textEditor.Visibility = Visibility.Visible;
			LayoutTextEditor();
			textEditor.Focus();
			textEditor.SelectAll();
		}

		void BeginRichTextEdit(string elementId, Rect designRect, IReadOnlyList<DesignerRichTextRun> runs)
		{
			if (textEditing)
				EndInlineEdit(commit: true);
			richTextEditing = true;
			richTextElementId = elementId;
			richTextTarget = elements.Take(elementId);
			richTextEditRect = designRect;
			richTextEditor.Document = new FlowDocument { PagePadding = new Thickness(4) };
			var paragraph = new Paragraph { Margin = new Thickness(0) };
			richTextEditor.Document.Blocks.Add(paragraph);
			foreach (var value in runs)
				paragraph.Inlines.Add(CreateRichTextRun(value));
			richTextBefore = ExtractRichTextRuns();
			richTextOverlay.ToolTip = "Enter commits; Shift+Enter inserts a line break; Esc cancels.";
			richTextOverlay.Visibility = Visibility.Visible;
			LayoutRichTextEditor();
			richTextEditor.Focus();
			richTextEditor.SelectAll();
		}

		static Run CreateRichTextRun(DesignerRichTextRun value)
		{
			var run = new Run(value.Text ?? "");
			if (value.Bold) run.FontWeight = FontWeights.Bold;
			if (value.Italic) run.FontStyle = FontStyles.Italic;
			if (!String.IsNullOrWhiteSpace(value.FontFamily)) run.FontFamily = new FontFamily(value.FontFamily);
			if (Double.IsFinite(value.FontSize) && value.FontSize > 0) run.FontSize = value.FontSize;
			if (!String.IsNullOrWhiteSpace(value.Foreground))
				run.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value.Foreground)!);
			if (value.Underline || value.Strikethrough) {
				var decorations = new TextDecorationCollection();
				if (value.Underline) decorations.Add(TextDecorations.Underline[0]);
				if (value.Strikethrough) decorations.Add(TextDecorations.Strikethrough[0]);
				run.TextDecorations = decorations;
			}
			return run;
		}

		void LayoutRichTextEditor()
		{
			if (!richTextEditing)
				return;
			var scale = ViewportScale;
			var origin = DesignToContentPoint(richTextEditRect.X, richTextEditRect.Y);
			// All of the bar can be reached, also above a short text at the right edge.
			richTextTools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			richTextOverlay.Width = Math.Max(richTextTools.DesiredSize.Width + 2, richTextEditRect.Width * scale);
			Canvas.SetLeft(richTextOverlay, ExtensionLayer.Parent is FrameworkElement { ActualWidth: > 0 } canvas
				? Math.Min(origin.X, Math.Max(0, canvas.ActualWidth - richTextOverlay.Width)) : origin.X);
			Canvas.SetTop(richTextOverlay, origin.Y);
			richTextOverlay.Height = Math.Max(100, richTextEditRect.Height * scale + 30);
			richTextEditor.FontSize = 14 * scale;
		}

		void OnRichTextEditorKeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Escape) {
				EndRichTextEdit(commit: false);
				e.Handled = true;
			} else if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) {
				EndRichTextEdit(commit: true);
				e.Handled = true;
			}
		}

		void OnRichTextEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			Dispatcher.BeginInvoke(new Action(() => {
				if (richTextEditing && !richTextOverlay.IsKeyboardFocusWithin)
					EndRichTextEdit(commit: true);
			}));
		}

		void ApplyRichTextFontSize(string? text)
		{
			if (Double.TryParse(text, out var value) && Double.IsFinite(value) && value > 0)
				richTextEditor.Selection.ApplyPropertyValue(TextElement.FontSizeProperty, value);
		}

		void ToggleStrikethrough()
		{
			var decorations = richTextEditor.Selection.GetPropertyValue(Inline.TextDecorationsProperty) as TextDecorationCollection;
			var hasStrike = decorations?.Any(item => item.Location == TextDecorationLocation.Strikethrough) == true;
			var updated = new TextDecorationCollection(decorations ?? new TextDecorationCollection());
			if (hasStrike) updated.Remove(updated.First(item => item.Location == TextDecorationLocation.Strikethrough));
			else updated.Add(TextDecorations.Strikethrough[0]);
			richTextEditor.Selection.ApplyPropertyValue(Inline.TextDecorationsProperty, updated.Count == 0 ? null : updated);
		}

		void EndRichTextEdit(bool commit)
		{
			if (!richTextEditing)
				return;
			var elementId = richTextElementId;
			var target = richTextTarget;
			if (commit)
				RichTextRuns.CompleteTyping(richTextEditor);
			var runs = commit ? ExtractRichTextRuns() : null;
			if (commit && runs == null) {
				// Pasting an inline graph (for example a Hyperlink) must never turn into a
				// successful-looking no-op or a destructive flattened save.  Keep the editor
				// open so the user can remove it or cancel with Esc.
				richTextOverlay.ToolTip = "This content cannot be saved as direct formatted text. Remove it or press Esc to cancel.";
				return;
			}
			richTextEditing = false;
			richTextElementId = null;
			richTextOverlay.Visibility = Visibility.Collapsed;
			if (!commit || state == null || elementId == null || runs == null || richTextBefore != null && RichTextRuns.AreEqual(runs, richTextBefore))
				return;
			Report(EditElementsAsync(new[] { target }, async (version, ids) => await client.SetRichTextAsync(version, ids[0], runs)));
		}

		List<DesignerRichTextRun>? ExtractRichTextRuns()
		{
			var result = new List<DesignerRichTextRun>();
			// A paragraph boundary is not representable by the direct-Run wire contract.
			// Refuse rather than joining paragraphs and changing visible text.
			if (richTextEditor.Document.Blocks.Count != 1)
				return null;
			foreach (var block in richTextEditor.Document.Blocks) {
				if (block is not Paragraph paragraph)
					return null;
				foreach (var inline in paragraph.Inlines) {
					// Shift+Enter creates a LineBreak in a WPF RichTextBox.  The portable
					// direct-Run protocol represents it as a newline character, which has
					// the same TextBlock rendering and remains editable on the next pass.
					if (inline is LineBreak) {
						result.Add(new DesignerRichTextRun { Text = Environment.NewLine });
						continue;
					}
					if (inline is not Run run) return null;
					if (HasUnsupportedRichTextLocalValue(run) || HasLocalValue(run, TextElement.ForegroundProperty) && run.Foreground is not SolidColorBrush)
						return null;
					var hasWeight = HasLocalValue(run, TextElement.FontWeightProperty);
					var hasStyle = HasLocalValue(run, TextElement.FontStyleProperty);
					var hasDecorations = HasLocalValue(run, Inline.TextDecorationsProperty);
					var hasForeground = HasLocalValue(run, TextElement.ForegroundProperty);
					var hasFamily = HasLocalValue(run, TextElement.FontFamilyProperty);
					var hasSize = HasLocalValue(run, TextElement.FontSizeProperty);
					var decorations = run.TextDecorations;
					if (hasWeight && run.FontWeight != FontWeights.Bold || hasStyle && run.FontStyle != FontStyles.Italic
						|| hasDecorations && decorations?.Any(item => item.Location is not TextDecorationLocation.Underline and not TextDecorationLocation.Strikethrough || item.Pen != null) == true)
						return null;
					result.Add(new DesignerRichTextRun {
						Text = run.Text ?? "", Bold = hasWeight && run.FontWeight == FontWeights.Bold,
						Italic = hasStyle && run.FontStyle == FontStyles.Italic,
						Underline = hasDecorations && decorations?.Any(item => item.Location == TextDecorationLocation.Underline) == true,
						Strikethrough = hasDecorations && decorations?.Any(item => item.Location == TextDecorationLocation.Strikethrough) == true,
						Foreground = hasForeground ? (run.Foreground as SolidColorBrush)?.Color.ToString() ?? "" : "",
						FontFamily = hasFamily ? run.FontFamily?.Source ?? "" : "",
						FontSize = hasSize ? run.FontSize : Double.NaN
					});
				}
			}
			return RichTextRuns.WithoutEmpty(result);
		}

		static bool HasLocalValue(DependencyObject element, DependencyProperty property)
			=> element.ReadLocalValue(property) != DependencyProperty.UnsetValue;

		static bool HasUnsupportedRichTextLocalValue(Run run)
		{
			var locals = run.GetLocalValueEnumerator();
			while (locals.MoveNext())
				// Typing marks the text with the language of the keyboard, which the page does not need.
				if (locals.Current.Property.Name is not "Language" and not "Text" and not "FontWeight" and not "FontStyle" and not "TextDecorations" and not "Foreground" and not "FontFamily" and not "FontSize")
					return true;
			return false;
		}

		void LayoutTextEditor()
		{
			if (!textEditing)
				return;
			if (textEditIsAnchored)
			{
				Canvas.SetLeft(textEditor, anchoredTextEditRect.X);
				Canvas.SetTop(textEditor, anchoredTextEditRect.Y);
				textEditor.Width = anchoredTextEditRect.Width;
				textEditor.Height = anchoredTextEditRect.Height;
				textEditor.FontSize = 14;
				return;
			}
			var scale = ViewportScale;
			var origin = DesignToContentPoint(textEditRect.X, textEditRect.Y);
			Canvas.SetLeft(textEditor, origin.X);
			Canvas.SetTop(textEditor, origin.Y);
			textEditor.Width = Math.Max(1, textEditRect.Width * scale);
			textEditor.Height = Math.Max(1, textEditRect.Height * scale);
			textEditor.FontSize = 14 * scale;
		}

		/// <summary>Places the editor over an extension-layer visual (a tray row or hotspot).</summary>
		void AnchorTextEditor(FrameworkElement anchorVisual)
		{
			// The re-arm path calls this right after the tray/hotspot was rebuilt or moved: without
			// a layout pass, TranslatePoint/ActualWidth still report the pre-arrange (0,0)/zero-size
			// state and the editor jumps to the layer's origin instead of following its anchor.
			ExtensionLayer.UpdateLayout();
			var origin = anchorVisual.TranslatePoint(new Point(0, 0), ExtensionLayer);
			anchoredTextEditRect = new Rect(origin.X, origin.Y,
				Math.Max(48, anchorVisual.ActualWidth), Math.Max(20, anchorVisual.ActualHeight));
			textEditIsAnchored = true;
		}

		void BeginContextMenuTrayTextEdit(DesignerElementNode item, FrameworkElement itemVisual)
		{
			var header = item.Properties.FirstOrDefault(p => p.Name == "Header" && !p.IsReadOnly && p.Kind == "String");
			if (header == null)
				return;
			AnchorTextEditor(itemVisual);
			textEditNewItemParentId = null;
			textEditNewItemContainerType = null;
			textEditElementId = item.Id;
			textEditPropertyName = "Header";
			OpenTextEditor(header.Value);
		}

		/// <summary>Opens the "Type Here" editor for a brand-new item under
		/// <paramref name="parentId"/> (a Menu, ContextMenu, MenuItem, StatusBar or ToolBar),
		/// anchored over <paramref name="anchorVisual"/> - the tray's trailing slot or the hotspot.
		/// <paramref name="containerType"/> decides which RPC <see cref="EndInlineEdit"/> commits
		/// through (design/add-menu-item for Menu/ContextMenu/MenuItem, design/add-strip-item for
		/// StatusBar/ToolBar).</summary>
		void BeginNewMenuItemEdit(string parentId, string containerType, FrameworkElement anchorVisual)
		{
			AnchorTextEditor(anchorVisual);
			textEditElementId = null;
			textEditNewItemParentId = parentId;
			textEditNewItemContainerType = containerType;
			textEditPropertyName = containerType is "StatusBar" or "ToolBar" ? "Content" : "Header";
			OpenTextEditor("");
		}

		void OnTextEditorKeyDown(object sender, KeyEventArgs e)
		{
			switch (InlineTextEditKeys.Resolve(e.Key, Keyboard.Modifiers, textEditAcceptsNewlines))
			{
				case InlineTextEditKeyAction.Commit:
					EndInlineEdit(commit: true, reopenIfNewItem: true);
					e.Handled = true;
					break;
				case InlineTextEditKeyAction.Cancel:
					EndInlineEdit(commit: false);
					e.Handled = true;
					break;
				case InlineTextEditKeyAction.InsertNewline:
					var caret = textEditor.SelectionStart;
					textEditor.SelectedText = "\n";
					textEditor.SelectionLength = 0;
					textEditor.CaretIndex = caret + 1;
					e.Handled = true;
					break;
			}
		}

		void OnTextEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			if (textEditing)
				EndInlineEdit(commit: true);
		}

		/// <summary>Closes the inline editor, committing through the matching RPC.
		/// <paramref name="reopenIfNewItem"/> only matters for a "Type Here" slot committed via
		/// Enter - matching RemoteFormsDesignerControl.CommitTypeHere's re-arm, so typing several
		/// sibling items back-to-back needs no re-click between them.</summary>
		void EndInlineEdit(bool commit, bool reopenIfNewItem = false)
		{
			if (!textEditing)
				return;
			var text = textEditor.Text;
			var target = textEditTarget;
			var propertyName = textEditPropertyName!;
			var newItemParentId = textEditNewItemParentId;
			var newItemContainerType = textEditNewItemContainerType;
			var refreshContextMenuTray = textEditIsAnchored;
			// Empty/whitespace text is a no-op, matching WinForms' CommitTypeHere.
			var newText = commit && newItemParentId != null ? StripTypeHereCommit.Resolve(text, cancelled: false) : null;
			Action? beforeShow = refreshContextMenuTray ? () => contextMenuTrayRootId = null : null;
			if (newText != null && newItemContainerType != null && reopenIfNewItem && state != null)
			{
				// The editor stays for the next item, so that what the user types before the host has answered is not lost.
				textEditor.Text = "";
				Report(AddItemAndContinueAsync(textEditSession, AddNewItemAsync(target, newItemContainerType, newText, beforeShow)));
				return;
			}
			textEditing = false;
			textEditSession++;
			textEditAcceptsNewlines = false;
			textEditor.ToolTip = null;
			textEditIsAnchored = false;
			textEditElementId = null;
			textEditPropertyName = null;
			textEditNewItemParentId = null;
			textEditNewItemContainerType = null;
			textEditor.Visibility = Visibility.Collapsed;
			if (!commit || state == null || newItemParentId == null && text == textEditBefore)
				return;
			if (newItemParentId == null)
				Report(EditElementsAsync(new[] { target }, async (version, ids) => await client.SetPropertyAsync(version, ids[0], propertyName, text), beforeShow: beforeShow));
			else if (newText != null)
				Report(AddNewItemAsync(target, newItemContainerType, newText, beforeShow));
		}

		Task<DesignerSessionState?> AddNewItemAsync(DesignerElementReference container, string? containerType, string text, Action? beforeShow)
			=> EditElementsAsync(new[] { container }, async (version, ids) => containerType is "StatusBar" or "ToolBar"
				? await client.AddStripItemAsync(version, ids[0], text)
				: await client.AddMenuItemAsync(version, ids[0], text), beforeShow: beforeShow);

		/// <summary>Moves the still open "Type Here" editor to the slot behind the item that was just added.</summary>
		async Task AddItemAndContinueAsync(int session, Task<DesignerSessionState?> adding)
		{
			var accepted = false;
			try {
				accepted = await adding is { Accepted: true };
			} finally {
				if (!closed && textEditing && session == textEditSession)
				{
					// The tray/hotspot was just rebuilt - re-derive the trailing slot's new visual.
					var slot = !accepted ? null
						: contextMenuTrayContextMenuNode?.Id == textEditNewItemParentId && contextMenuTrayNewItemVisual != null ? contextMenuTrayNewItemVisual
						: menuTypeHereHotspotMenuId == textEditNewItemParentId && menuTypeHereHotspot.Visibility == Visibility.Visible ? menuTypeHereHotspot
						: null;
					if (slot != null)
					{
						AnchorTextEditor(slot);
						LayoutTextEditor();
					}
					// Refused, or no slot any more. Text typed meanwhile stays where the user can see it.
					else if (string.IsNullOrWhiteSpace(textEditor.Text))
						EndInlineEdit(commit: false);
				}
			}
		}

		#endregion

		#region ContextMenu tray and "Type Here" hotspot

		/// <summary>The element whose direct MenuItem children the tray should show: a selected
		/// ContextMenu (its top-level items) or a selected MenuItem (its own submenu, empty or not -
		/// the trailing "Type Here" slot is how a submenu gets its first item). A WPF submenu, like a
		/// ContextMenu, is a detached popup invisible to hit-testing; only the top-level Menu bar's
		/// own items render inline (see <see cref="UpdateMenuTypeHereHotspot"/>).</summary>
		DesignerElementNode? TrayContainerForSelection()
		{
			var selected = SelectedNode;
			return selected?.Type is "ContextMenu" or "MenuItem" ? selected : null;
		}

		void UpdateContextMenuTray()
		{
			var contextMenu = TrayContainerForSelection();
			if (contextMenu == null)
			{
				HideContextMenuTray();
				return;
			}
			if (contextMenuTrayRootId == contextMenu.Id && contextMenuTray.IsVisible)
			{
				PlaceContextMenuTray();
				return;
			}
			contextMenuTrayRootId = contextMenu.Id;
			contextMenuTrayItems.Children.Clear();
			contextMenuTrayReorderGrips.Clear();
			var menuItems = contextMenu.Children.Where(c => c.Type == "MenuItem").ToList();
			for (var i = 0; i < menuItems.Count; i++)
			{
				var child = menuItems[i];
				var header = child.Properties.FirstOrDefault(p => p.Name == "Header")?.Value ?? child.Name ?? "MenuItem";
				var row = new Grid();
				// Star, not Auto, for the text column: once every row is stretched to a shared
				// uniform Width below, a star column absorbs the extra width itself, so the grip
				// (Auto) always sits flush against the row's right edge.
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				var text = new TextBlock { Text = header, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 4, 8, 4) };
				Grid.SetColumn(text, 0);
				row.Children.Add(text);
				var grip = MakeReorderGrip();
				Grid.SetColumn(grip, 1);
				row.Children.Add(grip);
				var itemVisual = new Border { Background = Brushes.White, Child = row, Tag = child.Id };
				itemVisual.MouseEnter += (_, _) => itemVisual.Background = Brushes.AliceBlue;
				itemVisual.MouseLeave += (_, _) => itemVisual.Background = Brushes.White;
				itemVisual.MouseLeftButtonDown += (_, e) => {
					if (e.ClickCount == 2)
						BeginContextMenuTrayTextEdit(child, itemVisual);
					SelectElementId(child.Id);
					e.Handled = true;
				};
				var capturedIndex = i;
				grip.MouseLeftButtonDown += (_, e) => {
					trayReorderPending = true;
					trayReorderElementId = child.Id;
					trayReorderOriginalIndex = capturedIndex;
					trayReorderStartY = e.GetPosition(contextMenuTrayItems).Y;
					grip.CaptureMouse();
					ShowTrayInsertionLine(capturedIndex);
					e.Handled = true;
				};
				grip.MouseMove += (_, e) => {
					if (!trayReorderPending || trayReorderElementId != child.Id)
						return;
					var dragDelta = e.GetPosition(contextMenuTrayItems).Y - trayReorderStartY;
					ShowTrayInsertionLine(ComputeTrayReorderTargetIndex(dragDelta));
				};
				grip.MouseLeftButtonUp += (_, e) => {
					if (!trayReorderPending || trayReorderElementId != child.Id)
						return;
					trayReorderPending = false;
					grip.ReleaseMouseCapture();
					var dragDelta = e.GetPosition(contextMenuTrayItems).Y - trayReorderStartY;
					var targetIndex = ComputeTrayReorderTargetIndex(dragDelta);
					HideTrayInsertionLine();
					var delta = targetIndex - trayReorderOriginalIndex;
					var elementId = trayReorderElementId;
					trayReorderElementId = null;
					if (delta != 0)
						CommitMoveMenuItem(elementId, delta);
				};
				contextMenuTrayReorderGrips[child.Id] = grip;
				contextMenuTrayItems.Children.Add(itemVisual);
			}
			// One trailing "Type Here" slot after the real items, always present, so adding another
			// MenuItem never needs a separate command. Tagged "@type-here" (not a real element id)
			// so ContextMenuTrayStatus's test hook finds it the same way it finds real items. Not
			// reorderable, matching WinForms' own insertion cell.
			var typeHereVisual = new Border {
				Background = Brushes.White,
				Padding = new Thickness(14, 4, 32, 4),
				Cursor = Cursors.IBeam,
				ToolTip = "Type a name to add a new item; Enter keeps adding, Esc cancels.",
				Child = new TextBlock {
					Text = "Type Here", FontSize = 11, Foreground = Brushes.DimGray,
					VerticalAlignment = VerticalAlignment.Center
				},
				Tag = "@type-here"
			};
			typeHereVisual.MouseEnter += (_, _) => typeHereVisual.Background = Brushes.AliceBlue;
			typeHereVisual.MouseLeave += (_, _) => typeHereVisual.Background = Brushes.White;
			typeHereVisual.MouseLeftButtonDown += (_, e) => {
				BeginNewMenuItemEdit(contextMenu.Id, contextMenu.Type, typeHereVisual);
				e.Handled = true;
			};
			contextMenuTrayItems.Children.Add(typeHereVisual);
			contextMenuTrayNewItemVisual = typeHereVisual;
			contextMenuTrayContextMenuNode = contextMenu;
			// Uniform width across every row (including the "Type Here" slot), so the tray's right
			// edge and the grip column stay aligned regardless of header length.
			contextMenuTrayItems.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			var maxRowWidth = contextMenuTrayItems.Children.OfType<FrameworkElement>()
				.Select(c => c.DesiredSize.Width).DefaultIfEmpty(0.0).Max();
			foreach (var rowVisual in contextMenuTrayItems.Children.OfType<FrameworkElement>())
				rowVisual.Width = maxRowWidth;
			contextMenuTray.Visibility = Visibility.Visible;
			PlaceContextMenuTray();
		}

		/// <summary>The tray floats at the page's top-left corner, like the popup it stands in for.</summary>
		void PlaceContextMenuTray()
		{
			var origin = DesignToContentPoint(0, 0);
			Canvas.SetLeft(contextMenuTray, origin.X);
			Canvas.SetTop(contextMenuTray, origin.Y);
		}

		void HideContextMenuTray()
		{
			contextMenuTrayRootId = null;
			contextMenuTrayItems.Children.Clear();
			contextMenuTrayReorderGrips.Clear();
			contextMenuTrayNewItemVisual = null;
			contextMenuTrayContextMenuNode = null;
			contextMenuTray.Visibility = Visibility.Collapsed;
			trayReorderPending = false;
			trayReorderElementId = null;
		}

		static Border MakeReorderGrip() => new() {
			Width = 20,
			Background = Brushes.Transparent,
			Cursor = Cursors.SizeNS,
			ToolTip = "Drag to reorder",
			Child = new TextBlock {
				Text = "⋮⋮", // two vertical-dots glyphs side by side, a conventional drag-grip affordance
				FontSize = 12,
				Foreground = Brushes.Gray,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center
			}
		};

		/// <summary>Real (non-"Type Here") rows' top-to-bottom extents in
		/// <see cref="contextMenuTrayItems"/>'s own coordinate space - the axis-agnostic input
		/// <see cref="ReorderGestureCalculator"/> needs.</summary>
		List<(double Start, double Length)> TrayReorderableRowExtents()
			=> contextMenuTrayItems.Children.OfType<Border>()
				.Where(b => b.Tag is string tag && tag != "@type-here")
				.Select(b => (b.TranslatePoint(new Point(0, 0), contextMenuTrayItems).Y, b.ActualHeight))
				.ToList();

		int ComputeTrayReorderTargetIndex(double dragDelta)
		{
			var extents = TrayReorderableRowExtents();
			if (trayReorderOriginalIndex >= extents.Count)
				return trayReorderOriginalIndex;
			return ReorderGestureCalculator.ComputeTargetIndex(extents, trayReorderOriginalIndex, dragDelta);
		}

		void ShowTrayInsertionLine(int targetIndex)
		{
			var extents = TrayReorderableRowExtents();
			if (extents.Count == 0)
			{
				contextMenuTrayInsertionLine.Visibility = Visibility.Collapsed;
				return;
			}
			var y = targetIndex < extents.Count
				? extents[targetIndex].Start
				: extents[^1].Start + extents[^1].Length;
			contextMenuTrayInsertionLine.Margin = new Thickness(0, y - 1, 0, 0);
			contextMenuTrayInsertionLine.Visibility = Visibility.Visible;
		}

		void HideTrayInsertionLine() => contextMenuTrayInsertionLine.Visibility = Visibility.Collapsed;

		/// <summary>Commits one tray reorder (<c>design/move-element</c>), forcing a tray rebuild
		/// even though the selected container itself hasn't changed.</summary>
		void CommitMoveMenuItem(string elementId, int delta)
		{
			if (state == null)
				return;
			Report(EditElementsAsync(new[] { elementId }, async (version, ids) => await client.MoveElementAsync(version, ids[0], delta),
				movesElements: true, beforeShow: () => contextMenuTrayRootId = null));
		}

		/// <summary>Moves the single selected element to the front/back or one step
		/// forward/backward among its siblings (<c>design/set-z-order</c>).</summary>
		void CommitZOrder(string placement)
		{
			if (state == null || controller.SelectedNames.Count != 1)
				return;
			// Ids are tree paths: keep the moved element selected under its new id.
			Report(EditSelectionAsync(async (version, ids) => ids.Length != 1 ? null : await client.SetZOrderAsync(version, ids[0], placement),
				movesElements: true, select: result => result.MovedElementId == null ? null : new[] { result.MovedElementId }));
		}

		static (string Property, string Value)? ParseQuickPropertyCommand(string command)
		{
			if (!command.StartsWith("set:", StringComparison.Ordinal))
				return null;
			var separator = command.LastIndexOf(':');
			return separator <= "set:".Length ? null : (command.Substring(4, separator - 4), command.Substring(separator + 1));
		}

		/// <summary>A quick property applies to one selected element: Orientation only to a
		/// StackPanel, DockPanel.Dock only to a DockPanel's child, and the alignments to any non-root
		/// element. The value the element already has is disabled; Dock's current value is an
		/// attached property the snapshot does not carry, so every side stays enabled.</summary>
		bool CanSetQuickProperty(string property, string value)
		{
			if (state?.Tree == null || controller.SelectedNames.Count != 1 || NodeById(controller.SelectedNames[0]) is not { } node)
				return false;
			if (property == "DockPanel.Dock")
				return FindParent(state.Tree, node) is { Type: "DockPanel" };
			if (property == "Orientation" && node.Type != "StackPanel")
				return false;
			if (property != "Orientation" && node.Id == RootElementId)
				return false;
			return node.Properties.FirstOrDefault(p => p.Name == property) is { IsReadOnly: false } info && info.Value != value;
		}

		void CommitQuickProperty(string property, string value)
		{
			if (state == null || !CanSetQuickProperty(property, value))
				return;
			Report(EditSelectionAsync(async (version, ids) => ids.Length != 1 ? null : await client.SetPropertyAsync(version, ids[0], property, value)));
		}

		/// <summary>Wraps the selected siblings in a new Canvas/Grid/Viewbox and selects it.</summary>
		void CommitWrap(string containerType)
		{
			if (state == null || controller.SelectedNames.Count == 0)
				return;
			Report(EditSelectionAsync(async (version, ids) => ids.Length == 0 ? null : await client.WrapElementsAsync(version, ids, containerType),
				movesElements: true, select: result => result.CreatedElementId == null ? null : new[] { result.CreatedElementId }));
		}

		/// <summary>Removes the selected Grid/Canvas, keeping its children in place.</summary>
		void CommitUnwrap()
		{
			if (state == null || controller.SelectedNames.Count != 1)
				return;
			// The container is gone and its children's path ids changed; select nothing rather
			// than a neighbour that now occupies the old path.
			Report(EditSelectionAsync(async (version, ids) => ids.Length != 1 ? null : await client.UnwrapElementAsync(version, ids[0]),
				movesElements: true, select: _ => Array.Empty<string>()));
		}

		void CommitCreateEmpty(Func<long, string, CancellationToken, Task<DesignerSessionState>> create)
		{
			if (state == null || controller.SelectedNames.Count != 1)
				return;
			Report(EditSelectionAsync(async (version, ids) => ids.Length != 1 ? null : await create(version, ids[0], default)));
		}

		static bool IsHotspotContainerType(string? type) => type is "Menu" or "StatusBar" or "ToolBar";

		/// <summary>Positions the "Type Here" hotspot just past the LAST rendered child of a
		/// selected top-level Menu/StatusBar/ToolBar (or of the one containing the selection), or
		/// hides it. The container's OWN Width is not usable: a top-level bar stretches to its
		/// parent's width regardless of its items, which put the hotspot at the far edge of the
		/// window (outside the frame for an empty Menu). Coexists with the tray when a top-level
		/// MenuItem is selected: this adds a sibling, the tray adds the first item inside it.</summary>
		void UpdateMenuTypeHereHotspot()
		{
			var selected = SelectedNode;
			var container = IsHotspotContainerType(selected?.Type) ? selected : null;
			if (container == null && selected != null && state?.Tree != null
				&& FindParent(state.Tree, selected) is { } parent && IsHotspotContainerType(parent.Type))
			{
				container = parent;
			}
			if (container == null)
			{
				HideMenuTypeHereHotspot();
				return;
			}
			menuTypeHereHotspotMenuId = container.Id;
			menuTypeHereHotspotContainerType = container.Type;
			var rightEdge = container.Children.Count > 0
				? container.Children.Max(c => c.X + c.Width)
				: container.X;
			menuTypeHereHotspotDesignPoint = new Point(rightEdge, container.Y);
			menuTypeHereHotspotContainerLeft = container.X;
			menuTypeHereHotspotContainerRight = container.X + container.Width;
			menuTypeHereHotspot.Visibility = Visibility.Visible;
			PlaceMenuTypeHereHotspot();
			// A strip docked at the bottom (a StatusBar) can be below the visible canvas in a short
			// pane such as the split view, leaving its hotspot unreachable. Scroll to it then - but
			// ONLY then: scrolling for a hotspot that is already on screen moved the canvas between
			// the two clicks of a double-click on a menu item.
			Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => {
				if (menuTypeHereHotspot.IsVisible && menuTypeHereHotspot.ActualWidth > 0 && !IsInCanvasViewport(menuTypeHereHotspot))
					menuTypeHereHotspot.BringIntoView();
			}));
		}

		bool IsInCanvasViewport(FrameworkElement element)
		{
			DependencyObject node = element;
			while (node != null && node is not ScrollViewer)
				node = VisualTreeHelper.GetParent(node);
			if (node is not ScrollViewer scroller || !scroller.IsVisible)
				return true;   // nothing to scroll
			var bounds = element.TransformToAncestor(scroller).TransformBounds(new Rect(element.RenderSize));
			return bounds.Top >= 0 && bounds.Left >= 0
				&& bounds.Bottom <= scroller.ViewportHeight + 0.5 && bounds.Right <= scroller.ViewportWidth + 0.5;
		}

		void PlaceMenuTypeHereHotspot()
		{
			var origin = DesignToContentPoint(menuTypeHereHotspotDesignPoint.X, menuTypeHereHotspotDesignPoint.Y);
			// Keep the hotspot inside its container. A StatusBar's last item (and a full ToolBar)
			// stretches to the container's right edge, so "just past the last item" was outside the
			// form - beyond the canvas extent, where it could not be scrolled to and a click landed
			// on the scrollbar instead.
			if (menuTypeHereHotspot.ActualWidth <= 0)
				menuTypeHereHotspot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			var width = menuTypeHereHotspot.ActualWidth > 0 ? menuTypeHereHotspot.ActualWidth : menuTypeHereHotspot.DesiredSize.Width;
			var containerRight = DesignToContentPoint(menuTypeHereHotspotContainerRight, menuTypeHereHotspotDesignPoint.Y).X;
			var containerLeft = DesignToContentPoint(menuTypeHereHotspotContainerLeft, menuTypeHereHotspotDesignPoint.Y).X;
			// A container narrower than the hotspot (an empty Menu) keeps the hotspot past its edge.
			if (containerRight - containerLeft >= width && origin.X + width > containerRight)
				origin.X = containerRight - width;
			Canvas.SetLeft(menuTypeHereHotspot, origin.X);
			Canvas.SetTop(menuTypeHereHotspot, origin.Y);
		}

		void HideMenuTypeHereHotspot()
		{
			menuTypeHereHotspot.Visibility = Visibility.Collapsed;
			menuTypeHereHotspotMenuId = null;
			menuTypeHereHotspotContainerType = null;
		}

		static DesignerElementNode? FindParent(DesignerElementNode node, DesignerElementNode target)
		{
			foreach (var child in node.Children)
			{
				if (ReferenceEquals(child, target))
					return node;
				if (FindParent(child, target) is { } parent)
					return parent;
			}
			return null;
		}

		#endregion

		#region Properties pad

		/// <summary>An <see cref="System.ComponentModel.ICustomTypeDescriptor"/> for the shared
		/// Properties pad, backed by the selected element's DDP property list, or null. A fresh
		/// adapter per access, since the node instance changes on every re-render. Its edits all use
		/// this surface's queue, rather than a per-adapter queue, so a refresh cannot reorder them.</summary>
		public WpfSurfaceElementPropertyAdapter? SelectedPropertyAdapter =>
			SelectedNode is { } node
				? new WpfSurfaceElementPropertyAdapter(client, node, PropertyEditQueueOf(node), EventMethodOf) { EditGroup = PropertyEdits.Begin, ValueEdits = ValueEditsOf(node), ImageSourceCandidates = ImageSourceCandidates, ResourceNavigation = ResourceNavigation, EventHandlers = EventHandlers, DesignFrameProvider = () => CurrentFrame, RenameElement = RenameOf(node) }
				: null;

		/// <summary>The project images, relative to the designed file, for ImageSource rows.</summary>
		public Func<IReadOnlyList<string>>? ImageSourceCandidates { get; set; }

		/// <summary>Goes from a property of an element to the resource it refers to.</summary>
		internal Func<DesignerElementNode, string, Action?>? ResourceNavigation { get; set; }

		/// <summary>The methods of the code that can handle an event; null when its language is not known here.</summary>
		internal Func<DesignerEventInfo, Task<IReadOnlyList<string>>>? EventHandlers { get; set; }

		Action? NavigationOfSelection(string propertyName)
			=> controller.SelectedNames.Count == 1 && NodeById(controller.SelectedNames[0]) is { } node ? ResourceNavigation?.Invoke(node, propertyName) : null;

		public object[] SelectedPropertyAdapters => state?.Tree == null ? Array.Empty<object>() : SelectedElementIds
			.Select(NodeById)
			.Where(node => node != null)
			.Select(node => (object)new WpfSurfaceElementPropertyAdapter(client, node!, PropertyEditQueueOf(node!), EventMethodOf) { EditGroup = PropertyEdits.Begin, ValueEdits = ValueEditsOf(node!), ImageSourceCandidates = ImageSourceCandidates, ResourceNavigation = ResourceNavigation, EventHandlers = EventHandlers, DesignFrameProvider = () => CurrentFrame, RenameElement = RenameOf(node!) })
			.ToArray();

		Func<Func<long, Task<DesignerSessionState>>, Task<WpfPropertyEditOutcome>> PropertyEditQueueOf(DesignerElementNode node)
		{
			var element = elements.Take(node.Id);
			return edit => QueuePropertyEdit(element, edit);
		}

		readonly PendingPropertyValues<DesignerElementReference> pendingPropertyValues = new();

		WpfPropertyValueEdits ValueEditsOf(DesignerElementNode node)
		{
			var element = elements.Take(node.Id);
			return new(
				(property, value, edit) => QueuePropertyEdit(element, edit, pendingPropertyValues.Begin(element, property, value)),
				property => pendingPropertyValues.Find(sent => elements.Resolve(sent) is { } id && id == elements.Resolve(element), property));
		}

		// PropertyDescriptor and the custom PropertyGrid editors are synchronous WPF callbacks.
		// They submit here and return immediately. The edit names the element by the id it had when the pad showed it.
		Task<WpfPropertyEditOutcome> QueuePropertyEdit(DesignerElementReference element, Func<long, Task<DesignerSessionState>> edit, IDisposable? pendingValue = null)
		{
			if (!Dispatcher.CheckAccess())
				return Dispatcher.InvokeAsync(() => QueuePropertyEdit(element, edit, pendingValue)).Task.Unwrap();
			propertyEditSequence++;
			return propertyEditTail = RunPropertyEditAsync(element, edit, pendingValue);
		}

		/// <summary>Waits for all PropertyGrid edits submitted before this call. Used by DevFlow's
		/// automation seam; framework PropertyDescriptor callbacks deliberately do not await it.</summary>
		internal long PropertyEditSequence => propertyEditSequence;

		internal async Task<WpfPropertyEditOutcome?> WaitForPropertyEditsAsync(long observedSequence)
			=> propertyEditSequence == observedSequence ? null : await propertyEditTail;

		// The edits of a group are one edit of the document: one turn, one undo step and one answer for the Properties pad.
		EditGroup<DesignerSessionState?> PropertyEdits => propertyEdits ??= new(edits => EditAsync(async version => {
			propertyEditVersion = version;
			return await edits();
		}, shown: () => {
			// From here on the host's own text of the values counts.
			foreach (var value in answeredValues) value.Dispose();
			answeredValues.Clear();
			SelectionChanged?.Invoke(this, EventArgs.Empty);
		}));
		EditGroup<DesignerSessionState?>? propertyEdits;
		long propertyEditVersion;
		readonly List<IDisposable> answeredValues = new();

		async Task<WpfPropertyEditOutcome> RunPropertyEditAsync(DesignerElementReference element, Func<long, Task<DesignerSessionState>> edit, IDisposable? pendingValue)
		{
			using var sent = pendingValue;
			string error;
			try {
				// The edit did not change the selection. Raising the event refreshes the pad from the accepted
				// snapshot without routing design/select back to the child.
				var isInGroup = PropertyEdits.IsOpen;
				var result = await PropertyEdits.Run(async () => {
					var answer = elements.Resolve(element) == element.Id ? await edit(propertyEditVersion) : Refused(DesignChanged);
					if (answer.Accepted) {
						if (pendingValue != null) answeredValues.Add(pendingValue);
					} else if (isInGroup)
						// What the other elements take stays.
						throw new InvalidOperationException(string.IsNullOrEmpty(answer.Error) ? ResourceService.GetString("WpfDesign.Status.OperationRejected") : answer.Error);
					return answer;
				});
				if (result is { Accepted: true })
					return new WpfPropertyEditOutcome(true, null, result);
				error = result?.Error is { Length: > 0 } reason ? reason : ResourceService.GetString("WpfDesign.Status.OperationRejected");
			} catch (Exception exception) {
				error = exception.Message;
				if (!closed)
					ShowFailure(error);
			}
			pendingValue?.Dispose();
			// Rebind the pad to discard the optimistic value that the synchronous descriptor
			// callback returned before the host rejected it.
			if (!closed)
				NotifyPropertiesPadSelectionChanged();
			return new WpfPropertyEditOutcome(false, error);
		}

		void NotifyPropertiesPadSelectionChanged()
		{
			try {
				SelectionChanged?.Invoke(this, EventArgs.Empty);
			} catch (Exception exception) {
				ICSharpCode.SharpDevelop.Designer.DesignerOutput.AppendLine(ICSharpCode.SharpDevelop.Designer.DesignerOutput.Channel("WPF Designer"),
					BackendName + " properties-pad refresh failed: " + exception.Message);
			}
		}

		#endregion

		#region Mutations (design/set-bounds, design/add-element, design/delete-elements, design/rename, design/theme)

		/// <summary>Inserts a new element under <paramref name="parentId"/> (<c>design/add-element</c>) and selects it.</summary>
		internal Task<DesignerSessionState?> AddElementAsync(string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y)
			=> EditElementsAsync(new[] { parentId }, async (version, ids) => await WithSampleDataAsync(version, await client.AddElementAsync(version, ids[0], item, proposedName, x, y, null, default)),
				movesElements: true, select: SelectCreated);

		/// <summary>A new list is empty and hard to design: shows sample items in it, unless the user has turned that off.</summary>
		async Task<DesignerSessionState> WithSampleDataAsync(long version, DesignerSessionState added)
		{
			if (!added.Accepted || !Options.WpfEditorOptions.SampleDataForNewLists || added.CreatedElementId is not { } id
				|| FindNode(added.Tree, node => node.Id == id) is not { Type: "ListBox" or "ListView" or "DataGrid" } created
				|| !created.Properties.Any(property => property.Name == "ShowSampleData"))
				return added;
			EnsureOpen();
			var filled = await client.SetPropertyAsync(version, id, "ShowSampleData", "True");
			if (!filled.Accepted)
				return added;
			filled.CreatedElementId = id;
			return filled;
		}

		static IReadOnlyList<string>? SelectCreated(DesignerSessionState result)
			=> result.CreatedElementIds.Count > 0 ? result.CreatedElementIds : result.CreatedElementId == null ? null : new[] { result.CreatedElementId };

		/// <summary>Removes the whole selection (<c>design/delete-elements</c>) and selects nothing: the deleted elements' paths
		/// are meaningless once the tree is rebuilt.</summary>
		internal Task<DesignerSessionState?> DeleteSelectedAsync()
			=> EditSelectionAsync(async (version, ids) => ids.Length == 0 ? null : await client.DeleteElementsAsync(version, ids),
				movesElements: true, select: _ => Array.Empty<string>());

		/// <summary>The selected element, to rename it after the user has typed a name.</summary>
		internal DesignerElementReference? TakeSelectedElement()
			=> controller.SelectedElementName is { } id ? elements.Take(id) : null;

		/// <summary>Renames the element (<c>design/rename</c>), keeping the selection.</summary>
		internal async Task<DesignerSessionState?> RenameAsync(DesignerElementReference element, string oldName, string newName)
		{
			DesignerCodeRename? code = null;
			var result = await EditElementsAsync(new[] { element }, async (version, ids) => {
				(var renamed, code) = await RenameAsync(version, ids[0], oldName, newName);
				return renamed;
			});
			if (result is { Accepted: true } && code != null)
				RenamedInCode?.Invoke(code, result);
			return result;
		}

		async Task<(DesignerSessionState, DesignerCodeRename?)> RenameAsync(long version, string id, string oldName, string newName)
		{
			DesignerCodeRename? code = null;
			try {
				if (PrepareCodeRename != null)
					code = await PrepareCodeRename(oldName, newName);
			} catch (Exception exception) {
				// A refused name, or code that cannot be read now: without the code, the element keeps its name.
				if (exception is not ArgumentException)
					LoggingService.Warn("Could not read the code for a rename.", exception);
				return (Refused(exception.Message), null);
			}
			return (await client.RenameAsync(version, id, newName), code);
		}

		/// <summary>Finds the uses of an element, by its old and its new name, in the project's code. An
		/// <see cref="ArgumentException"/> refuses the new name.</summary>
		internal Func<string, string, Task<DesignerCodeRename?>>? PrepareCodeRename { get; set; }

		/// <summary>The element is renamed in the document, which the state shows; the code is to follow.</summary>
		internal event Action<DesignerCodeRename, DesignerSessionState>? RenamedInCode;

		Action<string> RenameOf(DesignerElementNode node)
		{
			var element = elements.Take(node.Id);
			return async newName => {
				DesignerCodeRename? code = null;
				var outcome = await QueuePropertyEdit(element, async version => {
					(var renamed, code) = await RenameAsync(version, element.Id, node.Name!, newName);
					return renamed;
				});
				if (outcome is { Accepted: true, State: { } edited } && code != null)
					RenamedInCode?.Invoke(code, edited);
			};
		}

		/// <summary>Moves every selected non-root element by the requested design-space delta.
		/// Keyboard input and automation intentionally share this path so a multi-selection is
		/// committed through the host's single atomic bounds transaction, never as one RPC per
		/// element.</summary>
		internal Task<DesignerSessionState?> NudgeSelectionAsync(double dx, double dy)
			=> EditSelectedBoundsAsync(selected => selected
				.Where(item => item.Path != RootElementId)
				.Select(item => (item.Path, new Rect(item.Bounds.X + dx, item.Bounds.Y + dy, item.Bounds.Width, item.Bounds.Height)))
				.ToList());

		/// <summary>Switches the design-time theme by name (<c>design/theme</c>) - rejected when the
		/// project embeds no such theme.</summary>
		internal Task<DesignerSessionState?> SetThemeAsync(string theme, bool commit = true)
			=> EditAsync(async version => await client.SetThemeAsync(version, theme), commit: commit);

		/// <summary>Commits one move/resize.</summary>
		void CommitBounds(string elementId, Rect bounds)
			=> Report(EditElementsAsync(new[] { elementId }, async (version, ids) => await client.SetBoundsAsync(version, ids[0], bounds.X, bounds.Y, bounds.Width, bounds.Height)));

		/// <summary>Commits one Margin/Canvas edge edit.</summary>
		void CommitLayoutInset(LayoutInsetEditInfo edit)
			=> Report(EditElementsAsync(new[] { edit.Name }, async (version, ids) => await client.SetLayoutInsetAsync(version, ids[0], edit.Kind, edit.Edge, edit.Value)));

		/// <summary>Writes a gradient whose handle the user dragged on the canvas back through the same
		/// <c>design/set-brush</c> the Properties-pad brush editor uses (one undoable change).</summary>
		void CommitBrushHandle(BrushHandleEditInfo edit)
			=> Report(EditElementsAsync(new[] { edit.Name }, async (version, ids) => await client.SetBrushAsync(version, ids[0], edit.PropertyName, edit.Brush)));

		void CommitLayoutInsetAnchorToggle(LayoutInsetAnchorToggleInfo toggle)
			=> Report(EditElementsAsync(new[] { toggle.Name }, async (version, ids) => await client.ToggleLayoutInsetAnchorAsync(version, ids[0], toggle.Edge)));

		/// <summary>An edit of the selected elements' bounds, computed from what they are when its turn comes.</summary>
		Task<DesignerSessionState?> EditSelectedBoundsAsync(Func<List<(string Path, Rect Bounds)>, List<(string, Rect)>> compute)
			=> EditSelectionAsync(async (version, ids) => await SetBoundsForEachAsync(version, compute(BoundsForLayout(ids))));

		/// <summary>One call for a batch of bounds edits - safe to compute every target up front: a bounds-only edit changes no
		/// element's tree path.</summary>
		async Task<DesignerSessionState?> SetBoundsForEachAsync(long version, IReadOnlyList<(string Path, Rect NewBounds)> edits)
			=> edits.Count == 0 ? null
				: edits.Count == 1
				? await client.SetBoundsAsync(version, edits[0].Path, edits[0].NewBounds.X, edits[0].NewBounds.Y, edits[0].NewBounds.Width, edits[0].NewBounds.Height)
				: await client.SetBoundsBatchAsync(version, edits.Select(edit => new DesignerBoundsEdit {
					ElementId = edit.Path, X = edit.NewBounds.X, Y = edit.NewBounds.Y,
					Width = edit.NewBounds.Width, Height = edit.NewBounds.Height
				}).ToArray());

		#region Clipboard

		// The in-process designer's Cut/Copy/Paste (XamlEditOperations): the host serializes and
		// parses, the IDE owns the clipboard. The snippets go to the system clipboard as XAML text,
		// so they also paste into a XAML editor, and are kept here so several elements survive the
		// round trip; text copied elsewhere pastes as one snippet.
		static string[] clipboardSnippets = Array.Empty<string>();
		static string? clipboardText;
		static readonly System.Windows.Input.RoutedUICommand suggestedActionsCommand = new("Suggested Actions", "SuggestedActions", typeof(WpfSurfaceDesignerControl));
		static readonly System.Windows.Input.RoutedUICommand duplicateCommand = new("Duplicate", "Duplicate", typeof(WpfSurfaceDesignerControl));
		/// <summary>True when the last copy could not reach the system clipboard: whatever text is
		/// there is older than the designer's own copy, which then wins.</summary>
		static bool systemClipboardStale;

		internal bool CanCopySelection => state?.Accepted == true && controller.SelectedNames.Count > 0
			&& !controller.SelectedNames.Contains(RootElementId);

		internal bool CanPaste => state?.Accepted == true && (copying > 0 || ClipboardSnippets().Length > 0);

		// Copies whose snippets are not on the clipboard yet: a paste asked for now runs after them.
		int copying;

		/// <summary>Paste Here needs a container whose placement a point actually defines: a Canvas
		/// (its local coordinate) or a Grid (the measured cell under it). A StackPanel/DockPanel/Wrap
		/// order or dock side must not be guessed from a point, so those stay on ordinary Paste.</summary>
		internal bool CanPasteHere => CanPaste && PlacementTargetAtContextPoint() != null;

		/// <summary>Duplicate is deliberately a sibling operation: every selection must share one
		/// collection parent. This prevents duplicating a selected Panel into its own child collection,
		/// and prevents ordinary paste's ancestor fallback from moving a duplicate out of a full
		/// single-content container.</summary>
		internal bool CanDuplicateSelection => !textEditing && CanCopySelection && TryGetDuplicateTarget(controller.SelectedNames, out _);

		bool TryGetDuplicateTarget(IReadOnlyList<string> ids, out string targetId)
		{
			targetId = "";
			if (!IsCopyable(ids) || state?.Tree is not { } tree)
				return false;
			var selected = ids.Select(NodeById).ToArray();
			if (selected.Any(node => node == null))
				return false;
			var parent = FindParent(tree, selected[0]!);
			if (parent == null || !parent.HasContentCollection
				|| selected.Any(node => !ReferenceEquals(FindParent(tree, node!), parent)))
				return false;
			targetId = parent.Id;
			return true;
		}

		static string[] ClipboardSnippets()
		{
			string? text = null;
			try { text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null; }
			catch (Exception) { /* an unavailable system clipboard leaves the designer's own copy */ }
			if (systemClipboardStale || text == null || text == clipboardText)
				return clipboardSnippets;
			return text.TrimStart().StartsWith("<", StringComparison.Ordinal) ? new[] { text } : Array.Empty<string>();
		}

		/// <summary>Whether the last copy (or a cut's copy) reached the clipboard, for automation.</summary>
		internal bool LastCopySucceeded { get; private set; }

		/// <summary>The host's answer to the last paste, for automation.</summary>
		internal DesignerSessionState? LastPasteResult { get; private set; }

		static bool IsCopyable(IReadOnlyList<string> ids) => ids.Count > 0 && !ids.Contains(RootElementId);

		/// <summary>Copies the selection; false when there is nothing copyable.</summary>
		internal async Task<bool> CopySelectionAsync()
		{
			LastCopySucceeded = false;
			if (!CanCopySelection)
				return false;
			var selection = TakeSelection();
			copying++;
			try {
				// Counts as an edit: closing the document must not lose the copy.
				return await RunInTurnAsync(async () => SelectionNow(selection) is { } ids && await CopyToClipboardAsync(ids), isEdit: true);
			} finally {
				copying--;
				CommandManager.InvalidateRequerySuggested();
			}
		}

		async Task<bool> CopyToClipboardAsync(string[] ids)
		{
			if (!IsCopyable(ids))
				return false;
			var result = await client.CopyElementsAsync(Version, ids);
			EnsureOpen();
			if (!result.Accepted)
			{
				StatusText = result.Error;
				return false;
			}
			clipboardSnippets = result.Snippets.ToArray();
			var text = string.Join(Environment.NewLine, clipboardSnippets);
			try {
				System.Windows.Clipboard.SetText(text);
				clipboardText = text;
				systemClipboardStale = false;
			} catch (Exception) {
				// The designer's own copy still pastes; the system clipboard's older text must not
				// replace it.
				clipboardText = null;
				systemClipboardStale = true;
			}
			LastCopySucceeded = true;
			return true;
		}

		/// <summary>Copies, then deletes, the selection (the delete is the one undo step).</summary>
		internal Task<DesignerSessionState?> CutSelectionAsync()
		{
			LastCopySucceeded = false;
			return !CanCopySelection ? Task.FromResult<DesignerSessionState?>(null)
				: EditSelectionAsync(async (version, ids) => await CopyToClipboardAsync(ids) ? await client.DeleteElementsAsync(version, ids) : null,
					movesElements: true, select: _ => Array.Empty<string>());
		}

		/// <summary>Pastes into the selected element, or the nearest container above it that can
		/// take the clipboard, and selects what was pasted.</summary>
		internal Task<DesignerSessionState?> PasteIntoSelectionAsync()
			=> EditSelectionAsync(async (version, ids) => ClipboardSnippets() is { Length: > 0 } snippets
					? LastPasteResult = await client.PasteElementsAsync(version, ids.Length > 0 ? ids[0] : RootElementId, snippets) : null,
				movesElements: true, select: SelectCreated);

		/// <summary>Pastes at the context menu's actual design point into its containing Canvas. The
		/// host receives Canvas-local coordinates and preserves a multi-item clipboard's offsets.</summary>
		internal Task<DesignerSessionState?> PasteAtContextPointAsync()
		{
			if (state?.Accepted != true || PlacementTargetAtContextPoint() is not { } container || ContextMenuDesignPoint is not { } point)
				return Task.FromResult<DesignerSessionState?>(null);
			return EditElementsAsync(new[] { container.Id }, async (version, ids) => {
				if (ClipboardSnippets() is not { Length: > 0 } snippets || NodeById(ids[0]) is not { } target)
					return null;
				return LastPasteResult = target.Type == "Grid"
					? await client.PasteElementsIntoCellAsync(version, target.Id, snippets, point.X - target.X, point.Y - target.Y)
					: await client.PasteElementsAtAsync(version, target.Id, snippets, point.X - target.X, point.Y - target.Y);
			}, movesElements: true, select: SelectCreated);
		}

		DesignerElementNode? PlacementTargetAtContextPoint()
		{
			if (state?.Tree is not { } tree || ContextMenuDesignPoint is not { } point)
				return null;
			return FindPlacementTargetAt(tree, point.X, point.Y);
		}

		/// <summary>The innermost Canvas or Grid containing the point.</summary>
		static DesignerElementNode? FindPlacementTargetAt(DesignerElementNode node, double x, double y)
		{
			if (node.Width <= 0 || node.Height <= 0 || x < node.X || y < node.Y || x > node.X + node.Width || y > node.Y + node.Height)
				return null;
			foreach (var child in node.Children)
				if (FindPlacementTargetAt(child, x, y) is { } nested)
					return nested;
			return node.Type is "Canvas" or "Grid" ? node : null;
		}

		/// <summary>Duplicates the same-parent selection without touching the system clipboard. Copy
		/// is read-only and paste is one host undo group, so no intermediate document state exists.</summary>
		internal Task<DesignerSessionState?> DuplicateSelectionAsync()
			=> !CanDuplicateSelection ? Task.FromResult<DesignerSessionState?>(null)
				: EditSelectionAsync(async (version, ids) => {
					if (!TryGetDuplicateTarget(ids, out var targetId))
						return null;
					var copied = await client.CopyElementsAsync(version, ids);
					EnsureOpen();
					return copied.Accepted ? LastPasteResult = await client.PasteElementsAsync(version, targetId, copied.Snippets.ToArray()) : Refused(copied.Error);
				}, movesElements: true, select: SelectCreated);

		#endregion

		#endregion

		#region Toolbox drop

		void OnDragOver(object sender, DragEventArgs e)
		{
			e.Effects = state != null && ToolboxItemOf(e.Data) != null ? DragDropEffects.Copy : DragDropEffects.None;
			e.Handled = true;
		}

		void OnDrop(object sender, DragEventArgs e)
		{
			if (state == null || ToolboxItemOf(e.Data) is not { } item)
				return;
			e.Handled = true;
			var design = ToDesignPoint(e.GetPosition(this));
			CommitDrop(item, new Point(design.X, design.Y), new Rect());
			// The next key, such as Ctrl+Z, belongs to the design, not to the Toolbox.
			Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input);
		}

		/// <summary>Drops onto whatever element is under the pointer, falling back through its
		/// ancestors to the document root - the child decides whether each candidate accepts the
		/// new child (PlacementOperation), so no container knowledge is duplicated here. An area with a size is what the user
		/// has drawn for the element.</summary>
		void CommitDrop(DesignerToolboxItemInfo item, Point press, Rect area)
			=> Report(EditAsync(version => AddAtPointAsync(version, item, press, area), movesElements: true, select: SelectCreated));

		/// <summary>Adds an element that was double-clicked in the Toolbox to the selected panel or the nearest one around the selection,
		/// or else to the first one of the document, beside the corner and not exactly over another element.</summary>
		internal void AddItem(DesignerToolboxItemInfo item)
		{
			if (state?.Accepted != true)
				return;
			Report(EditAsync(async version => {
				if (IsRefused(item) is { } refused)
					return refused;
				if (OutlineRoot is not { } root)
					return null;
				var panel = SelectedNode;
				while (panel is { HasContentCollection: false })
					panel = FindParent(root, panel);
				panel ??= FindNode(root, node => node.HasContentCollection) ?? root;
				var offset = 8;
				while (panel.Children.Any(child => Math.Abs(child.X - panel.X - offset) < 1 && Math.Abs(child.Y - panel.Y - offset) < 1))
					offset += 8;
				return await WithSampleDataAsync(version, await client.AddElementAsync(version, panel.Id, item, "", offset, offset, null, default));
			}, movesElements: true, select: SelectCreated));
			// The next key, such as Ctrl+Z, belongs to the design, not to the Toolbox.
			Dispatcher.BeginInvoke(new Action(() => Focus()), System.Windows.Threading.DispatcherPriority.Input);
		}

		DesignerSessionState? IsRefused(DesignerToolboxItemInfo item)
			=> item.TypeName == WindowsFormsHost && UsesWindowsForms?.Invoke() == false ? Refused(ResourceService.GetString("WpfDesign.Status.NeedsWindowsForms")) : null;

		async Task<DesignerSessionState?> AddAtPointAsync(long version, DesignerToolboxItemInfo item, Point press, Rect area)
		{
			if (IsRefused(item) is { } refused)
				return refused;
			var (designX, designY) = (press.X, press.Y);
			var isDrawn = area.Width > 0 && area.Height > 0;
			var corner = isDrawn ? area.TopLeft : press;
			var hit = controller.FindNodeAtDesignPoint(designX, designY);
			var initialParentId = String.IsNullOrEmpty(hit?.Path) ? OutlineRoot?.Id ?? "" : hit.Path;
			// The visual hit is commonly a leaf (TextBlock inside a Button), not the panel the user
			// visually dropped onto: try the hit first, then each structural ancestor.
			var candidateParents = new List<string>();
			for (var candidate = initialParentId; ;)
			{
				if (!candidateParents.Contains(candidate))
					candidateParents.Add(candidate);
				var separator = candidate.LastIndexOf(',');
				if (separator < 0)
					break;
				candidate = candidate.Substring(0, separator);
			}
			// Panels without a Background are transparent to WPF's visual hit testing, so an empty-
			// canvas drop reports the Window itself even over its content Grid. The DDP tree holds
			// each item's arranged bounds, so append every containing node, deepest first.
			AppendLayoutDropCandidates(OutlineRoot, designX, designY, candidateParents);
			var rootId = OutlineRoot?.Id ?? "";
			if (!candidateParents.Contains(rootId))
				candidateParents.Add(rootId);

			DesignerSessionState? result = null;
			foreach (var parentId in candidateParents)
			{
				DesignerDropTarget? target = null;
				var parent = NodeById(parentId);
				if (parent is { Type: "StackPanel" } panel) {
					var horizontal = string.Equals(panel.Properties.FirstOrDefault(p => p.Name == "Orientation")?.Value, "Horizontal", StringComparison.OrdinalIgnoreCase);
					var position = horizontal ? designX : designY;
					var index = panel.Children.FindIndex(child => position < (horizontal ? child.X + child.Width / 2 : child.Y + child.Height / 2));
					target = new DesignerDropTarget { Index = index < 0 ? panel.Children.Count : index };
				}
				if (isDrawn)
					(target ??= new DesignerDropTarget()).Size = new[] { area.Width, area.Height };
				result = await WithSampleDataAsync(version, await client.AddElementAsync(version, parentId, item, "",
					corner.X - (parent?.X ?? 0), corner.Y - (parent?.Y ?? 0), target, default)); // Relative to the parent, as for Paste.
				EnsureOpen();
				if (result.Accepted)
					break;
			}
			return result is null or { Accepted: false, Error: null or "" } ? Refused(ResourceService.GetString("WpfDesign.Status.DropRejected")) : result;
		}

		static void AppendLayoutDropCandidates(DesignerElementNode? node, double x, double y, List<string> candidates)
		{
			if (node == null || node.Width <= 0 || node.Height <= 0
				|| x < node.X || y < node.Y || x > node.X + node.Width || y > node.Y + node.Height)
				return;
			foreach (var child in node.Children)
				AppendLayoutDropCandidates(child, x, y, candidates);
			if (!candidates.Contains(node.Id))
				candidates.Add(node.Id);
		}

		static DesignerToolboxItemInfo? ToolboxItemOf(IDataObject data)
			=> data?.GetDataPresent(typeof(DesignerToolboxItemInfo)) == true
				? data.GetData(typeof(DesignerToolboxItemInfo)) as DesignerToolboxItemInfo
				: null;

		#endregion

		#region Align / distribute / match-size (od.wpf-designer.align/.distribute/.match-size)

		/// <summary>The ids and CURRENT bounds, primary first.</summary>
		List<(string Path, Rect Bounds)> BoundsForLayout(IEnumerable<string> ids)
			=> ids
				.Select(NodeById)
				.Where(node => node != null)
				.Select(node => (node!.Id, new Rect(node.X, node.Y, node.Width, node.Height)))
				.ToList();

		/// <summary>Aligns every other selected element's edge/center to the PRIMARY selection's.
		/// mode: "left"/"center"/"right" (horizontal) or "top"/"middle"/"bottom" (vertical).</summary>
		public void AlignSelection(string mode)
			=> Report(EditSelectedBoundsAsync(selected => {
			var edits = new List<(string, Rect)>();
			if (selected.Count < 2)
				return edits;
			var anchor = selected[0].Bounds;
			foreach (var (path, bounds) in selected.Skip(1))
			{
				var rect = bounds;
				switch (mode)
				{
					case "left": rect.X = anchor.X; break;
					case "center": rect.X = anchor.X + anchor.Width / 2 - bounds.Width / 2; break;
					case "right": rect.X = anchor.X + anchor.Width - bounds.Width; break;
					case "top": rect.Y = anchor.Y; break;
					case "middle": rect.Y = anchor.Y + anchor.Height / 2 - bounds.Height / 2; break;
					case "bottom": rect.Y = anchor.Y + anchor.Height - bounds.Height; break;
					default: continue;
				}
				edits.Add((path, rect));
			}
			return edits;
		}));

		/// <summary>Equal-CENTER spacing along <paramref name="axis"/> ("horizontal"/"vertical"):
		/// moves only the interior elements - requires at least 3 selected elements.</summary>
		public void DistributeSelection(string axis)
			=> Report(EditSelectedBoundsAsync(selected => {
			var edits = new List<(string, Rect)>();
			if (selected.Count < 3)
				return edits;
			var horizontal = axis == "horizontal";
			var ordered = selected
				.Select(item => (item.Path, item.Bounds,
					Center: horizontal ? item.Bounds.X + item.Bounds.Width / 2 : item.Bounds.Y + item.Bounds.Height / 2))
				.OrderBy(item => item.Center)
				.ToList();
			var min = ordered[0].Center;
			var max = ordered[^1].Center;
			var step = (max - min) / (ordered.Count - 1);
			for (var i = 1; i < ordered.Count - 1; i++)
			{
				var target = min + step * i;
				var rect = ordered[i].Bounds;
				if (horizontal)
					rect.X = target - rect.Width / 2;
				else
					rect.Y = target - rect.Height / 2;
				edits.Add((ordered[i].Path, rect));
			}
			return edits;
		}));

		/// <summary>Resizes every other selected element to match the PRIMARY selection's
		/// width/height/both. mode: "width"/"height"/"both".</summary>
		public void MatchSizeSelection(string mode)
			=> Report(EditSelectedBoundsAsync(selected => {
			var edits = new List<(string, Rect)>();
			if (selected.Count < 2)
				return edits;
			var anchor = selected[0].Bounds;
			foreach (var (path, bounds) in selected.Skip(1))
			{
				var rect = bounds;
				if (mode is "width" or "both")
					rect.Width = anchor.Width;
				if (mode is "height" or "both")
					rect.Height = anchor.Height;
				edits.Add((path, rect));
			}
			return edits;
		}));

		#endregion
	}
}
