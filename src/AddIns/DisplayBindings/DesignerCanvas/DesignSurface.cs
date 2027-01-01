using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Widgets;

using RenderResult = ICSharpCode.SharpDevelop.Designer.Remote.DesignerRenderFrame;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>A named design-size choice supplied by a framework host.</summary>
public sealed record DesignSizePreset(string Key, string Label);

/// <summary>
/// The shared design surface every UI framework's designer uses (ICSharpCode.DesignerCanvas addin;
/// see doc/technotes/designer-canvas-addin.md). Shows the bitmap its backend
/// rendered (dpi-scaled pixels at the host display's scale, displayed at logical size)
/// inside a ScrollViewer with the shared designer toolbar (see <see cref="DesignerCanvas"/>),
/// draws a selection outline with resize handles over the picked element, supports
/// drag-to-move and drag-to-resize (the runtime turns the committed drag into source edits),
/// and translates pointer positions into design coordinates, so pick, drop and selection
/// always agree with the child's layout.
///
/// Viewport model: the design (pixelWidth x pixelHeight logical units) is shown at
/// eff = the fitted scale in Fit mode, otherwise the absolute zoom (1.0 = 100%), as in the WPF
/// and Forms canvases. Its on-screen (viewport-local) origin is
/// (originX + panX, originY + panY) where origin is always (0, 0) - the design is anchored top-left (see <see cref="DesignViewport"/>) - and pan is
/// the user pan PLUS <see cref="CanvasMargin"/> (the empty-canvas margin is folded into
/// the pan by <see cref="CurrentViewport"/> so every conversion through the shared
/// viewport automatically accounts for it - <see cref="ApplyViewport"/> then places the
/// frame through that same viewport, and nothing adds the margin a second time).
/// The ScrollViewer adds scroll offsets on top; the design rect is placed
/// at (originX + panX + scrollX, ...) inside the scroll content.
/// </summary>
public class DesignSurface : DesignerCanvas
{
	const double DragThreshold = 4;
	/// <summary>Empty-canvas margin around the design bitmap, so the design surface never
	/// touches the scroll-viewport edge (the EdgePattern reads as "outside the design"
	/// and leaves room for edge-drag to resize the page).</summary>
	public const double CanvasMargin = 32;

	static readonly Color SelectionColor = Color.FromRgb(0x00, 0x78, 0xD4);
	static readonly DesignSizePreset[] DefaultSizePresets = [
		new("phone", "Phone 390x844"),
		new("tablet", "Tablet 768x1024"),
		new("desktop", "Desktop 1280x720")
	];
	static readonly string[] HandleNames = { "nw", "n", "ne", "e", "se", "s", "sw", "w" };

	readonly DesignFramePresenter framePresenter = new(Stretch.Fill, snapsToDevicePixels: true);
	// The canvas itself stays visually transparent, and every passive overlay child explicitly
	// opts out of hit testing. Keeping this parent enabled lets the four layout-inset labels be
	// real drag targets without swallowing clicks on the rendered design underneath.
	readonly Canvas overlay = new();
	readonly Border frameBackdrop = new() { IsHitTestVisible = false };
	// Device body chrome (null DeviceChrome hides both). The body sits behind the frame so only
	// its ring is visible around the screen; the home indicator sits above the rendered page.
	readonly Border chromeBody = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
	readonly System.Windows.Shapes.Rectangle chromeHomeBar = new() {
		IsHitTestVisible = false,
		Visibility = Visibility.Collapsed
	};
	readonly Border chromeNotch = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
	// The desktop frame belongs to the designer host, not the document being rendered. It is
	// deliberately outside the image so a Uno Page remains a Page rather than pretending its
	// root supplied a Window title bar.
	// Every framework's window frame is drawn here (see DesignerWindowFrame), never baked into
	// the host's bitmap, so surface coordinates stay client coordinates for every designer.
	// Hit-testable (its caption content is not): the title bar lies outside the rendered frame, so a
	// press on it must still resolve to the design viewport, where it hits no element and starts a
	// rubber band, as the host-drawn title band did before the IDE drew window frames.
	readonly Border chromeTitleBar = new() { Visibility = Visibility.Collapsed };
	DesignerDeviceChrome? deviceChrome;
	readonly Canvas viewportCanvas = new();
	readonly Canvas contentCanvas = new();
	// Marquee (rubber-band) selection, drawn in content coordinates so it scrolls with the design.
	readonly System.Windows.Shapes.Rectangle marqueeBox = new() {
		Stroke = Brushes.DodgerBlue,
		StrokeThickness = 1,
		Fill = new SolidColorBrush(Color.FromArgb(35, 30, 144, 255)),
		StrokeDashArray = new DoubleCollection { 3, 2 },
		IsHitTestVisible = false,
		Visibility = Visibility.Collapsed
	};
	bool marqueeActive;
	Point marqueeStartContent;
	readonly ScrollViewer scroller = new() {
		HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
		VerticalScrollBarVisibility = ScrollBarVisibility.Auto
	};
	readonly TextBox textEditor = new() {
		Visibility = Visibility.Collapsed,
		BorderBrush = new SolidColorBrush(SelectionColor),
		BorderThickness = new Thickness(1),
		Padding = new Thickness(2),
		AcceptsReturn = false,
		FontSize = 14
	};
	readonly SelectionAdornerLayer adornerLayer = new(HandleNames, new SolidColorBrush(SelectionColor));
	int pixelWidth;
	int pixelHeight;
	Rect designSelection = Rect.Empty;
	// The selected element's key (null: nothing selected; the empty string is a valid key - an
	// Id-keyed design root) and the text its outline is labelled with.
	string? selectionName;
	string? selectionLabel;
	bool spacePanning;
	bool middlePanning;
	Point lastPanPoint;
	// Drag state.
	bool dragPossible;
	bool isDragActive;
	bool dragActive
	{
		get => isDragActive;
		set {
			isDragActive = value;
			if (!value)
				ShowRaster(false);
		}
	}
	string dragHandle;
	Point dragStartSurface;
	string? pageResizeEdge;
	(double Width, double Height) pageResizeStart;
	Cursor previousCursor;
	// The selection state at drag start, restored if a drag is interrupted (LibreWPF
	// occasionally loses the mouse-up, which would otherwise leave the preview rect stuck).
	Rect dragRestoreRect = Rect.Empty;
	string? dragRestoreName;
	string? dragRestoreLabel;
	(DesignerLayoutInsets? Insets, Rect Selection, IReadOnlyList<DesignerBindingInfo> Bindings, Rect? Container) dragRestoreInsets;
	// Inline text-edit state.
	bool textEditing;
	Rect textEditRect;
	// Manual double-click detection (LibreWPF does not populate ClickCount), within the
	// system double-click interval (see SystemDoubleClickTime).
	int? lastPressTime;
	Point lastPressPosition;
	// Pointer injection and window deactivation can deliver the matching key-up before the
	// mouse-up reaches this control. A click's modifier semantics belong to its press, so retain
	// that state for the deferred pick instead of re-reading the potentially changed keyboard.
	// Only an accepted press assigns it, which is sufficient: the mouse-up click paths are also
	// reachable only for a press that set dragPossible/pageResizeEdge, so a rejected press cannot
	// be read with an older value.
	bool ctrlAtPress, addsAtPress;

	public DesignSurface()
	{
		Capabilities = DesignerCanvasCapabilities.All;
		SetSizePresets(DefaultSizePresets);
		DesignSizeCombo.SelectionChanged += OnSizePresetSelected;
		ThemeRequested += OnThemeSelected;
		VisualStateRequested += (_, request) => DesignVisualStateRequested?.Invoke(this, request);
		ShowNamesRequested += (_, enabled) => adornerLayer.ShowNameLabel = enabled;
		textEditor.KeyDown += OnTextEditorKeyDown;
		textEditor.LostKeyboardFocus += OnTextEditorLostFocus;
		viewportCanvas.Children.Add(chromeBody);
		viewportCanvas.Children.Add(frameBackdrop);
		viewportCanvas.Children.Add(framePresenter.Visual);
		viewportCanvas.Children.Add(chromeNotch);
		viewportCanvas.Children.Add(chromeHomeBar);
		viewportCanvas.Children.Add(chromeTitleBar);
		viewportCanvas.Children.Add(GridlineVisual);
		viewportCanvas.Children.Add(RasterVisual);
		viewportCanvas.Children.Add(overlay);
		viewportCanvas.Children.Add(textEditor);
		overlay.Children.Add(adornerLayer.Visual);
		contentCanvas.Children.Add(viewportCanvas);
		contentCanvas.Children.Add(ExtensionLayer);
		contentCanvas.Children.Add(marqueeBox);
		scroller.Content = contentCanvas;
		ContentHost.Content = scroller;
		ContextMenu = BuildContextMenu();
		Focusable = true;
		// It gets the keyboard with its tab; Windows would draw a dotted frame round the whole view.
		FocusVisualStyle = null;
		KeyDown += OnKeyDown;
		KeyUp += OnKeyUp;
		PreviewMouseWheel += OnPreviewMouseWheel;
		// Preview (tunneling) events: under LibreWPF the ScrollViewer swallows the bubbling
		// mouse events, so picking and panning are handled before any child does.
		PreviewMouseDown += OnMouseDown;
		PreviewMouseMove += OnMouseMove;
		PreviewMouseUp += OnMouseUp;
		PreviewMouseLeftButtonDown += OnMouseLeftButtonDown;
		LostMouseCapture += (_, _) => {
			CancelLayoutInsetDrag();
			CancelBrushHandleDrag();
			CancelPageResize();
		};
		scroller.ScrollChanged += OnScrollChanged;
		scroller.SizeChanged += (_, _) => ApplyViewport();
		// A designer may receive its first frame while its document tab is still hidden.  In
		// that state the ScrollViewer has a zero viewport, so SetRender deliberately cannot
		// place the bitmap yet.  Switching back to the tab is not a new backend render, and
		// some hosts do not produce a SizeChanged notification for that transition.  Reapply
		// the retained frame after WPF has made the surface visible and arranged it; otherwise
		// a perfectly valid GTK/remote frame looks like an empty canvas only in long, tab-heavy
		// sessions such as the full integration suite.
		Loaded += (_, _) => QueueViewportAfterLayout();
		IsVisibleChanged += (_, _) => { if (IsVisible) QueueViewportAfterLayout(); };

		ApplyDesignTheme(IsDarkTheme);
	}

	void QueueViewportAfterLayout()
	{
		Dispatcher.BeginInvoke(new Action(ApplyViewport));
	}

	/// <summary>Raised with a design-unit delta when the user nudges the selection with arrow keys.</summary>
	public event EventHandler<(double DX, double DY)> NudgeRequested;
	/// <summary>Raised for Tab (false) and Shift+Tab (true) primary-selection navigation.</summary>
	public event EventHandler<bool>? FocusNavigationRequested;

	/// <summary>
	/// Surface geometry for the resize-drag integration tests: the rendered design bitmap
	/// bounds, the current selection outline bounds, the selected element's bounds and the
	/// (bottom-right) resize handle position, all in screen coordinates. The selection outline
	/// must coincide with the rendered element and the handle sit at its bottom-right corner
	/// before and after a resize drag - the smoke probe for the shared-canvas invariant.
	/// </summary>
	public DesignerSurfaceGeometry SurfaceGeometry()
	{
		var frame = DesignerSurfaceGeometryProbe.ScreenBoundsOf(framePresenter.Visual);
		Rect element = default;
		if (!designSelection.IsEmpty)
		{
			// DesignToSurface yields content coordinates; the scroll offset is subtracted so
			// the selection maps to the viewport's own screen rectangle.
			element = DesignerSurfaceGeometryProbe.DesignRectToScreen(CurrentViewport(), designSelection, scroller,
				new System.Windows.Vector(scroller.HorizontalOffset, scroller.VerticalOffset));
		}
		var selection = adornerLayer.SelectionVisual.Visibility == Visibility.Visible
			? DesignerSurfaceGeometryProbe.ScreenBoundsOf(adornerLayer.SelectionVisual) : default;
		var handle = new Point(selection.X + selection.Width, selection.Y + selection.Height);
		// The scroller's viewport (excluding its scroll bars) is what the user can actually see
		// and hit; in a split Design/Source layout it can be much smaller than the frame.
		var viewportTopLeft = scroller.PointToScreen(new Point(0, 0));
		var viewportBottomRight = scroller.PointToScreen(new Point(scroller.ViewportWidth, scroller.ViewportHeight));
		return new DesignerSurfaceGeometry(frame, selection, handle, element) {
			Viewport = new Rect(viewportTopLeft, viewportBottomRight),
			DesignSize = new Size(pixelWidth, pixelHeight)
		};
	}

	/// <summary>Raised when the user presses Ctrl+Z (undo: true) or Ctrl+Y / Ctrl+Shift+Z (undo: false).</summary>
	public event EventHandler<bool> UndoRedoRequested;

	/// <summary>Raised with the selected element when a context-menu command is invoked.</summary>
	public event EventHandler<(string Command, string Name)> ContextCommandRequested;
	/// <summary>Requests an in-place/backend-specific rename of the primary selection. The canvas
	/// owns the F2 gesture but deliberately not the editor: only a backend knows whether its
	/// identity is a CLR field, x:Name, GTK id, or something that cannot be renamed.</summary>
	public event EventHandler<string>? RenameRequested;

	ContextMenu BuildContextMenu()
	{
		var menu = new ContextMenu();
		AddContextItem(menu, "Copy", "copy");
		AddContextItem(menu, "Paste", "paste");
		menu.Items.Add(new Separator());
		AddContextItem(menu, "Delete", "delete");
		menu.Items.Add(new Separator());
		AddContextItem(menu, "Bring to Front", "bring-to-front");
		AddContextItem(menu, "Send to Back", "send-to-back");
		menu.Items.Add(new Separator());
		AddContextItem(menu, "Wrap in Grid", "wrap-grid");
		AddContextItem(menu, "Wrap in StackPanel", "wrap-stackpanel");
		menu.Opened += OnContextMenuOpened;
		return menu;
	}

	MenuItem AddContextItem(ItemsControl menu, string header, string command)
	{
		var item = new MenuItem { Header = DesignerText.Menu(header), Uid = header, Tag = command };
		item.Click += (_, _) => ContextCommandRequested?.Invoke(this, ((string)item.Tag, selectionName));
		menu.Items.Add(item);
		return item;
	}

	/// <summary>The design point the context menu was opened at, or null when it was opened from
	/// the keyboard. A backend uses it for commands about what is under the pointer (a Grid track),
	/// evaluated in <see cref="ContextCommandCanExecute"/> and when the command runs.</summary>
	public Vector2? ContextMenuDesignPoint { get; set; }

	/// <summary>Raised with a surface-local point when the mouse opens the context menu over the design, before its commands are
	/// enabled for the selection. They are about what is under the pointer, so that has to be selected by then.</summary>
	public event EventHandler<Vector2>? ContextMenuPressed;

	protected override void OnContextMenuOpening(ContextMenuEventArgs e)
	{
		ContextMenuDesignPoint = null;
		if (e.CursorLeft >= 0)
		{
			var position = Mouse.GetPosition(this);
			ContextMenuDesignPoint = ToDesignPoint(position);
			if (HasRender && !textEditing && !IsOverToolbar(position) && IsDesignInteraction(e.OriginalSource, position))
				ContextMenuPressed?.Invoke(this, new Vector2((float)position.X, (float)position.Y));
		}
		base.OnContextMenuOpening(e);
	}

	/// <summary>Optional per-command enablement for <see cref="SetContextCommands"/> menus (for
	/// example "needs two selected elements"). Without it, "paste" is always enabled and every
	/// other command needs a selection.</summary>
	public Func<string, bool>? ContextCommandCanExecute { get; set; }

	bool CanExecuteContextCommand(string command)
		=> ContextCommandCanExecute?.Invoke(command) ?? DefaultContextCommandCanExecute(command);

	/// <summary>The enablement used without <see cref="ContextCommandCanExecute"/>, for a backend
	/// that only overrides some of its commands.</summary>
	public bool DefaultContextCommandCanExecute(string command) => command == "paste" || selectionName != null;

	/// <summary>The current context menu's commands as (English header path, command, enabled), evaluated
	/// exactly as opening the menu would. For tests: a context menu is a popup outside the tree.</summary>
	public IReadOnlyList<(string Header, string Command, bool Enabled)> DescribeContextCommands()
	{
		var result = new List<(string, string, bool)>();
		void Walk(ItemsControl items, string prefix)
		{
			foreach (var entry in items.Items)
			{
				if (entry is not MenuItem item)
					continue;
				var header = prefix + item.Uid;
				if (item.Tag is string command)
					result.Add((header, command, CanExecuteContextCommand(command)));
				else
					Walk(item, header + "/");
			}
		}
		if (ContextMenu != null)
			Walk(ContextMenu, "");
		return result;
	}

	/// <summary>Runs a context-menu command through the same event a click raises, if the menu
	/// offers it and it is currently enabled.</summary>
	public bool InvokeContextCommand(string command)
	{
		if (!DescribeContextCommands().Any(entry => entry.Command == command && entry.Enabled))
			return false;
		ContextCommandRequested?.Invoke(this, (command, selectionName));
		return true;
	}

	/// <summary>Paste never needs a selection; everything else does.</summary>
	void OnContextMenuOpened(object sender, RoutedEventArgs e)
	{
		void Update(ItemsControl items)
		{
			foreach (var entry in items.Items)
			{
				if (entry is not MenuItem menuItem)
					continue;
				// The user may have changed the language since the menu was built.
				menuItem.Header = DesignerText.Menu(menuItem.Uid);
				if (menuItem.Tag is string command)
					menuItem.IsEnabled = CanExecuteContextCommand(command);
				else
				{
					Update(menuItem);
					menuItem.IsEnabled = menuItem.Items.OfType<MenuItem>().Any(child => child.IsEnabled);
				}
			}
		}
		Update((ContextMenu)sender);
	}

	/// <summary>
	/// Raised with a surface-local point when the design surface is clicked (Ctrl held
	/// when multi-selecting). The runtime converts it to design coordinates (see
	/// <see cref="ToDesignPoint"/>) - passing the design point here would double-convert.
	/// </summary>
	public event EventHandler<(Vector2 Point, bool Adds)> SurfacePointerPressed;

	/// <summary>The left button went down on the empty canvas beside the design, without Ctrl.</summary>
	public event EventHandler? EmptyCanvasPressed;

	/// <summary>Resolves the named element under a surface-local point (pick semantics).</summary>
	public Func<Vector2, string> ElementResolver { get; set; }

	/// <summary>Raised when a drag on the design surface begins, with the element and handle.</summary>
	public event EventHandler<(string Name, string Handle)> SurfaceElementDragStarted;

	/// <summary>Raised during a drag with the cumulative surface delta from the drag start.</summary>
	public event EventHandler<(double DX, double DY)> SurfaceElementDragDelta;

	/// <summary>The pointer of the drag <see cref="SurfaceElementDragDelta"/> reports, in design coordinates and without the
	/// snapping that moves the outline.</summary>
	public Vector2 DragPointer { get; private set; }

	/// <summary>Raised when a drag ends (with the final cumulative surface delta).</summary>
	public event EventHandler<(double DX, double DY)> SurfaceElementDragCommitted;

	/// <summary>Raised instead of <see cref="SurfaceElementDragCommitted"/> when the user gives the drag up.</summary>
	public event EventHandler? SurfaceElementDragCancelled;

	/// <summary>Raised when an L/T/R/B layout-inset label is dragged. The edge and value are in
	/// design coordinates; the controller supplies the selected element and inset kind.</summary>
	public event EventHandler<(string Edge, double Value)> SurfaceLayoutInsetDragCommitted;
	/// <summary>Raised when a gradient handle (see <see cref="SetBrushHandles"/>) is released after a drag, with the
	/// handle's name and the design-space point it was dropped on.</summary>
	public event EventHandler<(string Handle, double X, double Y)> SurfaceBrushHandleDragCommitted;
	/// <summary>Raised for a click on a layout-inset label without a drag.</summary>
	public event EventHandler<string> SurfaceLayoutInsetAnchorToggleRequested;
	/// <summary>Raised after a frame-edge drag requests a preview-only design size.</summary>
	public event EventHandler<(double Width, double Height)>? PageResizeRequested;

	/// <summary>Raised on a double-click, with the surface-local point.</summary>
	public event EventHandler<Vector2> SurfaceElementDoubleClicked;

	/// <summary>Raised when the inline text editor commits (Enter or focus loss).</summary>
	public event EventHandler<string> TextEditCommitted;

	/// <summary>True while the inline text editor is active.</summary>
	public bool IsTextEditing => textEditing;

	/// <summary>Raised when the user toggles the Light/Dark theme, with "Light" or "Dark".</summary>
	public event EventHandler<string> DesignThemeRequested;

	/// <summary>Raised when the user picks a VisualState to preview; State is null for "(none)".</summary>
	public event EventHandler<(string Group, string? State)> DesignVisualStateRequested;

	/// <summary>Repopulates the toolbar's per-group state combos from the latest snapshot. The
	/// panel hides itself when the document declares no groups, which is the common case.</summary>
	public void SetVisualStateGroups(IReadOnlyList<DesignerVisualStateGroup> groups)
		=> SetVisualStateGroups((groups ?? Array.Empty<DesignerVisualStateGroup>())
			.Select(g => (g.Name, (IReadOnlyList<string>)g.States, g.CurrentState))
			.ToList());

	/// <summary>Syncs the theme toggle with the runtime (e.g. after the design reloads).
	/// The button reads as the theme a click would switch TO, so its text and chrome
	/// always describe the next action.</summary>
	public void SetTheme(string theme)
	{
		var dark = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
		DesignTheme = theme;
		ApplyDesignTheme(dark);
		// A desktop window frame follows the preview's theme, and so does the empty page in every frame.
		if (deviceChrome != null)
			ApplyViewport();
	}

	bool IsDarkPreview => string.Equals(DesignTheme, "Dark", StringComparison.OrdinalIgnoreCase);

	/// <summary>The current design-theme name.</summary>
	public string ThemeState => DesignTheme;

	void OnThemeSelected(object sender, string theme)
	{
		DesignThemeRequested?.Invoke(this, theme);
	}

	/// <summary>Shows the inline text editor over the given design rect, pre-filled with
	/// <paramref name="text"/>. Committed via <see cref="TextEditCommitted"/> on Enter or
	/// focus loss; Escape cancels.
	/// </summary>
	public void BeginTextEdit(double x, double y, double width, double height, string text)
	{
		textEditRect = new Rect(x, y, width, height);
		textEditing = true;
		textEditor.Text = text ?? "";
		textEditor.Visibility = Visibility.Visible;
		LayoutTextEditor();
		textEditor.Focus();
		textEditor.SelectAll();
	}

	public bool HasRender { get; private set; }

	/// <summary>Current viewport state: the effective zoom (1.0 = 100%, whatever the mode) and pan in surface DIPs.</summary>
	public (double Zoom, double PanX, double PanY) Viewport => (EffectiveScale(), panX, panY);

	/// <summary>The effective design-to-surface scale (fit scale x zoom).</summary>
	public double ViewportScale => EffectiveScale();

	/// <summary>The current selection rect in design coordinates (may be empty).</summary>
	public (double X, double Y, double Width, double Height) CurrentSelection =>
		designSelection.IsEmpty
			? (0, 0, 0, 0)
			: (designSelection.X, designSelection.Y, designSelection.Width, designSelection.Height);

	/// <summary>Scrolls the canvas the way its scrollbars do (offsets in surface DIPs, clamped by
	/// the ScrollViewer); the zoom and pan are unchanged.</summary>
	public void ScrollTo(double horizontalOffset, double verticalOffset)
	{
		scroller.ScrollToHorizontalOffset(horizontalOffset);
		scroller.ScrollToVerticalOffset(verticalOffset);
		scroller.UpdateLayout();
	}

	/// <summary>
	/// A layer for a backend's own design-time chrome (WPF's detached-ContextMenu tray and "Type
	/// Here" hotspots, WinForms' ToolStrip editors, ...). It scrolls with the design; place children
	/// in content coordinates (<see cref="DesignToContentPoint"/>) and re-place them on
	/// <see cref="ViewportChanged"/>. It sits above the selection adorners and takes input.
	/// </summary>
	public Canvas ExtensionLayer { get; } = new();

	/// <summary>Raised after every viewport change (zoom, fit, pan, new frame, resize), once the
	/// frame and adorners are laid out.</summary>
	public event EventHandler? ViewportChanged;

	/// <summary>Design-space point to <see cref="ExtensionLayer"/> (content) coordinates.</summary>
	public Point DesignToContentPoint(double x, double y)
	{
		var (sx, sy) = CurrentViewport().DesignToSurface(x, y);
		return new Point(sx, sy);
	}

	/// <summary>
	/// Offered every left press on the design (design-unit point) before the canvas interprets it;
	/// returning true consumes it. For framework chrome painted INTO the frame that is not an element
	/// of its own - a WinForms TabControl's tab headers.
	/// </summary>
	public Func<Point, bool>? DesignPressInterceptor { get; set; }

	/// <summary>Whether the selection shows (and drags by) resize handles. Off for a framework
	/// whose layout owns every element's bounds (GTK): a drag there can only move an element.</summary>
	public bool ResizeHandlesEnabled
	{
		get => adornerLayer.ShowHandles;
		set { adornerLayer.ShowHandles = value; LayoutSelection(); }
	}

	/// <summary>Whether Ctrl+Z / Ctrl+Y are handled here (<see cref="UndoRedoRequested"/>). A
	/// designer whose undo is an IDE command turns this off so the keys reach the shell.</summary>
	public bool HandlesUndoRedoKeys { get; set; } = true;

	/// <summary>The selection outline's color; null restores the canvas default (a designer shows
	/// a locked component in its own color).</summary>
	public Brush? SelectionStroke
	{
		get => selectionStroke;
		set => adornerLayer.SelectionStroke = (selectionStroke = value) ?? new SolidColorBrush(SelectionColor);
	}
	Brush? selectionStroke;

	/// <summary>Whether dragging from empty canvas (or from the design root) draws a selection
	/// marquee. On by default.</summary>
	public bool MarqueeEnabled { get; set; } = true;

	/// <summary>A marquee drag finished: the rectangle it covered, in design units.</summary>
	public event EventHandler<Rect>? MarqueeSelectionCommitted;

	void CommitMarquee(Rect design) => MarqueeSelectionCommitted?.Invoke(this, design);

	/// <summary>What the user has chosen in the Toolbox for this design, or null for the pointer. While something is chosen, a press on the
	/// design places it instead of selecting or moving, as in Visual Studio: a click where it is, a drag with the size of the rectangle.</summary>
	public Func<object?>? ChosenTool { get; set; }

	/// <summary>A chosen tool was placed, in design units: where the button went down, and the rectangle, which is empty after a click.</summary>
	public event EventHandler<(object Tool, Point Press, Rect Area)>? ToolPlaced;

	// The tool that the press under way places.
	object? placedTool;
	// Below this a drag is taken for a click: nothing so small can be used.
	const double LeastDrawnSize = 5;

	void PlaceTool(Point press, Rect area)
	{
		var tool = placedTool;
		placedTool = null;
		if (tool == null) return;
		if (area.Width < LeastDrawnSize || area.Height < LeastDrawnSize) area = new Rect(press, new Size());
		// First, as the answer to the new element can take a while: the next press selects again.
		SharedToolbox.Instance.ResetSelection();
		ToolPlaced?.Invoke(this, (tool, press, area));
	}

	/// <summary>Gives up what is chosen in the Toolbox, as Escape does. False when nothing is.</summary>
	public bool GiveUpTool()
	{
		var isDrawing = placedTool != null;
		if (!isDrawing && ChosenTool?.Invoke() == null) return false;
		if (isDrawing) {
			placedTool = null;
			marqueeActive = false;
			marqueeBox.Visibility = Visibility.Collapsed;
			dragPossible = false;
			if (IsMouseCaptured) ReleaseMouseCapture();
		}
		Cursor = Cursors.Arrow;
		SharedToolbox.Instance.ResetSelection();
		return true;
	}

	/// <summary>For automation: places what is chosen in the Toolbox with a press at <paramref name="from"/> that is released at
	/// <paramref name="to"/> (design units). False when nothing is chosen.</summary>
	public bool DrawTool(Point from, Point to)
	{
		if ((placedTool = ChosenTool?.Invoke()) == null) return false;
		PlaceTool(from, new Rect(from, to));
		return true;
	}

	/// <summary>For automation: what a press at <paramref name="from"/> dragged to <paramref name="to"/> (design units) does
	/// when it draws a rubber band. Returns the element such a press would drag instead, or null when the band was drawn.</summary>
	public string? DrawRubberBand(Point from, Point to)
	{
		// A press is relative to this control, which has the toolbar above the design area.
		var press = scroller.TranslatePoint(DesignToSurfacePoint(from.X, from.Y), this);
		if (ElementResolver?.Invoke(new Vector2((float)press.X, (float)press.Y)) is { } dragged)
			return dragged;
		CommitMarquee(new Rect(from, to));
		return null;
	}

	/// <summary>For automation: what a press at <paramref name="from"/> dragged by the distance (design units) does when it
	/// moves an element: the drag's own events, with its snapping. Returns the element pressed, or null when the press would
	/// draw a rubber band.</summary>
	public string? DragElement(Point from, double dx, double dy)
	{
		var press = scroller.TranslatePoint(DesignToSurfacePoint(from.X, from.Y), this);
		if (ElementResolver?.Invoke(new Vector2((float)press.X, (float)press.Y)) is not { } name)
			return null;
		var delta = (dx * ViewportScale, dy * ViewportScale);
		SurfaceElementDragStarted?.Invoke(this, (name, ""));
		DragPointer = new Vector2((float)(from.X + dx), (float)(from.Y + dy));
		SurfaceElementDragDelta?.Invoke(this, delta);
		SurfaceElementDragCommitted?.Invoke(this, delta);
		return name;
	}

	/// <summary>For automation: resizes the selected element by a handle ("e", "nw" and so on) by the distance (design
	/// units): the drag's own events, with its snapping. <paramref name="release"/> false holds the drag, as a user does who
	/// has not let go of the button; a next call with true ends it at its own distance.</summary>
	public string? DragHandle(string handle, double dx, double dy, bool release)
	{
		if (string.IsNullOrEmpty(selectionName))
			return null;
		var delta = (dx * ViewportScale, dy * ViewportScale);
		if (!dragActive)
		{
			dragActive = true;
			SurfaceElementDragStarted?.Invoke(this, (selectionName, handle));
			ShowRaster(true);
		}
		SurfaceElementDragDelta?.Invoke(this, delta);
		if (release)
		{
			SurfaceElementDragCommitted?.Invoke(this, delta);
			dragActive = false;
		}
		return selectionName;
	}

	/// <summary>For automation: raises a key press and release on the canvas, so its own key handling runs without the
	/// operating system's keyboard focus. Returns whether the press was handled.</summary>
	public bool PressKey(Key key)
	{
		var source = PresentationSource.FromVisual(this) ?? throw new InvalidOperationException("The design canvas is not on screen.");
		// As for a real key, a preview handler comes first: the WinForms designer handles its keys there.
		var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
		RaiseEvent(down);
		if (!down.Handled) {
			down.RoutedEvent = Keyboard.KeyDownEvent;
			RaiseEvent(down);
		}
		RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyUpEvent });
		return down.Handled;
	}

	/// <summary>Replaces the context menu's commands ("-" as the header adds a separator, and
	/// "Group/Item" places an item in a "Group" submenu). The canvas raises
	/// <see cref="ContextCommandRequested"/> with the chosen command; a backend lists only what it
	/// supports. Enablement follows <see cref="ContextCommandCanExecute"/>.</summary>
	public void SetContextCommands(IEnumerable<(string Header, string Command)> commands)
	{
		var menu = new ContextMenu();
		foreach (var (header, command) in commands)
		{
			if (header == "-")
			{
				menu.Items.Add(new Separator());
				continue;
			}
			ItemsControl parent = menu;
			var slash = header.IndexOf('/');
			if (slash > 0)
			{
				var group = header.Substring(0, slash);
				var submenu = menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.Tag == null && item.Uid == group);
				if (submenu == null)
					menu.Items.Add(submenu = new MenuItem { Header = DesignerText.Menu(group), Uid = group });
				parent = submenu;
			}
			AddContextItem(parent, slash > 0 ? header.Substring(slash + 1) : header, command);
		}
		menu.Opened += OnContextMenuOpened;
		ContextMenu = menu;
	}

	/// <summary>Design-space point to surface-local DIPs, honoring the viewport.</summary>
	public Point DesignToSurfacePoint(double x, double y)
	{
		var (sx, sy) = CurrentViewport().DesignToSurface(x, y);
		return new Point(sx - scroller.HorizontalOffset, sy - scroller.VerticalOffset);
	}

	/// <summary>What the canvas is actually showing, as opposed to what its backend sent: a frame can
	/// be in <see cref="HasRender"/> yet never reach the screen when the surface is hidden or has no
	/// viewport (a tab that was not selected when the frame arrived). Tests assert on
	/// <see cref="FrameShown"/> so an invisible design fails instead of passing on backend data alone.</summary>
	public bool FrameShown => HasRender && IsVisible && scroller.ViewportWidth > 0 && scroller.ViewportHeight > 0
		&& framePresenter.Visual is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 };

	public string DisplayDiagnostic()
	{
		var frame = framePresenter.Visual as FrameworkElement;
		return $"hasRender={HasRender} visible={IsVisible} loaded={IsLoaded} viewport=({scroller.ViewportWidth},{scroller.ViewportHeight}) frame=({frame?.ActualWidth},{frame?.ActualHeight}) pixels=({pixelWidth},{pixelHeight}) fit={fitMode} scale={CurrentViewport().Scale}";
	}

	/// <summary>Diagnostic-only: reports the screen origin of every candidate anchor for
	/// element-to-screen-point translation, to measure which one actually lines up with
	/// <see cref="SurfaceGeometry"/>'s own (verified-correct) frame origin.</summary>
	public string DiagnoseScreenAnchors()
	{
		var thisOrigin = PointToScreen(new Point(0, 0));
		var scrollerOrigin = scroller.PointToScreen(new Point(0, 0));
		var frameOrigin = framePresenter.Visual is FrameworkElement fe ? fe.PointToScreen(new Point(0, 0)) : new Point(double.NaN, double.NaN);
		var viewport = CurrentViewport();
		return $"this=({thisOrigin.X},{thisOrigin.Y}) scroller=({scrollerOrigin.X},{scrollerOrigin.Y}) framePresenter=({frameOrigin.X},{frameOrigin.Y}) scrollOffset=({scroller.HorizontalOffset},{scroller.VerticalOffset}) scrollerViewport=({scroller.ViewportWidth},{scroller.ViewportHeight}) pixelSize=({pixelWidth},{pixelHeight}) fit={fitMode} zoomScale={zoomScale} basis=({FitBasisWidth},{FitBasisHeight}) pan=({panX},{panY}) scale={viewport.Scale} origin=({viewport.OriginX},{viewport.OriginY})";
	}

	/// <summary>A DESIGN-space point (the same space <c>QueryElementBounds</c>/<c>nodesByName</c>
	/// report element positions in - NOT surface-local pixels, despite this method's callers
	/// originally assuming that) to real screen coordinates, honoring the current viewport/scroll.
	/// Reuses exactly <see cref="DesignToSurfacePoint"/> + <c>scroller.PointToScreen</c>, the same
	/// pair <see cref="SurfaceGeometry"/> uses via <see cref="DesignerSurfaceGeometryProbe.DesignRectToScreen"/>
	/// - NOT <c>PointToScreen</c> on <c>this</c>, which sits above <c>scroller</c> by the shared
	/// toolbar's height. Found live: <c>od.winui-designer.query-element-screen-bounds</c> (which
	/// calls this) was reporting a point ~26px into the toolbar area for an element that visually
	/// sits well inside the canvas, so every synthetic click driven from its numbers landed short
	/// of the actual design surface and never registered at all.</summary>
	public Point SurfacePointToScreen(double x, double y)
	{
		var surfacePoint = DesignToSurfacePoint(x, y);
		return scroller.PointToScreen(surfacePoint);
	}

	/// <summary>The last rendered design frame, for tools that sample it (the brush eyedropper).</summary>
	public BitmapSource? CurrentFrame { get; private set; }

	/// <summary>The pixels that the shown frame has for each unit of the design.</summary>
	public double FrameScale { get; private set; } = 1;

	public void SetRender(RenderResult render)
	{
		if (render == null)
			return;
		var dpi = Math.Max(1.0, render.Dpi);
		if (string.IsNullOrEmpty(render.Data))
		{
			// A PNG frame (the WinForms hosts send one when they cannot hand over raw pixels).
			if (string.IsNullOrEmpty(render.PngBase64))
				return;
			var png = new BitmapImage();
			using (var stream = new System.IO.MemoryStream(Convert.FromBase64String(render.PngBase64)))
			{
				png.BeginInit();
				png.CacheOption = BitmapCacheOption.OnLoad;
				png.StreamSource = stream;
				png.EndInit();
			}
			png.Freeze();
			CurrentFrame = png;
			FrameScale = dpi;
			framePresenter.SetSource(png);
			pixelWidth = (int)Math.Round(render.Width / dpi);
			pixelHeight = (int)Math.Round(render.Height / dpi);
			HasRender = true;
			ApplyViewport();
			return;
		}
		var bytes = DesignerFrameCodec.DecodeBgra32(render);
		// The child sends raw BGRA32 (premultiplied) pixels from its RenderTargetBitmap - WPF's
		// BitmapImage/BitmapDecoder is a native WIC codec (wpfgfx_cor3) that does not exist under
		// LibreWPF on macOS, so present the pixels with the pure-managed BitmapSource.Create path.
		// The bitmap DPI carries the render scale so the Image keeps the logical design size
		// while showing dpi-scaled pixels.
		var frame = BitmapSource.Create(render.Width, render.Height, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32, null, bytes, render.Width * 4);
		frame.Freeze();
		CurrentFrame = frame;
		FrameScale = dpi;
		framePresenter.SetSource(frame);
		pixelWidth = (int)Math.Round(render.Width / dpi);
		pixelHeight = (int)Math.Round(render.Height / dpi);
		HasRender = true;
		ApplyViewport();
	}

	/// <summary>Shows the selection outline for a design-space rectangle (logical units).</summary>
	/// <param name="label">The outline's caption, when it differs from the key (an Id-keyed
	/// designer labels by x:Name or type); defaults to <paramref name="name"/>.</param>
	public void ShowSelection(double x, double y, double width, double height, string? name, string? label = null)
	{
		designSelection = new Rect(x, y, Math.Max(0, width), Math.Max(0, height));
		selectionName = name;
		selectionLabel = label ?? name;
		LayoutSelection();
		LayoutLayoutInsets();
	}

	/// <summary>Shows host-measured Margin or Canvas-position values next to the primary
	/// selection. Their L/T/R/B labels can be dragged; the backend owns the source-model
	/// mutation because the same visible edge can be represented by different layout anchors. With a <paramref name="container"/>
	/// an edge whose margin is not its distance to it (one that is not anchored) shows that distance, in gray.</summary>
	public void SetLayoutInsets(DesignerLayoutInsets? insets, Rect selection, IReadOnlyList<DesignerBindingInfo>? bindings = null, Rect? container = null)
	{
		layoutInsets = insets;
		layoutInsetSelection = selection;
		layoutInsetContainer = container;
		bindingTelemetry = bindings ?? Array.Empty<DesignerBindingInfo>();
		LayoutLayoutInsets();
	}

	void LayoutLayoutInsets()
	{
		foreach (var label in layoutInsetLabels)
			overlay.Children.Remove(label);
		layoutInsetLabels.Clear();
		foreach (var stub in layoutInsetStubs)
			overlay.Children.Remove(stub);
		layoutInsetStubs.Clear();
		foreach (var endpoint in layoutInsetEndpoints)
			overlay.Children.Remove(endpoint);
		layoutInsetEndpoints.Clear();
		if (layoutInsetSelection.IsEmpty || pixelWidth == 0 || pixelHeight == 0)
			return;
		var scale = EffectiveScale();
		var left = layoutInsetSelection.X * scale;
		var top = layoutInsetSelection.Y * scale;
		var right = (layoutInsetSelection.X + layoutInsetSelection.Width) * scale;
		var bottom = (layoutInsetSelection.Y + layoutInsetSelection.Height) * scale;
		if (layoutInsets != null)
		{
			// The labels are the precise drag handles; these thin rulers make the underlying
			// relationship visible. A zero margin/position is still shown as a short outward
			// stub, matching the old designer's distinction between a present handle and a
			// zero-length edge without creating another hit target.
			var selection = layoutInsetSelection;
			var values = new[] {
				("Left", "L", layoutInsets.Left, selection.Left - layoutInsetContainer?.Left),
				("Top", "T", layoutInsets.Top, selection.Top - layoutInsetContainer?.Top),
				("Right", "R", layoutInsets.Right, layoutInsetContainer?.Right - selection.Right),
				("Bottom", "B", layoutInsets.Bottom, layoutInsetContainer?.Bottom - selection.Bottom)
			};
			foreach (var (edge, shortEdge, value, distance) in values)
			{
				var free = distance is { } measured && Math.Abs(measured - value) > 0.5;
				var shown = free ? distance!.Value : value;
				var brush = free ? Brushes.DimGray : Brushes.DarkOrange;
				var horizontal = edge is "Left" or "Right";
				var outward = edge is "Left" or "Top" ? -1 : 1;
				var from = edge switch { "Left" => left, "Top" => top, "Right" => right, _ => bottom };
				AddLayoutInsetStub(from, from + outward * shown * scale, horizontal ? (top + bottom) / 2 : (left + right) / 2, horizontal, outward, brush);
				// These are operation handles, not merely annotations. A compact bordered chip keeps
				// them discoverable against both light and dark render frames and gives the text a
				// comfortably-sized hit target without adding a second, competing overlay control.
				var label = new TextBlock { Text = shortEdge + " " + shown.ToString("0.##", CultureInfo.InvariantCulture), FontSize = 9, Foreground = brush };
				var handle = new Border {
					Child = label,
					Background = new SolidColorBrush(Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)),
					BorderBrush = brush,
					BorderThickness = new Thickness(1),
					CornerRadius = new CornerRadius(2),
					Padding = new Thickness(3, 1, 3, 1),
					Tag = (edge, value),
					ToolTip = layoutInsets.Kind == "Margin"
						? "Drag to edit " + edge + "; click to toggle its Grid anchor."
						: "Drag to edit " + edge + "."
				};
				// The chip's opaque padded area must stay outside the selection frame: otherwise it
				// can win hit testing over a resize handle. Measure before adding to the Canvas so
				// each formatted value, including long negative margins, gets its real footprint.
				handle.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
				var size = handle.DesiredSize;
				var x = edge switch {
					"Left" => left - size.Width - 4,
					"Right" => right + 4,
					_ => (left + right - size.Width) / 2
				};
				var y = edge switch {
					"Top" => top - size.Height - 4,
					"Bottom" => bottom + 4,
					_ => (top + bottom - size.Height) / 2
				};
				layoutInsetLabels.Add(handle);
				overlay.Children.Add(handle);
				Canvas.SetLeft(handle, x);
				Canvas.SetTop(handle, y);
			}
		}
		if (bindingTelemetry.Count != 0)
		{
			var label = new TextBlock { Text = string.Format(DesignerText.Get("Designer.Surface.Binding", "Binding: {0}"), string.Join(", ", bindingTelemetry.Select(binding => binding.Property))), FontSize = 9, Foreground = Brushes.MediumPurple, Background = new SolidColorBrush(Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF)), Padding = new Thickness(2, 0, 2, 0), IsHitTestVisible = false };
			layoutInsetLabels.Add(label);
			overlay.Children.Add(label);
			Canvas.SetLeft(label, left);
			Canvas.SetTop(label, bottom + 19);
		}
	}

	/// <summary>Shows a gradient brush's draggable points (a linear gradient's Start and End with its stop markers, a
	/// radial one's Center, Origin and radii) over the element at <paramref name="bounds"/> (design coordinates);
	/// null or a non-gradient clears them. A drag raises <see cref="SurfaceBrushHandleDragCommitted"/> on release and
	/// previews the moved gradient meanwhile; the backend owns the source edit.</summary>
	public void SetBrushHandles(DesignerBrushInfo? brush, Rect bounds)
	{
		brushHandleBrush = BrushHandleLayout.HasHandles(brush) ? brush : null;
		brushHandleBounds = bounds;
		CancelBrushHandleDrag();
		LayoutBrushHandles();
	}

	void LayoutBrushHandles()
	{
		foreach (var visual in brushHandleVisuals)
			overlay.Children.Remove(visual);
		brushHandleVisuals.Clear();
		var brush = brushHandleDragPreview ?? brushHandleBrush;
		if (brush == null || brushHandleBounds.IsEmpty || pixelWidth == 0 || pixelHeight == 0)
			return;
		var bounds = brushHandleBounds;
		var handles = BrushHandleLayout.Handles(brush, bounds.X, bounds.Y, bounds.Width, bounds.Height);
		if (handles.Count == 0)
			return;
		var scale = EffectiveScale();
		var accent = new SolidColorBrush(SelectionColor);
		void Add(FrameworkElement element, double x, double y)
		{
			brushHandleVisuals.Add(element);
			overlay.Children.Add(element);
			Canvas.SetLeft(element, x);
			Canvas.SetTop(element, y);
		}
		if (brush.Kind == BrushEditModel.LinearKind)
		{
			var line = new Line {
				X1 = handles[0].X * scale, Y1 = handles[0].Y * scale, X2 = handles[1].X * scale, Y2 = handles[1].Y * scale,
				Stroke = accent, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false
			};
			brushHandleVisuals.Add(line);
			overlay.Children.Add(line);
			foreach (var marker in BrushHandleLayout.StopMarkers(brush, bounds.X, bounds.Y, bounds.Width, bounds.Height))
			{
				var fill = BrushEditModel.TryParseColor(marker.Color, out var color) ? new SolidColorBrush(color) : Brushes.Gray;
				Add(new Rectangle { Width = 7, Height = 7, Fill = fill, Stroke = Brushes.White, StrokeThickness = 1, IsHitTestVisible = false },
					marker.X * scale - 3.5, marker.Y * scale - 3.5);
			}
		}
		else
		{
			var center = handles[0];
			var radiusX = Math.Abs(handles[2].X - center.X) * scale;
			var radiusY = Math.Abs(handles[3].Y - center.Y) * scale;
			Add(new Ellipse { Width = radiusX * 2, Height = radiusY * 2, Stroke = accent, StrokeThickness = 1.5, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false },
				center.X * scale - radiusX, center.Y * scale - radiusY);
		}
		foreach (var handle in handles)
		{
			var dot = new Ellipse {
				Width = 11, Height = 11, Fill = Brushes.White, Stroke = accent, StrokeThickness = 2,
				Tag = new BrushHandleTag(handle.Name), Cursor = Cursors.Cross, ToolTip = string.Format(DesignerText.Get("Designer.Surface.MoveGradient", "Drag to move this point of the gradient: {0}"), handle.Name)
			};
			Add(dot, handle.X * scale - 5.5, handle.Y * scale - 5.5);
		}
	}

	/// <summary>The screen-space center of each gradient handle currently shown, for pointer-driven tests
	/// (an empty list when no gradient is selected or the handles are scrolled out of view).</summary>
	public IReadOnlyList<(string Name, Point Screen)> BrushHandleScreenPoints()
		=> brushHandleVisuals.Where(visual => visual.Tag is BrushHandleTag && visual.IsVisible)
			.Select(visual => (((BrushHandleTag)visual.Tag).Name, visual.PointToScreen(new Point(visual.Width / 2, visual.Height / 2))))
			.ToList();

	void UpdateBrushHandleDrag(Point surfacePoint)
	{
		if (brushHandleDrag == null || brushHandleBrush == null)
			return;
		var design = ToDesignPoint(surfacePoint);
		var b = brushHandleBounds;
		brushHandleDragPreview = BrushHandleLayout.Move(brushHandleBrush, brushHandleDrag, design.X, design.Y, b.X, b.Y, b.Width, b.Height);
		LayoutBrushHandles();
	}

	void CancelBrushHandleDrag()
	{
		if (brushHandleDrag == null && brushHandleDragPreview == null)
			return;
		brushHandleDrag = null;
		brushHandleDragPreview = null;
		if (IsMouseCaptured)
			ReleaseMouseCapture();
		Cursor = Cursors.Arrow;
		LayoutBrushHandles();
	}

	static bool TryGetBrushHandle(object source, out string name)
	{
		for (var element = source as DependencyObject; element != null; element = ParentOf(element))
		{
			if (element is FrameworkElement { Tag: BrushHandleTag tag })
			{
				name = tag.Name;
				return true;
			}
		}
		name = "";
		return false;
	}

	void AddLayoutInsetStub(double selectionEdge, double containerEdge, double crossAxis, bool horizontal, int outward, Brush brush)
	{
		// When the measured distance is exactly zero the endpoints coincide. Keep a small
		// directional stub so the edge remains discoverable, but preserve signed non-zero
		// measurements (an overflowing Canvas child can legitimately have a negative inset).
		var isZeroLength = Math.Abs(selectionEdge - containerEdge) < 0.01;
		if (isZeroLength)
			containerEdge = selectionEdge + outward * 6;
		var stub = new Line {
			Stroke = brush,
			StrokeThickness = 1,
			StrokeDashArray = new DoubleCollection { 2, 1 },
			Opacity = 0.8,
			IsHitTestVisible = false
		};
		if (horizontal)
		{
			stub.X1 = selectionEdge;
			stub.X2 = containerEdge;
			stub.Y1 = stub.Y2 = crossAxis;
		}
		else
		{
			stub.X1 = stub.X2 = crossAxis;
			stub.Y1 = selectionEdge;
			stub.Y2 = containerEdge;
		}
		layoutInsetStubs.Add(stub);
		overlay.Children.Add(stub);
		AddLayoutInsetEndpoint(selectionEdge, containerEdge, crossAxis, horizontal, isZeroLength, brush);
	}

	void AddLayoutInsetEndpoint(double selectionEdge, double containerEdge, double crossAxis,
		bool horizontal, bool isZeroLength, Brush brush)
	{
		if (isZeroLength)
		{
			// The legacy MarginStub used a compact circle when an explicit edge measured zero.
			// Keep it presentational here: the nearby label remains the sole drag/click target.
			var dot = new Ellipse {
				Width = 6,
				Height = 6,
				Fill = Brushes.White,
				Stroke = brush,
				StrokeThickness = 1,
				IsHitTestVisible = false
			};
			Canvas.SetLeft(dot, horizontal ? selectionEdge - 3 : crossAxis - 3);
			Canvas.SetTop(dot, horizontal ? crossAxis - 3 : selectionEdge - 3);
			layoutInsetEndpoints.Add(dot);
			overlay.Children.Add(dot);
			return;
		}
		var tipX = horizontal ? containerEdge : crossAxis;
		var tipY = horizontal ? crossAxis : containerEdge;
		// The endpoint points along the measured ruler rather than the nominal L/T/R/B side;
		// an overflowing child legitimately reverses that direction through a negative inset.
		var direction = Math.Sign(containerEdge - selectionEdge);
		PointCollection points;
		double left;
		double top;
		if (horizontal)
		{
			left = direction < 0 ? tipX : tipX - 6;
			top = tipY - 3;
			points = direction < 0
				? new PointCollection { new(0, 3), new(6, 0), new(6, 6) }
				: new PointCollection { new(6, 3), new(0, 0), new(0, 6) };
		}
		else
		{
			left = tipX - 3;
			top = direction < 0 ? tipY : tipY - 6;
			points = direction < 0
				? new PointCollection { new(3, 0), new(0, 6), new(6, 6) }
				: new PointCollection { new(3, 6), new(0, 0), new(6, 0) };
		}
		var arrow = new Polygon {
			Fill = brush,
			Stroke = Brushes.White,
			StrokeThickness = 0.5,
			IsHitTestVisible = false,
			Points = points
		};
		Canvas.SetLeft(arrow, left);
		Canvas.SetTop(arrow, top);
		layoutInsetEndpoints.Add(arrow);
		overlay.Children.Add(arrow);
	}

	void LayoutSelection()
	{
		if (pixelWidth == 0 || pixelHeight == 0 || designSelection.IsEmpty)
		{
			adornerLayer.ClearSelection();
			return;
		}
		// The adorner layer reports handles only for a non-empty label.
		adornerLayer.ShowSelection(designSelection, CanvasLocalViewport(), string.IsNullOrEmpty(selectionLabel) ? " " : selectionLabel);
	}

	readonly Dictionary<string, Rectangle> secondaryBoxes = new(StringComparer.Ordinal);
	readonly Dictionary<string, (double X, double Y, double W, double H)> secondaryBounds = new(StringComparer.Ordinal);

	// Drag-snap alignment guides: a vertical or horizontal line shown while an element is
	// being dragged near another element's edge/centre.
	readonly List<Rectangle> snapGuides = new();

	/// <summary>Shows snap alignment guides at the given design positions
	/// ((isVertical, position) pairs); empty clears them.</summary>
	public void SetSnapGuides(IReadOnlyList<(bool IsVertical, double Position)> guides)
	{
		foreach (var guide in snapGuides)
			overlay.Children.Remove(guide);
		snapGuides.Clear();
		foreach (var (isVertical, position) in guides)
		{
			var guide = new Rectangle {
				Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0x5D, 0x2A)),
				IsHitTestVisible = false,
				Tag = (isVertical, position)
			};
			snapGuides.Add(guide);
			overlay.Children.Add(guide);
			LayoutSnapGuideFromStored(guide);
		}
	}

	void LayoutSnapGuideFromStored(Rectangle guide)
	{
		if (guide.Tag is not (bool isVertical, double position))
			return;
		var scale = EffectiveScale();
		// Guides live inside viewportCanvas, whose own position carries origin+pan+margin -
		// map design units at the bare scale only (see CanvasLocalViewport).
		var width = viewportCanvas.Width;
		var height = viewportCanvas.Height;
		if (isVertical)
		{
			Canvas.SetLeft(guide, position * scale);
			Canvas.SetTop(guide, 0);
			guide.Width = 1;
			guide.Height = height;
		}
		else
		{
			Canvas.SetLeft(guide, 0);
			Canvas.SetTop(guide, position * scale);
			guide.Width = width;
			guide.Height = 1;
		}
	}

	// Grid row/column divider guides: shown while a Grid is selected, draggable to resize.
	readonly List<Rectangle> rowGuides = new();
	readonly List<Rectangle> colGuides = new();
	(double X, double Y, double W, double H) gridGuideRect;
	double[] gridRowOffsets = Array.Empty<double>();
	double[] gridColOffsets = Array.Empty<double>();
	readonly List<Rectangle> gridSplitRowRails = new();
	readonly List<Rectangle> gridSplitColRails = new();
	bool gridSplitRailsVisible;
	readonly List<FrameworkElement> layoutInsetLabels = new();
	readonly List<Line> layoutInsetStubs = new();
	readonly List<Shape> layoutInsetEndpoints = new();
	DesignerLayoutInsets? layoutInsets;
	IReadOnlyList<DesignerBindingInfo> bindingTelemetry = Array.Empty<DesignerBindingInfo>();
	Rect layoutInsetSelection;
	Rect? layoutInsetContainer;
	bool gridGuidesHitTest;
	string? layoutInsetDragEdge;
	double layoutInsetDragValue;
	readonly List<FrameworkElement> brushHandleVisuals = new();
	DesignerBrushInfo? brushHandleBrush;
	DesignerBrushInfo? brushHandleDragPreview;
	Rect brushHandleBounds;
	string? brushHandleDrag;
	sealed record BrushHandleTag(string Name);
	int gridGuideIndex = -1;
	bool gridGuideIsRow;
	string gridGuideName;
	Vector2 gridGuideStart;

	/// <summary>Shows the row/column divider guides over the given Grid (design-space rect
	/// plus divider offsets); pass empty offsets to hide.</summary>
	public void SetGridGuides(string name, double x, double y, double width, double height, double[] rowOffsets, double[] colOffsets)
	{
		foreach (var guide in rowGuides)
			overlay.Children.Remove(guide);
		foreach (var guide in colGuides)
			overlay.Children.Remove(guide);
		foreach (var rail in gridSplitRowRails)
			overlay.Children.Remove(rail);
		foreach (var rail in gridSplitColRails)
			overlay.Children.Remove(rail);
		rowGuides.Clear();
		colGuides.Clear();
		gridSplitRowRails.Clear();
		gridSplitColRails.Clear();
		gridSplitRailsVisible = false;
		gridGuideName = name;
		gridGuideRect = (x, y, width, height);
		gridRowOffsets = rowOffsets ?? Array.Empty<double>();
		gridColOffsets = colOffsets ?? Array.Empty<double>();
		if (gridRowOffsets.Length == 0 && gridColOffsets.Length == 0)
			return;
		for (var i = 1; i < gridRowOffsets.Length - 1; i++)
		{
			var guide = new Rectangle { Height = 1, Fill = new SolidColorBrush(Color.FromArgb(0xC0, 0x00, 0x78, 0xD4)), IsHitTestVisible = false };
			rowGuides.Add(guide);
			overlay.Children.Add(guide);
		}
		for (var i = 1; i < gridColOffsets.Length - 1; i++)
		{
			var guide = new Rectangle { Width = 1, Fill = new SolidColorBrush(Color.FromArgb(0xC0, 0x00, 0x78, 0xD4)), IsHitTestVisible = false };
			colGuides.Add(guide);
			overlay.Children.Add(guide);
		}
		LayoutGridGuides();
	}

	/// <summary>Shows the insertion rails while Ctrl is held over a selected Grid.  The existing
	/// blue lines remain the resize affordance; these amber mid-track rails make the otherwise
	/// invisible Ctrl-click split target discoverable without competing with ordinary selection.</summary>
	void SetGridSplitRailsVisible(bool visible)
	{
		if (gridSplitRailsVisible == visible)
			return;
		gridSplitRailsVisible = visible;
		if (!visible)
		{
			foreach (var rail in gridSplitRowRails)
				overlay.Children.Remove(rail);
			foreach (var rail in gridSplitColRails)
				overlay.Children.Remove(rail);
			gridSplitRowRails.Clear();
			gridSplitColRails.Clear();
			return;
		}
		for (var i = 0; i + 1 < gridRowOffsets.Length; i++)
		{
			var rail = new Rectangle { Height = 2, Fill = new SolidColorBrush(Color.FromArgb(0xD0, 0xF5, 0x9E, 0x0B)), IsHitTestVisible = false };
			gridSplitRowRails.Add(rail);
			overlay.Children.Add(rail);
		}
		for (var i = 0; i + 1 < gridColOffsets.Length; i++)
		{
			var rail = new Rectangle { Width = 2, Fill = new SolidColorBrush(Color.FromArgb(0xD0, 0xF5, 0x9E, 0x0B)), IsHitTestVisible = false };
			gridSplitColRails.Add(rail);
			overlay.Children.Add(rail);
		}
		LayoutGridGuides();
	}

	void LayoutGridGuides()
	{
		var scale = EffectiveScale();
		var (gx, gy, gw, gh) = gridGuideRect;
		// Guides live inside viewportCanvas - bare scale mapping only (see CanvasLocalViewport).
		var left = gx * scale;
		var top = gy * scale;
		for (var i = 0; i < rowGuides.Count; i++)
		{
			Canvas.SetLeft(rowGuides[i], left);
			Canvas.SetTop(rowGuides[i], top + gridRowOffsets[i + 1] * scale);
			rowGuides[i].Width = gw * scale;
		}
		for (var i = 0; i < colGuides.Count; i++)
		{
			Canvas.SetLeft(colGuides[i], left + gridColOffsets[i + 1] * scale);
			Canvas.SetTop(colGuides[i], top);
			colGuides[i].Height = gh * scale;
		}
		for (var i = 0; i < gridSplitRowRails.Count; i++)
		{
			var middle = (gridRowOffsets[i] + gridRowOffsets[i + 1]) / 2;
			Canvas.SetLeft(gridSplitRowRails[i], left);
			Canvas.SetTop(gridSplitRowRails[i], top + middle * scale - 1);
			gridSplitRowRails[i].Width = gw * scale;
		}
		for (var i = 0; i < gridSplitColRails.Count; i++)
		{
			var middle = (gridColOffsets[i] + gridColOffsets[i + 1]) / 2;
			Canvas.SetLeft(gridSplitColRails[i], left + middle * scale - 1);
			Canvas.SetTop(gridSplitColRails[i], top);
			gridSplitColRails[i].Height = gh * scale;
		}
	}

	/// <summary>Raised when a Grid row/column divider drag commits: (grid name, isRow, index, design position).</summary>
	public event EventHandler<(string Name, bool IsRow, int Index, double Position)> GridGuideDragCommitted;
	/// <summary>Raised when Ctrl-clicking an amber Grid insertion rail. Shift chooses a column;
	/// otherwise the click splits a row. Position is local to the Grid.</summary>
	public event EventHandler<(string Name, bool IsRow, double Position)> GridTrackSplitRequested;

	/// <summary>Whether Ctrl shows the amber insertion rails and Ctrl-click splits a track. A
	/// backend without a split mutation turns this off so Ctrl-click keeps its ordinary
	/// multi-selection meaning over a selected grid.</summary>
	public bool GridTrackSplitEnabled { get; set; } = true;

	/// <summary>The grid whose divider guides are shown (null when hidden) and its row/column
	/// boundaries, local to that grid. Read-only state for automation and tests.</summary>
	public string? GridGuideName => gridRowOffsets.Length == 0 && gridColOffsets.Length == 0 ? null : gridGuideName;
	public IReadOnlyList<double> GridGuideRowOffsets => gridRowOffsets;
	public IReadOnlyList<double> GridGuideColumnOffsets => gridColOffsets;

	bool TryRequestGridTrackSplit(Vector2 designPoint)
	{
		if (!GridTrackSplitEnabled || gridGuideName == null || (gridRowOffsets.Length == 0 && gridColOffsets.Length == 0))
			return false;
		var (gx, gy, gw, gh) = gridGuideRect;
		if (designPoint.X <= gx || designPoint.X >= gx + gw || designPoint.Y <= gy || designPoint.Y >= gy + gh)
			return false;
		var isRow = !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
		var offsets = isRow ? gridRowOffsets : gridColOffsets;
		var local = isRow ? designPoint.Y - gy : designPoint.X - gx;
		var tolerance = 4 / EffectiveScale();
		var onInsertionRail = Enumerable.Range(0, Math.Max(0, offsets.Length - 1))
			.Any(index => Math.Abs(local - (offsets[index] + offsets[index + 1]) / 2) <= tolerance);
		if (!onInsertionRail)
			return false;
		GridTrackSplitRequested?.Invoke(this, (gridGuideName, isRow, local));
		return true;
	}

	void UpdateGridSplitRailVisibility(Point surfacePoint)
	{
		var designPoint = ToDesignPoint(surfacePoint);
		var (gx, gy, gw, gh) = gridGuideRect;
		SetGridSplitRailsVisible(GridTrackSplitEnabled && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
			&& designPoint.X > gx && designPoint.X < gx + gw && designPoint.Y > gy && designPoint.Y < gy + gh);
	}

	/// <summary>The design-space divider under a point, as (isRow, index), or null.</summary>
	(bool IsRow, int Index)? GridGuideAt(Vector2 designPoint)
	{
		if (gridRowOffsets.Length == 0 && gridColOffsets.Length == 0)
			return null;
		var (gx, gy, gw, gh) = gridGuideRect;
		var tolerance = 4 / EffectiveScale();
		return GridGuideHitTester.Find(designPoint.X, designPoint.Y, gx, gy, gw, gh,
			gridRowOffsets, gridColOffsets, tolerance);
	}

	bool gridGuideDragActive;
	Vector2 gridGuideDragStart;

	void BeginGridGuideDrag(bool isRow, int index, Vector2 start)
	{
		gridGuideIsRow = isRow;
		gridGuideIndex = index;
		gridGuideDragActive = true;
		gridGuideDragStart = start;
	}

	void UpdateGridGuideDrag(Vector2 current)
	{
		if (!gridGuideDragActive || gridGuideName == null)
			return;
		var (gx, gy, gw, gh) = gridGuideRect;
		var offsets = gridGuideIsRow ? gridRowOffsets : gridColOffsets;
		if (gridGuideIndex + 1 >= offsets.Length)
			return;
		var originalOffset = offsets[gridGuideIndex + 1];
		var scale = EffectiveScale();
		if (gridGuideIsRow)
		{
			var y = (gy + originalOffset + (current.Y - gridGuideDragStart.Y)) * scale;
			if (gridGuideIndex < rowGuides.Count)
			{
				Canvas.SetTop(rowGuides[gridGuideIndex], y);
				rowGuides[gridGuideIndex].Width = gw * scale;
			}
		}
		else
		{
			var x = (gx + originalOffset + (current.X - gridGuideDragStart.X)) * scale;
			if (gridGuideIndex < colGuides.Count)
			{
				Canvas.SetLeft(colGuides[gridGuideIndex], x);
				colGuides[gridGuideIndex].Height = gh * scale;
			}
		}
	}

	void EndGridGuideDrag(Vector2 end)
	{
		gridGuideDragActive = false;
		if (gridGuideName == null)
			return;
		var (gx, gy, _, _) = gridGuideRect;
		var offsets = gridGuideIsRow ? gridRowOffsets : gridColOffsets;
		if (gridGuideIndex + 1 < offsets.Length)
		{
			var originalOffset = offsets[gridGuideIndex + 1];
			var position = gridGuideIsRow
				? gy + originalOffset + (end.Y - gridGuideDragStart.Y)
				: gx + originalOffset + (end.X - gridGuideDragStart.X);
			GridGuideDragCommitted?.Invoke(this, (gridGuideName, gridGuideIsRow, gridGuideIndex, position));
		}
		gridGuideIndex = -1;
	}

	/// <summary>Shows light dashed outlines for the secondary (multi-selected) elements.</summary>
	public void SetSecondarySelection(IReadOnlyList<(string Name, double X, double Y, double Width, double Height)> elements)
	{
		foreach (var box in secondaryBoxes.Values)
			overlay.Children.Remove(box);
		secondaryBoxes.Clear();
		secondaryBounds.Clear();
		foreach (var (name, x, y, width, height) in elements)
		{
			var box = new Rectangle {
				Stroke = new SolidColorBrush(SelectionColor),
				StrokeThickness = 1,
				StrokeDashArray = new DoubleCollection { 2, 2 },
				IsHitTestVisible = false
			};
			secondaryBoxes[name] = box;
			secondaryBounds[name] = (x, y, width, height);
			overlay.Children.Add(box);
			LayoutSecondaryBox(name);
		}
	}

	void LayoutSecondaryBox(string name)
	{
		if (!secondaryBoxes.TryGetValue(name, out var box) || !secondaryBounds.TryGetValue(name, out var b))
			return;
		var scale = EffectiveScale();
		// Boxes live inside viewportCanvas - bare scale mapping only (see CanvasLocalViewport).
		Canvas.SetLeft(box, b.X * scale);
		Canvas.SetTop(box, b.Y * scale);
		box.Width = b.W * scale;
		box.Height = b.H * scale;
	}

	readonly Dictionary<string, Border> tabOrderBadges = new(StringComparer.Ordinal);
	readonly Dictionary<string, (double X, double Y)> tabOrderBounds = new(StringComparer.Ordinal);

	/// <summary>Shows a small numbered badge near every element that reports a TabIndex -
	/// matching RemoteFormsDesignerControl's own tab-order badge overlay. Empty clears them
	/// (toggling the view off, or a tree rebuild while it's off).</summary>
	public void SetTabOrderBadges(IReadOnlyList<(string Name, double X, double Y, string TabIndex)> badges)
	{
		foreach (var badge in tabOrderBadges.Values)
			overlay.Children.Remove(badge);
		tabOrderBadges.Clear();
		tabOrderBounds.Clear();
		foreach (var (name, x, y, tabIndex) in badges)
		{
			var badge = new Border {
				Background = Brushes.RoyalBlue,
				CornerRadius = new CornerRadius(8),
				Padding = new Thickness(5, 1, 5, 1),
				IsHitTestVisible = false,
				Child = new TextBlock {
					Text = tabIndex, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11
				}
			};
			tabOrderBadges[name] = badge;
			tabOrderBounds[name] = (x, y);
			overlay.Children.Add(badge);
			LayoutTabOrderBadge(name);
		}
	}

	void LayoutTabOrderBadge(string name)
	{
		if (!tabOrderBadges.TryGetValue(name, out var badge) || !tabOrderBounds.TryGetValue(name, out var b))
			return;
		var scale = EffectiveScale();
		Canvas.SetLeft(badge, b.X * scale - 5);
		Canvas.SetTop(badge, b.Y * scale - 8);
	}

	public void ClearSelection()
	{
		designSelection = Rect.Empty;
		selectionName = null;
		selectionLabel = null;
		adornerLayer.ClearSelection();
		SetLayoutInsets(null, Rect.Empty);
		SetBrushHandles(null, Rect.Empty);
	}

	/// <summary>The selected element's key, or null when nothing is selected.</summary>
	public string? SelectedKey => selectionName;

	/// <summary>
	/// Paints an opaque page behind the rendered frame, exactly its size. For a framework whose
	/// root has no background of its own (a WPF Window/UserControl), where the canvas pattern would
	/// otherwise show through the page. Null (the default) leaves the frame as rendered; inside a
	/// device or window body it then lies on the empty screen or window of the previewed theme.
	/// </summary>
	public Brush? FrameBackground
	{
		get => frameBackground;
		set {
			frameBackground = value;
			UpdateFrameBackdrop();
		}
	}
	Brush? frameBackground;

	static readonly Brush EmptyDarkPage = CreateEmptyDarkPage();
	static Brush CreateEmptyDarkPage()
	{
		var brush = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));
		brush.Freeze();
		return brush;
	}

	// The body is as large as the page and painted in the colour of its edge.
	void UpdateFrameBackdrop()
		=> frameBackdrop.Background = frameBackground ?? (deviceChrome == null ? null : IsDarkPreview ? EmptyDarkPage : Brushes.White);

	/// <summary>
	/// Optional device body drawn around the design preview. Set by a backend that knows it is
	/// previewing a specific device; null (the default) keeps the plain bitmap. Hit testing and
	/// design coordinates are unaffected: the body is drawn around the design rect, and the
	/// screen mask only clips the bitmap.
	/// </summary>
	public DesignerDeviceChrome? DeviceChrome {
		get => deviceChrome;
		set {
			if (ReferenceEquals(deviceChrome, value))
				return;
			deviceChrome = value;
			ApplyViewport();
		}
	}

	DesignerWindowChrome? lastWindowChrome;
	bool windowChromeApplied, lastWindowChromeShow, lastWindowChromeFollowSystem;

	/// <summary>Whether a press on the IDE-drawn window title bar picks the design root, as it does in a
	/// designer whose root is a window with a default event (a WinForms Form's Load, a WPF Window's
	/// Loaded): a click selects the window and a double-click opens that handler. Off, the title
	/// bar hits no element. A drag from it always starts a rubber band, since the root is never dragged.</summary>
	public bool WindowTitleBarSelectsRoot { get; set; }

	/// <summary>True when <paramref name="surfacePoint"/> (relative to this surface) lies on the drawn
	/// desktop window title bar.</summary>
	public bool IsOverWindowTitleBar(Point surfacePoint)
	{
		if (DesktopTitleHeight <= 0 || chromeTitleBar.Visibility != Visibility.Visible || chromeTitleBar.Width <= 0)
			return false;
		var local = TranslatePoint(surfacePoint, chromeTitleBar);
		return local.X >= 0 && local.Y >= 0 && local.X < chromeTitleBar.Width && local.Y < chromeTitleBar.Height;
	}

	/// <summary>
	/// Frames the design as the window a host described (<see cref="DesignerSessionState.WindowChrome"/>),
	/// in the style the Options choose, or removes the frame for null. Cheap to call on every
	/// snapshot: the frame is rebuilt only when the description or the Options changed.
	/// </summary>
	public void ApplyWindowChrome(DesignerWindowChrome? window)
	{
		bool show = DesignerWindowChromeOptions.Show, followSystem = DesignerWindowChromeOptions.FollowsSystem;
		if (windowChromeApplied && SameWindowChrome(window, lastWindowChrome)
			&& show == lastWindowChromeShow && followSystem == lastWindowChromeFollowSystem)
			return;
		windowChromeApplied = true;
		lastWindowChrome = window == null ? null : new DesignerWindowChrome {
			Platform = window.Platform, Title = window.Title, MinimizeBox = window.MinimizeBox, MaximizeBox = window.MaximizeBox, CloseBox = window.CloseBox,
		};
		lastWindowChromeShow = show;
		lastWindowChromeFollowSystem = followSystem;
		DeviceChrome = window == null || !show ? null : DesignerDeviceChrome.ForWindow(window, followSystem);
	}

	static bool SameWindowChrome(DesignerWindowChrome? a, DesignerWindowChrome? b) =>
		a == null ? b == null
		: b != null && a.Platform == b.Platform && a.Title == b.Title
			&& a.MinimizeBox == b.MinimizeBox && a.MaximizeBox == b.MaximizeBox && a.CloseBox == b.CloseBox;

	/// <summary>Empty margin around the design bitmap: the usual canvas margin plus the device
	/// body's thickness, so a fit-to-view leaves the whole body visible.</summary>
	double ChromeMargin => CanvasMargin + (deviceChrome?.BezelThickness ?? 0);
	double DesktopTitleHeight => deviceChrome?.Kind == DesignerDeviceKind.DesktopWindow ? deviceChrome.TitleBarHeight : 0;

	/// <summary>The scroll metrics of the design area, in surface pixels (tests, DevFlow).</summary>
	public DesignSurfaceScrollStatus ScrollStatus => new(
		scroller.ExtentWidth, scroller.ExtentHeight,
		scroller.ViewportWidth, scroller.ViewportHeight,
		scroller.HorizontalOffset, scroller.VerticalOffset,
		scroller.ScrollableWidth, scroller.ScrollableHeight);

	/// <summary>
	/// Translates a control-local WPF point (every caller passes <c>e.GetPosition(this)</c>,
	/// i.e. relative to THIS control, which includes the toolbar row above <see cref="scroller"/>)
	/// into design coordinates through the viewport. Points outside the design area map outside
	/// its bounds; the child's hit-test then reports nothing for them, so clicks on empty
	/// surface space resolve to the root.
	/// </summary>
	public Vector2 ToDesignPoint(Point point)
	{
		if (pixelWidth == 0 || pixelHeight == 0 || scroller.ViewportWidth == 0)
			return new Vector2((float)point.X, (float)point.Y);
		// `point` is relative to `this` (the whole control, toolbar included); the formula
		// below only adds the SCROLL offset, which silently assumed `point` was already
		// relative to `scroller` - `this`'s own origin sits above `scroller`'s by the
		// toolbar's height, a FIXED offset this was missing entirely. That made every mouse
		// gesture (clicks, drags, resize handles) resolve to a design-space point shifted
		// down by the toolbar's height: confirmed live by comparing od.winui-designer.
		// surface-geometry's reported (correct) handle screen position against a real
		// synthetic click there - HandleAt() never recognized it as a handle at all, so a
		// resize-handle drag silently fell back to a plain element-drag at whatever the
		// wrong point resolved to (observed: resizing PrimaryButton's handle actually dragged
		// RootStack, its parent, because the mis-shifted point landed on it instead).
		// TranslatePoint gives the correct scroller-relative point regardless of how the
		// toolbar/scroller are laid out, rather than hardcoding its height.
		var scrollerPoint = TranslatePoint(point, scroller);
		var (dx, dy) = CurrentViewport().SurfaceToDesign(scrollerPoint.X + scroller.HorizontalOffset, scrollerPoint.Y + scroller.VerticalOffset);
		return new Vector2((float)dx, (float)dy);
	}

	/// <summary>The shared design-space-to-surface coordinate math (see
	/// <see cref="DesignViewport"/>), computed from this control's own viewport size and
	/// zoom/pan state. Every layout/hit-test method that used to inline this math now goes
	/// through here - same formulas, one place. <see cref="CanvasMargin"/> is folded into the
	/// pan so every conversion through this viewport automatically accounts for the frame's
	/// empty-canvas offset - the ONLY place the margin is applied, matching
	/// <see cref="ApplyViewport"/> which positions the frame through this same viewport.
	/// <para>
	/// Computed against the scroller's OWN size, never its ViewportWidth/Height: the viewport
	/// shrinks by a scrollbar whenever the content overflows, so fitting to it let the scale
	/// decide whether scrollbars show, which then decided the scale - a tall design oscillated
	/// between two scales (measured with a 400x700 MAUI page: viewport 187/170, scale 1.0/0.909).
	/// The WPF canvas computes from its host size for the same reason.
	/// </para></summary>
	DesignViewport CurrentViewport()
	{
		var title = DesktopTitleHeight;
		// Placement (top-left anchored, never centred) is DesignViewport's one policy; only the scale is decided here.
		DesignViewport viewport;
		if (fitMode && title > 0) {
			var width = FitInnerExtent(FitBasisWidth);
			var height = FitInnerExtent(FitBasisHeight);
			var scale = pixelWidth == 0 || pixelHeight == 0 ? 1.0 : Math.Min(width / pixelWidth, height / (pixelHeight + title));
			viewport = DesignViewport.Zoom(pixelWidth, pixelHeight, width, height, scale, panX + ChromeMargin, panY + ChromeMargin);
		} else {
			viewport = fitMode
				? DesignViewport.Fit(pixelWidth, pixelHeight, FitInnerExtent(FitBasisWidth), FitInnerExtent(FitBasisHeight), 1.0, panX + ChromeMargin, panY + ChromeMargin)
				: DesignViewport.Zoom(pixelWidth, pixelHeight, FitBasisWidth, FitBasisHeight, zoomScale, panX + ChromeMargin, panY + ChromeMargin);
		}
		// The body is shifted down by the whole scaled title height so the desktop window's title bar sits at the top margin.
		return title > 0 ? viewport.Offset(0, title * viewport.Scale) : viewport;
	}

	// Fit must leave room for the CanvasMargin that the frame is offset by on every side.
	// Fitting to the whole basis and then adding the margin pushed the frame CanvasMargin past
	// the right/bottom edges, so "Fit" clipped the bottom-right resize handle out of view.
	static double FitInnerExtent(double basis) => basis > CanvasMargin * 2 ? basis - CanvasMargin * 2 : basis;

	double FitBasisWidth => scroller.ActualWidth > 0 ? scroller.ActualWidth : scroller.ViewportWidth;
	double FitBasisHeight => scroller.ActualHeight > 0 ? scroller.ActualHeight : scroller.ViewportHeight;

	double EffectiveScale() => CurrentViewport().Scale;

	/// <summary>
	/// Draws the device body around the design rect, clips the rendered page to the device's
	/// screen silhouette, and lays out the home indicator. All lengths are design units scaled by
	/// the canvas zoom; the body overflows <see cref="viewportCanvas"/> deliberately.
	/// </summary>
	void LayoutDeviceChrome(double scale)
	{
		var chrome = deviceChrome;
		var on = chrome != null && viewportCanvas.Width > 0 && viewportCanvas.Height > 0;
		UpdateFrameBackdrop();
		chromeBody.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
		chromeHomeBar.Visibility = on && chrome!.HomeIndicator ? Visibility.Visible : Visibility.Collapsed;
		chromeNotch.Visibility = Visibility.Collapsed;
		chromeTitleBar.Visibility = on && chrome!.Kind == DesignerDeviceKind.DesktopWindow ? Visibility.Visible : Visibility.Collapsed;
		if (!on) {
			chromeTitleBar.Child = null;
			framePresenter.Visual.OpacityMask = null;
			framePresenter.Visual.Clip = null;
			return;
		}

		double bezel = chrome!.BezelThickness * scale;
		bool desktopWindow = chrome.Kind == DesignerDeviceKind.DesktopWindow;
		double titleHeight = desktopWindow ? Math.Max(1, chrome.TitleBarHeight * scale) : 0;
		double corner = Math.Max(0, chrome.ScreenCornerRadius + chrome.BezelThickness) * scale;
		chromeBody.Width = viewportCanvas.Width + bezel * 2;
		chromeBody.Height = viewportCanvas.Height + bezel * 2 + titleHeight;
		Canvas.SetLeft(chromeBody, -bezel);
		Canvas.SetTop(chromeBody, -bezel - titleHeight);
		if (desktopWindow) {
			var palette = DesignerWindowFrame.PaletteFor(chrome.WindowStyle, IsDarkPreview);
			double windowCorner = DesignerWindowFrame.CornerRadius(chrome.WindowStyle) * scale;
			chromeBody.CornerRadius = new CornerRadius(windowCorner, windowCorner, 0, 0);
			chromeBody.Background = palette.Edge;
			chromeBody.BorderBrush = palette.Edge;
			chromeBody.BorderThickness = new Thickness(0);
			chromeTitleBar.Width = viewportCanvas.Width;
			chromeTitleBar.Height = titleHeight;
			chromeTitleBar.CornerRadius = new CornerRadius(Math.Max(0, windowCorner - bezel), Math.Max(0, windowCorner - bezel), 0, 0);
			chromeTitleBar.Background = palette.TitleBar;
			chromeTitleBar.BorderThickness = new Thickness(0);
			chromeTitleBar.Child = DesignerWindowFrame.CreateCaption(chrome, palette, viewportCanvas.Width, titleHeight, scale);
			Canvas.SetLeft(chromeTitleBar, 0);
			Canvas.SetTop(chromeTitleBar, -titleHeight);
		} else {
			chromeBody.CornerRadius = new CornerRadius(corner);
			chromeBody.Background = chrome.BodyBrush;
			chromeBody.BorderBrush = chrome.EdgeBrush;
			chromeBody.BorderThickness = new Thickness(Math.Max(1, scale));
		}

		// No Clip/OpacityMask on the image: LibreWPF's compositor drops the whole image when either
		// is applied to it, leaving only the body. Screen rounding is a separate concern; the body
		// and the cut-out are drawn around/over an unclipped page.
		framePresenter.Visual.OpacityMask = null;
		framePresenter.Visual.Clip = null;

		double notchWidth = 0, notchHeight = 0, notchTop = 0;
		double notchCorner = 0;
		switch (chrome.Notch) {
			case DesignerNotchKind.Island:
				notchWidth = viewportCanvas.Width * 0.30;
				notchHeight = Math.Max(notchWidth * 0.29, 8 * scale);
				notchTop = viewportCanvas.Height * 0.010;
				notchCorner = notchHeight / 2;
				break;
			case DesignerNotchKind.Notch:
				notchWidth = viewportCanvas.Width * 0.62;
				notchHeight = Math.Max(viewportCanvas.Height * 0.032, 10 * scale);
				notchTop = 0;
				notchCorner = notchHeight * 0.45;
				break;
		}

		chromeNotch.Visibility = notchWidth > 0 ? Visibility.Visible : Visibility.Collapsed;
		if (notchWidth > 0) {
			chromeNotch.Width = notchWidth;
			chromeNotch.Height = notchHeight;
			chromeNotch.CornerRadius = chrome.Notch == DesignerNotchKind.Notch
				? new CornerRadius(0, 0, notchCorner, notchCorner)
				: new CornerRadius(notchCorner);
			chromeNotch.Background = chrome.BodyBrush;
			Canvas.SetLeft(chromeNotch, (viewportCanvas.Width - notchWidth) / 2);
			Canvas.SetTop(chromeNotch, notchTop);
		}

		if (chrome.HomeIndicator) {
			double width = viewportCanvas.Width * 0.33;
			double height = Math.Max(1.5, 5 * scale);
			double bottom = Math.Max(2, 8 * scale);
			chromeHomeBar.Width = width;
			chromeHomeBar.Height = height;
			chromeHomeBar.RadiusX = height / 2;
			chromeHomeBar.RadiusY = height / 2;
			chromeHomeBar.Fill = chrome.HomeIndicatorBrush;
			Canvas.SetLeft(chromeHomeBar, (viewportCanvas.Width - width) / 2);
			Canvas.SetTop(chromeHomeBar, viewportCanvas.Height - height - bottom);
		}
	}

	/// <summary>The viewport for elements that live INSIDE <see cref="viewportCanvas"/> (the
	/// selection adorner layer, snap/grid guides): the frame's Canvas position already carries
	/// origin+pan+margin, so overlays must map design units at the bare scale - re-applying
	/// the origin/pan would double-shift them off the rendered bitmap.</summary>
	DesignViewport CanvasLocalViewport()
	{
		var viewport = CurrentViewport();
		return DesignViewport.Scaled(viewport.DesignWidth, viewport.DesignHeight, viewport.Scale);
	}


	/// <summary>True when the pointer is over the toolbar, where pick/pan must not fire.</summary>
	bool IsOverToolbar(Point position) => position.Y <= 0;

	/// <summary>
	/// True when the pressed element lies inside the design canvas, or the press is on the half of
	/// a resize handle or frame edge that reaches past the design into the empty content area.
	/// Presses elsewhere (the ScrollViewer's scrollbars, the rest of the empty area) must pass
	/// through untouched, or the scrollbars would never receive the mouse-down and their thumbs
	/// could not be dragged. What lies in <see cref="ExtensionLayer"/>, such as the small tag of a control, takes its presses itself,
	/// also where it covers a handle.
	/// </summary>
	bool IsDesignInteraction(object originalSource, Point position)
	{
		var source = originalSource as DependencyObject;
		while (source != null)
		{
			if (ReferenceEquals(source, viewportCanvas))
				return true;
			if (source is System.Windows.Controls.Primitives.ScrollBar || ReferenceEquals(source, ExtensionLayer))
				return false;
			if (ReferenceEquals(source, scroller))
			{
				var designPoint = ToDesignPoint(position);
				return HasRender && (HandleAt(designPoint) != null || PageResizeEnabled && FrameResizeEdgeAt(designPoint) != null);
			}
			source = ParentOf(source);
		}
		return false;
	}

	/// <summary>Whether a press that is no design interaction is on the empty canvas beside the design: not on a scrollbar, nor on
	/// what lies in <see cref="ExtensionLayer"/>.</summary>
	bool IsBesideDesign(object originalSource, Point position)
	{
		var place = TranslatePoint(position, scroller);
		if (!HasRender || place.X < 0 || place.Y < 0 || place.X >= scroller.ViewportWidth || place.Y >= scroller.ViewportHeight)
			return false;
		for (var source = originalSource as DependencyObject; source != null; source = ParentOf(source))
		{
			if (ReferenceEquals(source, scroller))
				return true;
			if (source is System.Windows.Controls.Primitives.ScrollBar || ReferenceEquals(source, ExtensionLayer) || ReferenceEquals(source, viewportCanvas))
				return false;
		}
		return false;
	}

	/// <summary>A press outside the design. On the empty canvas it clears the selection, unless the press belongs to something else:
	/// Ctrl adds to the selection, Space moves the canvas, and a tool chosen in the Toolbox waits for its place.</summary>
	void PressOutsideDesign(object originalSource, Point position, bool adds)
	{
		if (!adds && !spacePanning && !middlePanning && IsBesideDesign(originalSource, position) && ChosenTool?.Invoke() == null)
			EmptyCanvasPressed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>The parent, also of a text: a press in a RichTextBox comes from a Run or the FlowDocument, which are no visuals.</summary>
	static DependencyObject? ParentOf(DependencyObject element)
		=> element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

	void OnScrollChanged(object sender, ScrollChangedEventArgs e) => ApplyViewport();

	void ApplyViewport()
	{
		if (pixelWidth == 0 || pixelHeight == 0 || scroller.ViewportWidth == 0 || scroller.ViewportHeight == 0)
			return;
		var viewport = CurrentViewport();
		var scale = viewport.Scale;
		var origin = viewport.BaseOrigin;
		// Content spans the design at the current zoom, top-left anchored (in Fit and zoomed alike) so the scroll range
		// covers the whole design; when the design fits there is no scroll range. The design rect is placed at
		// a FIXED content position - the ScrollViewer moves it on screen as the scroll
		// offsets change, which is what makes the scrollbars actually scroll the canvas.
		// A fixed margin keeps the design bitmap off the edges, surrounded by the dotted
		// empty-canvas EdgePattern (see DesignerCanvas).
		contentCanvas.Width = Math.Max(scroller.ViewportWidth, pixelWidth * scale + ChromeMargin * 2);
		contentCanvas.Height = Math.Max(scroller.ViewportHeight, (pixelHeight + DesktopTitleHeight) * scale + ChromeMargin * 2);
		// A scrollbar that is shown only when the content overflows decides, once it appears, to shrink the viewport by its own
		// width, which moves the centred frame and re-runs this method; with a design far smaller than the pane the scrollbars
		// kept toggling (measured: viewport 2451x518 <-> 2434x501 and the frame x 633 <-> 625, a 2434-wide pane for a 1280-wide
		// design). Decide per axis from the scroller's OWN size, which a scrollbar cannot change, like CurrentViewport does:
		// when the design plus its margins fits, that axis has no scrollbar at all.
		var needsHorizontal = DesignViewport.NeedsScrollBar(pixelWidth * scale, ChromeMargin * 2, FitBasisWidth);
		var needsVertical = DesignViewport.NeedsScrollBar((pixelHeight + DesktopTitleHeight) * scale, ChromeMargin * 2, FitBasisHeight);
		scroller.HorizontalScrollBarVisibility = needsHorizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		scroller.VerticalScrollBarVisibility = needsVertical ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
		// BaseOrigin already has CanvasMargin folded in through viewport.PanX/PanY (see
		// CurrentViewport) - reading the raw panX/panY fields here instead (as a previous pass did) placed the rendered
		// frame CanvasMargin short of where every other conversion (ToDesignPoint,
		// SurfaceGeometry, CanvasLocalViewport) expected it, so the bitmap, selection outline
		// and click hit-testing all disagreed by a fixed 32px offset.
		Canvas.SetLeft(viewportCanvas, origin.X);
		Canvas.SetTop(viewportCanvas, origin.Y);
		// The outer corner: of the device's body or title bar, if there is one.
		PaperOrigin = new Point(CanvasMargin + panX - scroller.HorizontalOffset, CanvasMargin + panY - scroller.VerticalOffset);
		viewportCanvas.Width = pixelWidth * scale;
		viewportCanvas.Height = pixelHeight * scale;
		frameBackdrop.Width = viewportCanvas.Width;
		frameBackdrop.Height = viewportCanvas.Height;
		// The image must fill the design-size canvas: without explicit size it renders at
		// the bitmap's natural DIP size (1 design unit = 1 DIP), which at fit scale is about
		// 2x too large and drifts from the selection outline.
		framePresenter.Resize(CurrentViewport());
		LayoutDeviceChrome(scale);
		UpdateGridlines(viewportCanvas.Width, viewportCanvas.Height, scale);
		LayoutSelection();
		foreach (var name in secondaryBounds.Keys)
			LayoutSecondaryBox(name);
		foreach (var name in tabOrderBounds.Keys)
			LayoutTabOrderBadge(name);
		LayoutGridGuides();
		LayoutLayoutInsets();
		LayoutBrushHandles();
		foreach (var guide in snapGuides)
			LayoutSnapGuideFromStored(guide);
		LayoutTextEditor();
		ViewportChanged?.Invoke(this, EventArgs.Empty);
	}

	protected override void OnViewportStateChanged() => ApplyViewport();

	protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
	{
		base.OnDpiChanged(oldDpi, newDpi);
		// The window is on another screen, which may need another frame (SharpZoom).
		ViewportChanged?.Invoke(this, EventArgs.Empty);
	}

	protected override void OnFitView()
	{
		scroller.ScrollToHorizontalOffset(0);
		scroller.ScrollToVerticalOffset(0);
	}

	protected override void OnGridlinesChanged()
		=> UpdateGridlines(viewportCanvas.Width, viewportCanvas.Height, EffectiveScale());

	/// <summary>The resize handle under a design-space point, or null - delegates to the
	/// shared adorner layer (same tolerance/center-third-is-move logic as before).</summary>
	string HandleAt(Vector2 designPoint)
		=> adornerLayer.HandleAt(new Point(designPoint.X, designPoint.Y), CanvasLocalViewport());

	/// <summary>Places the inline text editor for the stored design rect at the current zoom.</summary>
	void LayoutTextEditor()
	{
		if (!textEditing || pixelWidth == 0)
			return;
		var scale = EffectiveScale();
		Canvas.SetLeft(textEditor, textEditRect.X * scale);
		Canvas.SetTop(textEditor, textEditRect.Y * scale);
		textEditor.Width = textEditRect.Width * scale;
		textEditor.Height = textEditRect.Height * scale;
		textEditor.FontSize = 14 * scale;
	}

	void OnTextEditorKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Enter)
		{
			EndTextEdit(commit: true);
			e.Handled = true;
		}
		else if (e.Key == Key.Escape)
		{
			EndTextEdit(commit: false);
			e.Handled = true;
		}
	}

	void OnTextEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
	{
		if (textEditing)
			EndTextEdit(commit: true);
	}

	/// <summary>Closes the inline editor; <paramref name="commit"/> raises <see cref="TextEditCommitted"/>.</summary>
	public void EndTextEdit(bool commit)
	{
		if (!textEditing)
			return;
		var text = textEditor.Text;
		textEditing = false;
		textEditor.Visibility = Visibility.Collapsed;
		if (commit)
			TextEditCommitted?.Invoke(this, text);
	}

	/// <summary>Raised when the user picks a canvas size preset; arg is "phone"/"tablet"/"desktop"/"reset".</summary>
	public event EventHandler<string> SizePresetRequested;
	public IReadOnlyList<string> SizePresetKeys => sizePresetKeys;

	/// <summary>Replaces the design-size choices advertised by this surface. <c>Auto</c> is
	/// always present; framework hosts supply only the form factors their project can target.
	/// This keeps a desktop-only project from implying that it can be previewed as a phone or tablet.</summary>
	public void SetSizePresets(IEnumerable<DesignSizePreset> presets)
	{
		ArgumentNullException.ThrowIfNull(presets);
		var values = presets.Where(p => !string.IsNullOrWhiteSpace(p.Key) && !string.IsNullOrWhiteSpace(p.Label)).ToArray();
		var oldKey = DesignSizeCombo.SelectedIndex > 0 && DesignSizeCombo.SelectedIndex <= sizePresetKeys.Length
			? sizePresetKeys[DesignSizeCombo.SelectedIndex - 1]
			: null;
		syncingSizeCombo = true;
		sizePresetKeys = values.Select(p => p.Key).ToArray();
		DesignSizeCombo.Items.Clear();
		DesignSizeCombo.Items.Add("Auto");
		foreach (var preset in values)
			DesignSizeCombo.Items.Add(preset.Label);
		var index = oldKey == null ? -1 : Array.IndexOf(sizePresetKeys, oldKey);
		DesignSizeCombo.SelectedIndex = index < 0 ? 0 : index + 1;
		syncingSizeCombo = false;
		// A runtime can withdraw a previously available form factor after it learns the
		// project's targets. Keep the host viewport in lockstep with the visible Auto choice.
		if (oldKey != null && index < 0)
			SizePresetRequested?.Invoke(this, "reset");
	}

	/// <summary>Enables right, bottom and corner frame-edge drags that resize a backend's
	/// preview-only design viewport. This is off by default because most designers bind root size
	/// directly to authored source rather than to a design-size setting.</summary>
	public bool PageResizeEnabled { get; set; }

	bool syncingSizeCombo;

	void OnSizePresetSelected(object sender, SelectionChangedEventArgs e)
	{
		if (syncingSizeCombo || DesignSizeCombo.SelectedIndex <= 0)
			return;
		SizePresetRequested?.Invoke(this, sizePresetKeys[DesignSizeCombo.SelectedIndex - 1]);
	}

	/// <summary>Syncs the size combo with the runtime (e.g. after a preset is applied).</summary>
	public void SetSizePreset(string preset)
	{
		syncingSizeCombo = true;
		var index = Array.IndexOf(sizePresetKeys, preset);
		DesignSizeCombo.SelectedIndex = index < 0 ? 0 : index + 1;
		syncingSizeCombo = false;
	}

	string[] sizePresetKeys = DefaultSizePresets.Select(p => p.Key).ToArray();

	#region Viewport interactions

	void OnKeyDown(object sender, KeyEventArgs e)
	{
		// Keys typed into a text box on the canvas (the inline editor, a backend's own editors in
		// the extension layer) are text, not canvas commands: Space must not start panning.
		if (textEditing || e.OriginalSource is System.Windows.Controls.Primitives.TextBoxBase)
			return;
		if (e.Key is Key.LeftCtrl or Key.RightCtrl)
			UpdateGridSplitRailVisibility(Mouse.GetPosition(this));
		if (e.Key == Key.Escape && layoutInsetDragEdge != null)
		{
			CancelLayoutInsetDrag();
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Escape && brushHandleDrag != null)
		{
			CancelBrushHandleDrag();
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Escape && (GiveUpTool() || CancelElementDrag()))
		{
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Space)
		{
			spacePanning = true;
			Cursor = Cursors.SizeAll;
			e.Handled = true;
			return;
		}
		// Undo, redo, delete and rename: the shortcuts of the Keyboard page (Ctrl+Z, Ctrl+Y/Ctrl+Shift+Z, Delete and F2 until the user changes them)
		switch (DesignerShortcuts.Match(e.Key, Keyboard.Modifiers, ICSharpCode.Core.Presentation.KeyBindingService.Default.Overrides))
		{
			case DesignerShortcut.Undo when HandlesUndoRedoKeys:
				// forward to the shell's history
				UndoRedoRequested?.Invoke(this, true);
				e.Handled = true;
				return;
			case DesignerShortcut.Redo when HandlesUndoRedoKeys:
				UndoRedoRequested?.Invoke(this, false);
				e.Handled = true;
				return;
			case DesignerShortcut.Delete when selectionName != null:
				// removes the selection, through the same command the context menu raises
				ContextCommandRequested?.Invoke(this, ("delete", selectionName));
				e.Handled = true;
				return;
			case DesignerShortcut.Rename when selectionName != null && RenameRequested != null:
				RenameRequested.Invoke(this, selectionName);
				e.Handled = true;
				return;
		}
		// The canvas itself owns keyboard focus while no inline editor is active. Tab navigates the
		// snapshot's primary selection rather than leaving the design surface for the next shell
		// control; the controller deliberately owns which nodes are selectable for each backend.
		if (e.Key == Key.Tab && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
			&& !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			FocusNavigationRequested?.Invoke(this, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
			e.Handled = true;
			return;
		}
		// Arrow keys nudge the selection in design units (Ctrl = 10px step), raising the
		// request only when something is selected.
		if (selectionName != null)
		{
			var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 10.0 : 1.0;
			var (dx, dy) = e.Key switch
			{
				Key.Left => (-step, 0.0),
				Key.Right => (step, 0.0),
				Key.Up => (0.0, -step),
				Key.Down => (0.0, step),
				_ => (0.0, 0.0)
			};
			if (dx != 0 || dy != 0)
			{
				NudgeRequested?.Invoke(this, (dx, dy));
				e.Handled = true;
			}
		}
	}

	void OnKeyUp(object sender, KeyEventArgs e)
	{
		if (e.Key is Key.LeftCtrl or Key.RightCtrl)
			SetGridSplitRailsVisible(false);
		if (e.Key == Key.Space)
		{
			spacePanning = false;
			Cursor = Cursors.Arrow;
			e.Handled = true;
		}
	}

	void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
	{
		// A layout-inset drag stores its starting surface point and converts the completed
		// delta at the current scale. Letting scroll/zoom change the viewport in between would
		// turn an otherwise motionless pointer into a source edit, so the drag owns the wheel.
		if (layoutInsetDragEdge != null || brushHandleDrag != null)
		{
			e.Handled = true;
			return;
		}
		if (HasRender && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
		{
			ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.1 : 1 / 1.1);
			e.Handled = true;
		}
		// Without Ctrl the ScrollViewer scrolls natively.
	}

	void OnMouseDown(object sender, MouseButtonEventArgs e)
	{
		Focus();
		if (textEditing || IsOverToolbar(e.GetPosition(this)) || !IsDesignInteraction(e.OriginalSource, e.GetPosition(this)))
			return;
		// An inset edit owns the mouse until its left-button completion/cancellation. Starting a
		// second gesture here would make the middle-button release bypass the normal pan cleanup.
		if (layoutInsetDragEdge != null || brushHandleDrag != null)
		{
			e.Handled = true;
			return;
		}
		if (e.ChangedButton == MouseButton.Middle)
		{
			middlePanning = true;
			lastPanPoint = e.GetPosition(this);
			CaptureMouse();
			Cursor = Cursors.SizeAll;
			e.Handled = true;
		}
	}

	void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (!HasRender || textEditing)
			return;
		// PreviewMouseLeftButtonDown is raised before PreviewMouseDown. Clear a stale edge drag
		// here, before this press can start the next one; doing it in OnMouseDown would cancel the
		// page-resize gesture below during the very same routed input event.
		CancelPageResize();
		var position = e.GetPosition(this);
		if (IsOverToolbar(position))
			return;
		if (!IsDesignInteraction(e.OriginalSource, position))
		{
			PressOutsideDesign(e.OriginalSource, position, DesignerShortcuts.AddsToSelection(Keyboard.Modifiers));
			return;
		}
		// PreviewMouseLeftButtonDown is raised before PreviewMouseDown, and this handler marks the
		// press handled, so PreviewMouseDown - where OnMouseDown would take focus - never runs for a
		// design press. Without taking it here the canvas can be dragged and rubber-banded while the
		// keyboard stays with whatever held it before (the Source half of a Design/Source split), so
		// Delete, Tab and the arrow keys never reach the design.
		Focus();
		ctrlAtPress = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		addsAtPress = DesignerShortcuts.AddsToSelection(Keyboard.Modifiers);
		if (spacePanning || middlePanning)
		{
			lastPanPoint = position;
			middlePanning = true;
			CaptureMouse();
			Cursor = Cursors.SizeAll;
			e.Handled = true;
			return;
		}
		if (TryGetBrushHandle(e.OriginalSource, out var brushHandleName))
		{
			brushHandleDrag = brushHandleName;
			dragStartSurface = position;
			dragPossible = false;
			CaptureMouse();
			Cursor = Cursors.Cross;
			e.Handled = true;
			return;
		}
		if (TryGetLayoutInsetLabel(e.OriginalSource, out var insetEdge, out var insetValue))
		{
			// Insets are measured from their own edge, so dragging right/bottom outward
			// decreases their displayed value. Pan owns the pointer above; never start a
			// second gesture while Space/middle-button panning is active.
			layoutInsetDragEdge = insetEdge;
			layoutInsetDragValue = insetValue;
			dragStartSurface = position;
			dragPossible = false;
			CaptureMouse();
			Cursor = insetEdge is "Left" or "Right" ? Cursors.SizeWE : Cursors.SizeNS;
			e.Handled = true;
			return;
		}
		placedTool = null;
		if (ToDesignPoint(position) is { X: >= 0, Y: >= 0 } start && start.X <= pixelWidth && start.Y <= pixelHeight && ChosenTool?.Invoke() is { } tool)
		{
			CancelStuckDrag();
			placedTool = tool;
			lastPressTime = null;
			dragStartSurface = position;
			dragHandle = "";
			dragPossible = true;
			e.Handled = true;
			return;
		}
		var pressTime = SystemDoubleClickTime.TimeOf(e.Timestamp);
		var isDoubleClick = lastPressTime is { } previous && SystemDoubleClickTime.Covers(previous, pressTime)
			&& Math.Abs(position.X - lastPressPosition.X) < 8
			&& Math.Abs(position.Y - lastPressPosition.Y) < 8;
		lastPressTime = pressTime;
		lastPressPosition = position;
		if (isDoubleClick)
		{
			SurfaceElementDoubleClicked?.Invoke(this, new Vector2((float)position.X, (float)position.Y));
			e.Handled = true;
			return;
		}
		// A press may become a click (pick on release) or a drag (move/resize). No mouse
		// capture: under LibreWPF, capturing stops subsequent pointer events from being
		// delivered, and the Preview handlers keep receiving them without capture.
		CancelStuckDrag();
		var designPoint = ToDesignPoint(position);
		if (ctrlAtPress && TryRequestGridTrackSplit(designPoint))
		{
			dragPossible = false;
			e.Handled = true;
			return;
		}
		if (DesignPressInterceptor?.Invoke(new Point(designPoint.X, designPoint.Y)) == true)
		{
			dragPossible = false;
			e.Handled = true;
			return;
		}
		if (GridGuideAt(designPoint) is { } guide)
		{
			// Pressing on a Grid divider starts a row/column resize, not an element drag.
			BeginGridGuideDrag(guide.IsRow, guide.Index, designPoint);
			dragPossible = false;
			dragActive = false;
			e.Handled = true;
			return;
		}
		var elementHandle = HandleAt(designPoint);
		if (PageResizeEnabled && elementHandle == null && FrameResizeEdgeAt(designPoint) is { } edge)
		{
			pageResizeEdge = edge;
			pageResizeStart = (pixelWidth, pixelHeight);
			dragStartSurface = position;
			dragPossible = false;
			CaptureMouse();
			Cursor = edge == "se" ? Cursors.SizeNWSE : edge == "e" ? Cursors.SizeWE : Cursors.SizeNS;
			e.Handled = true;
			return;
		}
		dragStartSurface = position;
		dragHandle = elementHandle ?? "";
		dragPossible = true;
		dragActive = false;
		e.Handled = true;
	}

	/// <summary>Gives up the drag of an element, a handle or a rubber band, as Escape does: nothing moves, the selection stays, and
	/// the release of the button that follows does nothing. False when there is none.</summary>
	public bool CancelElementDrag()
	{
		if (marqueeActive)
		{
			marqueeActive = false;
			marqueeBox.Visibility = Visibility.Collapsed;
			dragPossible = false;
			if (IsMouseCaptured)
				ReleaseMouseCapture();
			return true;
		}
		if (!dragActive)
			return false;
		dragActive = false;
		dragPossible = false;
		Cursor = Cursors.Arrow;
		SurfaceElementDragCancelled?.Invoke(this, EventArgs.Empty);
		// Last: a new frame may wait for the end of the capture.
		if (IsMouseCaptured)
			ReleaseMouseCapture();
		return true;
	}

	/// <summary>Ends a drag whose mouse-up was never delivered, restoring the selection outline.</summary>
	void CancelStuckDrag()
	{
		if (!dragActive)
			return;
		dragActive = false;
		dragPossible = false;
		if (dragRestoreRect.IsEmpty)
			ClearSelection();
		else
		{
			ShowSelection(dragRestoreRect.X, dragRestoreRect.Y, dragRestoreRect.Width, dragRestoreRect.Height, dragRestoreName, dragRestoreLabel);
			SetLayoutInsets(dragRestoreInsets.Insets, dragRestoreInsets.Selection, dragRestoreInsets.Bindings, dragRestoreInsets.Container);
		}
	}

	void OnMouseMove(object sender, MouseEventArgs e)
	{
		if (textEditing)
			return;
		var position = e.GetPosition(this);
		if (pageResizeEdge != null)
		{
			Cursor = pageResizeEdge == "se" ? Cursors.SizeNWSE : pageResizeEdge == "e" ? Cursors.SizeWE : Cursors.SizeNS;
			e.Handled = true;
			return;
		}
		if (layoutInsetDragEdge != null)
		{
			e.Handled = true;
			return;
		}
		if (brushHandleDrag != null)
		{
			UpdateBrushHandleDrag(position);
			e.Handled = true;
			return;
		}
		if (middlePanning)
		{
			PanViewport(position.X - lastPanPoint.X, position.Y - lastPanPoint.Y);
			lastPanPoint = position;
			return;
		}
		if (gridGuideDragActive)
		{
			UpdateGridGuideDrag(ToDesignPoint(position));
			Cursor = gridGuideIsRow ? Cursors.SizeNS : Cursors.SizeWE;
			e.Handled = true;
			return;
		}
		if (marqueeActive)
		{
			var now = e.GetPosition(contentCanvas);
			Canvas.SetLeft(marqueeBox, Math.Min(now.X, marqueeStartContent.X));
			Canvas.SetTop(marqueeBox, Math.Min(now.Y, marqueeStartContent.Y));
			marqueeBox.Width = Math.Abs(now.X - marqueeStartContent.X);
			marqueeBox.Height = Math.Abs(now.Y - marqueeStartContent.Y);
			e.Handled = true;
			return;
		}
		if (dragPossible && !dragActive)
		{
			if (Math.Abs(position.X - dragStartSurface.X) < DragThreshold && Math.Abs(position.Y - dragStartSurface.Y) < DragThreshold)
				return;
			BeginDrag();
			if (!dragActive)
				return;
		}
		if (dragActive)
		{
			var dx = position.X - dragStartSurface.X;
			var dy = position.Y - dragStartSurface.Y;
			DragPointer = ToDesignPoint(position);
			SurfaceElementDragDelta?.Invoke(this, (dx, dy));
			e.Handled = true;
			return;
		}
		UpdateGridSplitRailVisibility(position);
		UpdateCursor(position);
	}

	void OnMouseUp(object sender, MouseButtonEventArgs e)
	{
		if (pageResizeEdge != null)
		{
			if (e.ChangedButton != MouseButton.Left)
				return;
			var edge = pageResizeEdge;
			pageResizeEdge = null;
			if (IsMouseCaptured)
				ReleaseMouseCapture();
			var delta = e.GetPosition(this) - dragStartSurface;
			var scale = EffectiveScale();
			var width = pageResizeStart.Width + (edge.Contains('e') ? delta.X / scale : 0);
			var height = pageResizeStart.Height + (edge.Contains('s') ? delta.Y / scale : 0);
			if (DesignerFrameResizeCalculator.HasExceededDragThreshold(edge, delta.X, delta.Y, DragThreshold))
				PageResizeRequested?.Invoke(this, (Math.Max(1, width), Math.Max(1, height)));
			else
			{
				// Reserving a small edge hit band must not make the element under it impossible
				// to select. A press that did not become an edge resize is the normal click path.
				SurfacePointerPressed?.Invoke(this, (new Vector2((float)dragStartSurface.X, (float)dragStartSurface.Y), addsAtPress));
			}
			Cursor = Cursors.Arrow;
			e.Handled = true;
			return;
		}
		if (brushHandleDrag != null)
		{
			if (e.ChangedButton != MouseButton.Left)
				return;
			var handle = brushHandleDrag;
			var releasePoint = e.GetPosition(this);
			var dropped = ToDesignPoint(releasePoint);
			var travelled = (releasePoint - dragStartSurface).Length;
			brushHandleDrag = null;
			brushHandleDragPreview = null;
			if (IsMouseCaptured)
				ReleaseMouseCapture();
			Cursor = Cursors.Arrow;
			LayoutBrushHandles();
			// A press that never left its dot is a click, not an edit.
			if (travelled >= DragThreshold)
				SurfaceBrushHandleDragCommitted?.Invoke(this, (handle, dropped.X, dropped.Y));
			e.Handled = true;
			return;
		}
		if (layoutInsetDragEdge != null)
		{
			if (e.ChangedButton != MouseButton.Left)
				return;
			var edge = layoutInsetDragEdge;
			var delta = e.GetPosition(this) - dragStartSurface;
			var designDelta = (edge is "Left" or "Right" ? delta.X : delta.Y) / EffectiveScale();
			var value = layoutInsetDragValue + (edge is "Right" or "Bottom" ? -designDelta : designDelta);
			layoutInsetDragEdge = null;
			if (IsMouseCaptured)
				ReleaseMouseCapture();
			Cursor = Cursors.Arrow;
			// Classify with the edge's physical axis, not the rounded design value: at a small
			// zoom a real pointer drag can round to less than one hundredth of a DIP. A drag
			// perpendicular to the edge is neither a click nor an edit.
			var primaryDelta = edge is "Left" or "Right" ? delta.X : delta.Y;
			var perpendicularDelta = edge is "Left" or "Right" ? delta.Y : delta.X;
			if (Math.Abs(primaryDelta) >= DragThreshold)
				SurfaceLayoutInsetDragCommitted?.Invoke(this, (edge, value));
			else if (Math.Abs(perpendicularDelta) < DragThreshold)
				SurfaceLayoutInsetAnchorToggleRequested?.Invoke(this, edge);
			e.Handled = true;
			return;
		}
		if (middlePanning && e.ChangedButton is MouseButton.Middle or MouseButton.Left)
		{
			middlePanning = false;
			ReleaseMouseCapture();
			Cursor = spacePanning ? Cursors.SizeAll : Cursors.Arrow;
			e.Handled = true;
			return;
		}
		if (gridGuideDragActive)
		{
			EndGridGuideDrag(ToDesignPoint(e.GetPosition(this)));
			Cursor = Cursors.Arrow;
			e.Handled = true;
			return;
		}
		if (marqueeActive)
		{
			marqueeActive = false;
			marqueeBox.Visibility = Visibility.Collapsed;
			dragPossible = false;
			if (IsMouseCaptured)
				ReleaseMouseCapture();
			var end = e.GetPosition(contentCanvas);
			var viewportNow = CurrentViewport();
			var (x0, y0) = viewportNow.SurfaceToDesign(marqueeStartContent.X, marqueeStartContent.Y);
			var (x1, y1) = viewportNow.SurfaceToDesign(end.X, end.Y);
			var area = new Rect(new Point(x0, y0), new Point(x1, y1));
			if (placedTool != null)
			{
				Cursor = Cursors.Arrow;
				PlaceTool(new Point(x0, y0), area);
			}
			else
				CommitMarquee(area);
			e.Handled = true;
			return;
		}
		if (!dragPossible)
			return;
		var position = e.GetPosition(this);
		if (IsMouseCaptured)
			ReleaseMouseCapture();
		if (placedTool != null)
		{
			var press = ToDesignPoint(dragStartSurface);
			PlaceTool(new Point(press.X, press.Y), Rect.Empty);
		}
		else if (dragActive)
		{
			SurfaceElementDragCommitted?.Invoke(this, (position.X - dragStartSurface.X, position.Y - dragStartSurface.Y));
		}
		else
			PickAt(dragStartSurface);
		dragPossible = false;
		dragActive = false;
		Cursor = Cursors.Arrow;
		e.Handled = true;
	}

	/// <summary>A plain click: picks at the press point, carrying whether Ctrl or Shift was held. Outside the design only the drawn title bar
	/// has something to pick, not the outer half of a handle.</summary>
	void PickAt(Point press)
	{
		if (ToDesignPoint(press) is { X: >= 0, Y: >= 0 } pressed && pressed.X <= pixelWidth && pressed.Y <= pixelHeight
			|| string.IsNullOrEmpty(dragHandle) && IsOverWindowTitleBar(press))
			SurfacePointerPressed?.Invoke(this, (new Vector2((float)press.X, (float)press.Y), addsAtPress));
	}

	/// <summary>Returns the design-frame edge under a pointer, using a screen-constant hit target
	/// even while zoomed. It runs after selection and Grid-guide hits, so it cannot steal an
	/// element resize handle that happens to sit on the root's bottom-right corner.</summary>
	string? FrameResizeEdgeAt(Vector2 point)
		=> DesignerFrameResizeCalculator.EdgeAt(point.X, point.Y, pixelWidth, pixelHeight, EffectiveScale());

	void CancelPageResize()
	{
		if (pageResizeEdge == null)
			return;
		pageResizeEdge = null;
		dragPossible = false;
		if (IsMouseCaptured)
			ReleaseMouseCapture();
		Cursor = Cursors.Arrow;
	}

	void CancelLayoutInsetDrag()
	{
		if (layoutInsetDragEdge == null)
			return;
		layoutInsetDragEdge = null;
		if (IsMouseCaptured)
			ReleaseMouseCapture();
		Cursor = Cursors.Arrow;
	}

	static bool TryGetLayoutInsetLabel(object source, out string edge, out double value)
	{
		for (var element = source as DependencyObject; element != null; element = ParentOf(element))
		{
			if (element is FrameworkElement { Tag: ValueTuple<string, double> tag })
			{
				edge = tag.Item1;
				value = tag.Item2;
				return true;
			}
		}
		edge = "";
		value = 0;
		return false;
	}

	void BeginDrag()
	{
		dragActive = true;
		// Capture only once the gesture is really a drag (not at the press): a drag may end
		// outside this control - past the design, over the status bar - and its mouse-up must
		// still come here, or the gesture never commits and the preview outline stays behind.
		CaptureMouse();
		dragRestoreRect = designSelection;
		dragRestoreName = selectionName;
		dragRestoreLabel = selectionLabel;
		dragRestoreInsets = (layoutInsets, layoutInsetSelection, bindingTelemetry, layoutInsetContainer);
		string name = null;
		if (string.IsNullOrEmpty(dragHandle))
		{
			// Resolve what is under the press point; if it is the selected element, drag it.
			name = placedTool != null ? null : ElementResolver?.Invoke(new Vector2((float)dragStartSurface.X, (float)dragStartSurface.Y));
			if (name == null)
			{
				dragActive = false;
				if (MarqueeEnabled || placedTool != null)
				{
					// Nothing draggable under the press (empty canvas, or the design root): select by
					// rubber band instead, as every desktop designer does.
					marqueeActive = true;
					marqueeStartContent = TranslatePoint(dragStartSurface, contentCanvas);
					marqueeBox.Width = marqueeBox.Height = 0;
					marqueeBox.Visibility = Visibility.Visible;
				}
				else
				{
					dragPossible = false;
					ReleaseMouseCapture();
				}
				return;
			}
		}
		else
		{
			name = selectionName;
		}
		previousCursor = Cursor;
		Cursor = Cursors.SizeAll;
		SurfaceElementDragStarted?.Invoke(this, (name, dragHandle));
		ShowRaster(true);
	}

	/// <summary>Escape in the Toolbox, which usually has the focus, gives the tool up while the mouse rests on the canvas.</summary>
	void OnToolChanged(object? sender, SharedToolboxItem item)
	{
		if (ChosenTool?.Invoke() != null) return;
		SharedToolbox.Instance.SelectionChanged -= OnToolChanged;
		if (Cursor == Cursors.Cross) Cursor = Cursors.Arrow;
	}

	void UpdateCursor(Point position)
	{
		if (!HasRender || dragPossible || gridGuideDragActive)
			return;
		if (ChosenTool?.Invoke() != null)
		{
			if (Cursor != Cursors.Cross) {
				Cursor = Cursors.Cross;
				SharedToolbox.Instance.SelectionChanged -= OnToolChanged;
				SharedToolbox.Instance.SelectionChanged += OnToolChanged;
			}
			return;
		}
		var designPoint = ToDesignPoint(position);
		if (GridGuideAt(designPoint) is { } guide)
		{
			var guideCursor = guide.IsRow ? Cursors.SizeNS : Cursors.SizeWE;
			if (Cursor != guideCursor)
				Cursor = guideCursor;
			return;
		}
		var handle = HandleAt(designPoint);
		var cursor = handle switch
		{
			"n" or "s" => Cursors.SizeNS,
			"e" or "w" => Cursors.SizeWE,
			"nw" or "se" => Cursors.SizeNWSE,
			"ne" or "sw" => Cursors.SizeNESW,
			_ => Cursors.Arrow
		};
		if (Cursor != cursor)
			Cursor = cursor;
	}

	void ZoomAt(Point cursorSurface, double factor)
	{
		// Same folded-pan requirement as ApplyViewport: viewport.PanX/PanY (not the raw
		// panX/panY fields) already carry CanvasMargin, matching CurrentViewport()'s own
		// DesignToSurface/SurfaceToDesign math - otherwise the "point under the cursor"
		// this solves for drifts by CanvasMargin's worth of scale-dependent error on every zoom.
		var viewport = CurrentViewport();
		var origin = viewport.BaseOrigin;
		var designX = (cursorSurface.X - origin.X + scroller.HorizontalOffset) / viewport.Scale;
		var designY = (cursorSurface.Y - origin.Y + scroller.VerticalOffset) / viewport.Scale;
		// Keep the scroll-content position stable while the scale changes, so the point
		// under the cursor does not jump and the scrollbar thumb stays put.
		var contentX = origin.X + designX * viewport.Scale;
		var contentY = origin.Y + designY * viewport.Scale;
		// Zooming from Fit continues from the fitted scale, as an absolute zoom.
		var nextZoom = ZoomStepCalculator.Step(viewport.Scale, factor, MinZoom, MaxZoom);
		// Calculate against the prospective absolute viewport, then atomically publish the
		// shared canvas state so every backend gets the same cursor anchor.
		var previousZoom = zoomScale;
		var previousFitMode = fitMode;
		zoomScale = nextZoom;
		fitMode = false;
		var viewport2 = CurrentViewport();
		var foldedPan = viewport2.PanForDesignPointAtSurface(designX, designY, contentX, contentY);
		zoomScale = previousZoom;
		fitMode = previousFitMode;
		// CurrentViewport folds ChromeMargin (and, for a desktop window, the whole scaled title bar) into its pan; store the raw
		// field so each is added exactly once when the next viewport is made.
		SetViewport(nextZoom, foldedPan.X - ChromeMargin, foldedPan.Y - ChromeMargin - DesktopTitleHeight * nextZoom);
	}

	#endregion
}

/// <summary>Scroll metrics of the design area, in surface pixels.</summary>
public sealed record DesignSurfaceScrollStatus(
	double ExtentWidth,
	double ExtentHeight,
	double ViewportWidth,
	double ViewportHeight,
	double HorizontalOffset,
	double VerticalOffset,
	double ScrollableWidth,
	double ScrollableHeight);
