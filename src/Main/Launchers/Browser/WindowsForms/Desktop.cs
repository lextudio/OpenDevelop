using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Threading;
using LibreWinForms.Platform;
using ProGPU.Backend;
using ProGPU.Scene;
using System.Windows.Media.ProGPU;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace OpenDevelop.Launchers.Browser.WindowsForms;

/// <summary>The screen that the program sees: a window of WPF that fills the tab. WPF gives it the input and the frames, and the windows of the program are
/// drawn above it.</summary>
sealed class Desktop : FrameworkElement, ILibreWindowService, ILibreMonitorService
{
	const int LeftKey = 1, RightKey = 2, ShiftKey = 4, ControlKey = 8, MiddleKey = 16, AltKey = 32;

	readonly ProGpuWpfCompositionTarget target;
	readonly Action render;
	readonly Func<double> scale;
	readonly ILibreHandleRegistry handles;
	readonly Window host;
	readonly TextInputElement textInput;
	readonly ContainerVisual screen = new();
	readonly DrawingVisual over = new() { RenderTransformOrigin = Vector2.Zero };
	/// <summary>From back to front.</summary>
	readonly List<DesktopWindow> windows = [];
	double knownScale;
	bool isTabActive, isPaintScheduled, isFocusScheduled;
	/// <summary>The window that knows of its focus.</summary>
	DesktopWindow? focused;
	DesktopWindow? hovered, pressed;
	WindowPart hoveredPart, pressedPart;
	Point mouse, pressedAt;
	LibreRectangle pressedBounds;

	public Desktop(ProGpuWpfCompositionTarget target, Action render, Func<double> scale, ILibreHandleRegistry handles)
	{
		(this.target, this.render, this.scale, this.handles) = (target, render, scale, handles);
		textInput = new TextInputElement(this);
		AddVisualChild(textInput);
		host = new Window { Content = this, Title = "" };
		host.Activated += (_, _) => SetTabActive(true);
		host.Deactivated += (_, _) => SetTabActive(false);
		SizeChanged += (_, _) => FollowTab();
		knownScale = scale();
		// Not in the scene itself, which WPF builds anew for each frame.
		ProGPU.Scene.Visual[] layers = [screen];
		target.Compositor.GetExternalLayers = () => layers;
	}

	/// <summary>The program's windows need it. In a program that also has windows of WPF it covers them, so there it goes with the last form.</summary>
	void ShowOrHide()
	{
		bool isWanted = windows.Exists(window => window.Visible) || host.IsVisible && Application.Current == null;
		if (host.IsVisible == isWanted)
			return;
		if (isWanted)
			ShowHost();
		else
			host.Hide();
	}

	void ShowHost()
	{
		host.Show();
		host.UpdateLayout();
		FollowTab();
		SetTabActive(true);
		textInput.Focus();
	}

	public WgpuContext Gpu => target.Context;
	public double Scale => scale();
	/// <summary>In units of WPF.</summary>
	public Size Size {
		get {
			// A form asks for its screen before it is there.
			if (!host.IsVisible && Application.Current == null)
				ShowHost();
			return RenderSize is { Width: > 0, Height: > 0 } size ? size
				: Application.Current?.MainWindow is { ActualWidth: > 0, ActualHeight: > 0 } window ? new Size(window.ActualWidth, window.ActualHeight)
				: new Size(900, 600);
		}
	}
	public DesktopWindow? ActiveWindow { get; private set; }
	public Action<LibrePoint, int, bool>? Drag { get; set; }
	public static long Now => Stopwatch.GetElapsedTime(0).Ticks;

	public ILibreWindow Create(in LibreWindowCreateOptions options, ILibreWindowEvents events) => new DesktopWindow(this, handles, options, events);

	public IReadOnlyList<LibreMonitor> GetMonitors()
	{
		var area = new LibreRectangle(0, 0, (int)Size.Width, (int)Size.Height);
		return [new LibreMonitor("tab", area, area, Scale, IsPrimary: true) { NativeCoordinateScale = Scale }];
	}

	public LibreMonitor GetNearest(LibreRectangle bounds) => GetMonitors()[0];

	// ---- Frames

	public void Render()
	{
		screen.Invalidate();
		render();
	}

	public void SchedulePaint()
	{
		if (isPaintScheduled)
			return;
		isPaintScheduled = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Render, () => {
			isPaintScheduled = false;
			foreach (DesktopWindow window in windows.ToArray())
				window.PresentPendingPaint();
		});
	}

	/// <summary>Draws above all windows, in the coordinates that Windows Forms has for the screen.</summary>
	public void DrawOver(Action<Graphics> draw)
	{
		double unit = ActiveWindow?.CoordinateMode == LibreWindowCoordinateMode.Logical ? Scale : 1;
		var size = new RectangleF(0, 0, (float)(Size.Width * Scale / unit), (float)(Size.Height * Scale / unit));
		over.Context.Clear();
		over.Scale = new((float)unit, (float)unit, 1);
		over.Size = new(size.Width, size.Height);
		using (Graphics graphics = Graphics.FromProGpuDrawingContext(over.Context, size, Matrix4x4.Identity, 96, 96, (float)unit))
			draw(graphics);
		over.Invalidate();
		Render();
	}

	protected override void OnRender(System.Windows.Media.DrawingContext drawingContext)
		=> drawingContext.DrawRectangle(new System.Windows.Media.SolidColorBrush(Color.FromRgb(0xD5, 0xDC, 0xE6)), null, new Rect(RenderSize));

	protected override int VisualChildrenCount => 1;
	protected override System.Windows.Media.Visual GetVisualChild(int index) => textInput;

	protected override Size ArrangeOverride(Size finalSize)
	{
		textInput.Arrange(textInput.Caret);
		return finalSize;
	}

	void FollowTab()
	{
		knownScale = Scale;
		foreach (DesktopWindow window in windows.ToArray())
			window.FollowDesktop();
	}

	// ---- The order of the windows

	public void Add(DesktopWindow window) => windows.Add(window);

	public void Remove(DesktopWindow window)
	{
		windows.Remove(window);
		if (hovered == window)
			(hovered, hoveredPart) = (null, WindowPart.None);
		if (pressed == window)
			(pressed, pressedPart) = (null, WindowPart.None);
		if (focused == window)
			focused = null;
		Arrange();
		ActivateAnother(window);
	}

	public void Move(DesktopWindow window, bool toFront)
	{
		if (!windows.Remove(window))
			return;
		windows.Insert(toFront ? windows.Count : 0, window);
		if (toFront) {
			foreach (DesktopWindow owned in windows.Where(other => other.OwnerWindow == window).ToArray())
				Move(owned, true);
		}
		Arrange();
	}

	/// <summary>What belongs to a window is above it, and windows that stay on top are above the others.</summary>
	public void Arrange()
	{
		ShowOrHide();
		static int Level(DesktopWindow window)
		{
			int level = 0;
			for (DesktopWindow? next = window; next != null && level < 100; next = next.OwnerWindow)
				level = Math.Max(level, next.IsPopup ? 2 : next.TopMost ? 1 : 0);
			return level;
		}
		DesktopWindow[] ordered = [.. windows.OrderBy(Level)];
		windows.Clear();
		windows.AddRange(ordered);
		ProGPU.Scene.Visual[] wanted = [.. windows.Where(window => window.IsOnDesktop).Select(window => window.Root), over];
		if (!screen.Children.SequenceEqual(wanted)) {
			screen.ClearChildren();
			foreach (ProGPU.Scene.Visual visual in wanted)
				screen.AddChild(visual);
		}
		Render();
	}

	public int PlaceOfMinimized(DesktopWindow window)
		=> handles is null ? 0 : windows.Where(other => other.State == LibreWindowState.Minimized && other.IsOnDesktop).OrderBy(other => other.Handle.Value).TakeWhile(other => other != window).Count();

	// ---- The active window

	void SetTabActive(bool isActive)
	{
		isTabActive = isActive;
		ScheduleFocus();
	}

	public void Activate(DesktopWindow? window)
	{
		if (window is { IsPopup: true } || ActiveWindow == window)
			return;
		ActiveWindow = window;
		foreach (DesktopWindow other in windows.ToArray())
			other.UpdateActive();
		ScheduleFocus();
	}

	/// <summary>A window goes away: its owner gets the focus, or the next window below.</summary>
	public void ActivateAnother(DesktopWindow window)
	{
		if (ActiveWindow != window)
			return;
		static bool CanBeActive(DesktopWindow? other) => other is { IsOnDesktop: true, IsPopup: false } && other.State != LibreWindowState.Minimized;
		DesktopWindow? owner = window.OwnerWindow;
		Activate(owner != window && CanBeActive(owner) ? owner : windows.LastOrDefault(other => other != window && other.Enabled && CanBeActive(other)));
	}

	/// <summary>A dialog has ended, and the window below takes input again.</summary>
	public void FocusAgain(DesktopWindow window)
	{
		if (focused == window)
			focused = null;
		if (ActiveWindow == window)
			ScheduleFocus();
	}

	/// <summary>Not within the call that activates a window: there Windows Forms does not expect it.</summary>
	void ScheduleFocus()
	{
		if (isFocusScheduled)
			return;
		isFocusScheduled = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Normal, () => {
			isFocusScheduled = false;
			UpdateFocus();
		});
	}

	void UpdateFocus()
	{
		DesktopWindow? wanted = isTabActive && ActiveWindow is { Enabled: true } ? ActiveWindow : null;
		if (focused == wanted)
			return;
		DesktopWindow? previous = focused;
		focused = wanted;
		if (previous != null)
			Send(previous, new(LibreInputEventKind.FocusLost, Now, default, default, null, default, default, default), evenIfDisabled: true);
		if (focused == wanted && wanted != null)
			Send(wanted, new(LibreInputEventKind.FocusGained, Now, default, default, null, default, default, default));
	}

	// ---- Input

	public void Send(DesktopWindow window, in LibreInputEvent input, bool evenIfDisabled = false)
	{
		if (!window.Enabled && !evenIfDisabled)
			return;
		try {
			window.Events.Input(input);
		} catch (Exception e) {
			ProgramExceptions.Handle(e);
		}
	}

	static LibreInputModifiers Modifiers
	{
		get {
			ModifierKeys keys = Keyboard.Modifiers;
			return (keys.HasFlag(ModifierKeys.Shift) ? LibreInputModifiers.Shift : 0) | (keys.HasFlag(ModifierKeys.Control) ? LibreInputModifiers.Control : 0)
				| (keys.HasFlag(ModifierKeys.Alt) ? LibreInputModifiers.Alt : 0) | (keys.HasFlag(ModifierKeys.Windows) ? LibreInputModifiers.Meta : 0);
		}
	}

	static bool IsAnyButtonDown => (KeyState & (LeftKey | RightKey | MiddleKey)) != 0 || Mouse.XButton1 == MouseButtonState.Pressed || Mouse.XButton2 == MouseButtonState.Pressed;

	/// <summary>As a drag of Windows Forms wants it.</summary>
	static int KeyState
	{
		get {
			LibreInputModifiers modifiers = Modifiers;
			return (Mouse.LeftButton == MouseButtonState.Pressed ? LeftKey : 0) | (Mouse.RightButton == MouseButtonState.Pressed ? RightKey : 0)
				| (Mouse.MiddleButton == MouseButtonState.Pressed ? MiddleKey : 0) | (modifiers.HasFlag(LibreInputModifiers.Shift) ? ShiftKey : 0)
				| (modifiers.HasFlag(LibreInputModifiers.Control) ? ControlKey : 0) | (modifiers.HasFlag(LibreInputModifiers.Alt) ? AltKey : 0);
		}
	}

	public void ContinueDrag(bool isEscape = false)
	{
		if ((pressed ?? hovered ?? ActiveWindow) is { } window)
			Drag?.Invoke(window.ToScreen(mouse), KeyState, isEscape);
	}

	(DesktopWindow? Window, WindowPart Part) HitTest(Point point)
	{
		for (int i = windows.Count - 1; i >= 0; i--) {
			DesktopWindow window = windows[i];
			if (window.IsOnDesktop && !window.IsTransparentForInput && window.HitTest(point) is not WindowPart.None and var part)
				return (window, part);
		}
		return default;
	}

	void SendMouse(DesktopWindow window, LibreInputEventKind kind, LibrePointerButton button = default, int wheel = 0)
		=> Send(window, new(kind, Now, Modifiers, default, null, window.ToContent(mouse), new(0, wheel), button));

	void Hover()
	{
		(DesktopWindow? window, WindowPart part) = pressed != null ? (pressed, pressedPart) : HitTest(mouse);
		if (hovered != window || hoveredPart != part) {
			DesktopWindow? previous = hovered;
			bool wasInside = hoveredPart == WindowPart.Content;
			(hovered, hoveredPart) = (window, part);
			if (previous != null) {
				previous.SetHot(previous == window ? part : WindowPart.None);
				if (wasInside && (previous != window || part != WindowPart.Content))
					SendMouse(previous, LibreInputEventKind.PointerLeave);
			}
			if (window != null && window.Enabled)
				window.SetHot(part);
		}
		UpdateCursor();
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		mouse = e.GetPosition(this);
		if (Drag != null) {
			ContinueDrag();
			return;
		}
		if (pressed is { } window && pressedPart != WindowPart.Content) {
			if ((pressedPart & (WindowPart.Title | WindowPart.Edges)) != 0 && window.State == LibreWindowState.Normal)
				window.DragTo(pressedPart, pressedBounds, mouse - pressedAt);
			else if ((pressedPart & WindowPart.Buttons) != 0)
				window.SetHot(window.HitTest(mouse) & pressedPart);
			return;
		}
		Hover();
		if (hovered != null && hoveredPart == WindowPart.Content)
			SendMouse(hovered, LibreInputEventKind.PointerMove);
	}

	protected override void OnMouseLeave(MouseEventArgs e)
	{
		if (pressed != null)
			return;
		(DesktopWindow? window, bool wasInside) = (hovered, hoveredPart == WindowPart.Content);
		(hovered, hoveredPart) = (null, WindowPart.None);
		window?.SetHot(WindowPart.None);
		if (wasInside)
			SendMouse(window!, LibreInputEventKind.PointerLeave);
	}

	protected override void OnMouseDown(MouseButtonEventArgs e)
	{
		e.Handled = true;
		mouse = e.GetPosition(this);
		textInput.Focus();
		if (Drag != null)
			return;
		if (pressed == null) {
			Hover();
			(pressed, pressedPart, pressedAt) = (hovered, hoveredPart, mouse);
			if (pressed == null) {
				CloseDropDowns();
				return;
			}
			pressedBounds = pressed.Bounds;
			CaptureMouse();
			if (!pressed.Enabled) {
				// A dialog is open.
				if (windows.LastOrDefault(window => window is { Enabled: true, IsPopup: false, IsOnDesktop: true }) is { } dialog) {
					Move(dialog, true);
					Activate(dialog);
				}
				return;
			}
			if (!pressed.IsPopup) {
				if (pressedPart != WindowPart.Content)
					CloseDropDowns();
				if (ActiveWindow != pressed) {
					Move(pressed, true);
					Activate(pressed);
					UpdateFocus();
				}
				if (pressed == null)
					return; // The program has closed it.
			}
			if (pressedPart == WindowPart.Title && e.ChangedButton == MouseButton.Left && (e.ClickCount == 2 || pressed.State == LibreWindowState.Minimized)) {
				DesktopWindow window = pressed;
				pressed = null;
				ReleaseMouseCapture();
				if (window.State != LibreWindowState.Normal)
					window.State = LibreWindowState.Normal;
				else if (window.CanMaximize)
					window.State = LibreWindowState.Maximized;
				return;
			}
		}
		if (pressedPart == WindowPart.Content)
			SendMouse(pressed, LibreInputEventKind.PointerDown, ButtonOf(e.ChangedButton));
	}

	/// <summary>Menus and lists close when something outside of their window is pressed, of which it learns as if it lost the focus.</summary>
	void CloseDropDowns()
	{
		if (focused is not { } window || !windows.Exists(other => other is { IsPopup: true, Visible: true, IsTransparentForInput: false }))
			return;
		focused = null;
		Send(window, new(LibreInputEventKind.FocusLost, Now, default, default, null, default, default, default));
		ScheduleFocus();
	}

	protected override void OnMouseUp(MouseButtonEventArgs e)
	{
		e.Handled = true;
		mouse = e.GetPosition(this);
		if (Drag != null)
			ContinueDrag();
		(DesktopWindow? window, WindowPart part) = (pressed, pressedPart);
		if (!IsAnyButtonDown) {
			pressed = null;
			ReleaseMouseCapture();
		}
		if (window == null || !window.Enabled)
			return;
		if (part == WindowPart.Content)
			SendMouse(window, LibreInputEventKind.PointerUp, ButtonOf(e.ChangedButton));
		else if (e.ChangedButton == MouseButton.Left && window.HitTest(mouse) == part) {
			window.SetHot(WindowPart.None);
			if (part == WindowPart.Close)
				window.Close();
			else if (part == WindowPart.Minimize)
				window.State = window.State == LibreWindowState.Minimized ? LibreWindowState.Normal : LibreWindowState.Minimized;
			else if (part == WindowPart.Maximize)
				window.State = window.State == LibreWindowState.Normal ? LibreWindowState.Maximized : LibreWindowState.Normal;
		}
		if (pressed == null)
			Hover();
	}

	protected override void OnMouseWheel(MouseWheelEventArgs e)
	{
		e.Handled = true;
		mouse = e.GetPosition(this);
		Hover();
		if (hovered != null && hoveredPart == WindowPart.Content)
			SendMouse(hovered, LibreInputEventKind.PointerWheel, wheel: e.Delta);
	}

	static LibrePointerButton ButtonOf(MouseButton button) => button switch {
		MouseButton.Left => LibrePointerButton.Primary,
		MouseButton.Right => LibrePointerButton.Secondary,
		MouseButton.Middle => LibrePointerButton.Middle,
		MouseButton.XButton1 => LibrePointerButton.XButton1,
		_ => LibrePointerButton.XButton2,
	};

	public void UpdateCursor() => Cursor = hoveredPart switch {
		WindowPart.Content => CursorOf(hovered?.Cursor),
		WindowPart.Left or WindowPart.Right => Cursors.SizeWE,
		WindowPart.Top or WindowPart.Bottom => Cursors.SizeNS,
		WindowPart.Left | WindowPart.Top or WindowPart.Right | WindowPart.Bottom => Cursors.SizeNWSE,
		WindowPart.Right | WindowPart.Top or WindowPart.Left | WindowPart.Bottom => Cursors.SizeNESW,
		_ => Cursors.Arrow,
	};

	static System.Windows.Input.Cursor CursorOf(LibreCursorShape? shape) => shape switch {
		null => Cursors.None,
		LibreCursorShape.AppStarting => Cursors.AppStarting,
		LibreCursorShape.Cross => Cursors.Cross,
		LibreCursorShape.IBeam => Cursors.IBeam,
		LibreCursorShape.Wait => Cursors.Wait,
		LibreCursorShape.No => Cursors.No,
		LibreCursorShape.SizeAll or LibreCursorShape.NoMove2D => Cursors.SizeAll,
		LibreCursorShape.SizeNESW or LibreCursorShape.PanNE or LibreCursorShape.PanSW => Cursors.SizeNESW,
		LibreCursorShape.SizeNS or LibreCursorShape.HSplit or LibreCursorShape.NoMoveVert or LibreCursorShape.PanNorth or LibreCursorShape.PanSouth => Cursors.SizeNS,
		LibreCursorShape.SizeNWSE or LibreCursorShape.PanNW or LibreCursorShape.PanSE => Cursors.SizeNWSE,
		LibreCursorShape.SizeWE or LibreCursorShape.VSplit or LibreCursorShape.NoMoveHoriz or LibreCursorShape.PanEast or LibreCursorShape.PanWest => Cursors.SizeWE,
		LibreCursorShape.UpArrow => Cursors.UpArrow,
		LibreCursorShape.Help => Cursors.Help,
		LibreCursorShape.Hand => Cursors.Hand,
		_ => Cursors.Arrow,
	};

	/// <summary>Has the keyboard always, and lies where the caret of the program is, so that an input method opens its list there.</summary>
	sealed class TextInputElement : FrameworkElement
	{
		readonly Desktop desktop;

		public TextInputElement(Desktop desktop)
		{
			this.desktop = desktop;
			Focusable = true;
			FocusVisualStyle = null;
			IsHitTestVisible = false;
		}

		public Rect Caret { get; private set; } = new(0, 0, 1, 1);

		/// <summary>Whether something of the program takes text. The page asks before every frame.</summary>
		public bool IsText
		{
			get {
				if (desktop.focused is not { Enabled: true } window || window.Events is not ILibreTextInputEvents events || !events.TryGetTextInput(out LibreTextInput input) || input.IsPassword)
					return false;
				Rect area = window.Area;
				double unit = area.Width / Math.Max(1, window.Bounds.Width);
				var caret = new Rect(area.X + input.CaretX * unit, area.Y + input.CaretY * unit, 1, Math.Max(1, input.CaretHeight * unit));
				if (caret != Caret) {
					Caret = caret;
					desktop.InvalidateArrange();
				}
				return true;
			}
		}

		protected override Size MeasureOverride(Size availableSize) => default;
		protected override Size ArrangeOverride(Size finalSize) => finalSize;
		protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

		protected override void OnPreviewKeyDown(KeyEventArgs e) => OnKey(e, LibreInputEventKind.KeyDown);
		protected override void OnPreviewKeyUp(KeyEventArgs e) => OnKey(e, LibreInputEventKind.KeyUp);

		void OnKey(KeyEventArgs e, LibreInputEventKind kind)
		{
			Key key = e.Key == Key.System ? e.SystemKey : e.Key;
			LibreInputModifiers modifiers = Modifiers;
			// Text comes only when nothing has handled the key.
			e.Handled = !IsTextKey(key) || (modifiers & (LibreInputModifiers.Control | LibreInputModifiers.Meta)) != 0;
			if (desktop.Drag != null) {
				desktop.ContinueDrag(kind == LibreInputEventKind.KeyDown && key == Key.Escape);
				return;
			}
			desktop.UpdateFocus();
			if (desktop.focused is { } window)
				desktop.Send(window, new(kind, Now, modifiers, KeyOf(key), null, default, default, default));
		}

		protected override void OnPreviewTextInput(TextCompositionEventArgs e)
		{
			e.Handled = true;
			bool isSystem = !string.IsNullOrEmpty(e.SystemText);
			string text = isSystem ? e.SystemText : e.Text;
			if (string.IsNullOrEmpty(text) || char.IsControl(text[0]) || desktop.Drag != null || desktop.focused is not { } window)
				return;
			desktop.Send(window, new(isSystem ? LibreInputEventKind.SystemTextInput : LibreInputEventKind.TextInput, Now, Modifiers, default, text, default, default, default));
		}

		static bool IsTextKey(Key key) => key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.Divide or Key.Space
			or >= Key.Oem1 and <= Key.Oem3 or >= Key.Oem4 and <= Key.Oem102 or Key.None or Key.ImeProcessed or Key.DeadCharProcessed;

		static LibreKey KeyOf(Key key) => key switch {
			Key.Return => LibreKey.Enter,
			Key.Back => LibreKey.Backspace,
			Key.Prior => LibreKey.PageUp,
			Key.Next => LibreKey.PageDown,
			Key.Capital => LibreKey.CapsLock,
			Key.Scroll => LibreKey.ScrollLock,
			Key.Snapshot => LibreKey.PrintScreen,
			Key.Apps => LibreKey.Menu,
			Key.LeftCtrl => LibreKey.LeftControl,
			Key.RightCtrl => LibreKey.RightControl,
			Key.LWin => LibreKey.LeftMeta,
			Key.RWin => LibreKey.RightMeta,
			Key.Oem1 => LibreKey.Semicolon,
			Key.OemPlus => LibreKey.Equal,
			Key.OemComma => LibreKey.Comma,
			Key.OemMinus => LibreKey.Minus,
			Key.OemPeriod => LibreKey.Period,
			Key.Oem2 => LibreKey.Slash,
			Key.Oem3 => LibreKey.GraveAccent,
			Key.Oem4 => LibreKey.LeftBracket,
			Key.Oem5 or Key.Oem102 => LibreKey.Backslash,
			Key.Oem6 => LibreKey.RightBracket,
			Key.Oem7 => LibreKey.Apostrophe,
			Key.Decimal => LibreKey.NumPadDecimal,
			Key.Divide => LibreKey.NumPadDivide,
			Key.Multiply => LibreKey.NumPadMultiply,
			Key.Subtract => LibreKey.NumPadSubtract,
			Key.Add => LibreKey.NumPadAdd,
			// The others have the same name.
			_ => Enum.TryParse(key.ToString(), out LibreKey same) ? same : LibreKey.Unknown,
		};

		/// <summary>By this OpenAvalon knows an element that takes the text of an input method.</summary>
		sealed class Peer(TextInputElement owner) : FrameworkElementAutomationPeer(owner), IValueProvider, ITextProvider
		{
			public override object? GetPattern(PatternInterface pattern)
				=> pattern is PatternInterface.Value or PatternInterface.Text ? ((TextInputElement)Owner).IsText ? this : null : base.GetPattern(pattern);

			public bool IsReadOnly => false;
			public string Value => "";
			public void SetValue(string value) { }
			public ITextRangeProvider DocumentRange => null!;
			public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.None;
			public ITextRangeProvider[] GetSelection() => [];
			public ITextRangeProvider[] GetVisibleRanges() => [];
			public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => null!;
			public ITextRangeProvider RangeFromPoint(Point screenLocation) => null!;
		}
	}
}
