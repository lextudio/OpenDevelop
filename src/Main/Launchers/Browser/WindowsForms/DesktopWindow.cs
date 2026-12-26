using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using LibreWinForms.Platform;
using ProGPU.Backend;
using ProGPU.Scene;

namespace OpenDevelop.Launchers.Browser.WindowsForms;

/// <summary>A place of a window that a mouse can press.</summary>
[Flags]
enum WindowPart
{
	None = 0,
	Content = 1,
	Title = 2,
	Minimize = 4,
	Maximize = 8,
	Close = 16,
	Left = 32,
	Top = 64,
	Right = 128,
	Bottom = 256,
	Edges = Left | Top | Right | Bottom,
	Buttons = Minimize | Maximize | Close,
}

/// <summary>A form, a dialog, or something that drops down, with the title bar that an operating system would give it. Its bounds are those of its
/// content, in the units of Windows Forms: device pixels for a program that knows the scale of the screen, and otherwise those of 96 DPI.</summary>
sealed class DesktopWindow : ILibreWindow
{
	/// <summary>In units of WPF.</summary>
	public const double TitleHeight = 31, EdgeWidth = 6;
	const int ButtonWidth = 44, MinimizedWidth = 220, SmallestWidth = 140;

	readonly Desktop desktop;
	readonly ILibreHandleRegistry handles;
	readonly WindowPicture picture = new();
	readonly DrawingVisual frame = new() { RenderTransformOrigin = Vector2.Zero };
	readonly bool scalesItself;
	string title;
	LibreHandle owner;
	LibreRectangle bounds, normalBounds;
	LibreWindowState state;
	LibreWindowBorder border;
	LibreRectangle? dirty;
	LibreSize minimum, maximum;
	LibreCursorShape cursor;
	Bitmap? icon;
	WindowPart hot;
	double opacity, knownScale;
	bool isEnabled = true, isTopMost, canMinimize, canMaximize, canClose, isCursorVisible = true;
	bool isPaintWanted, isPainting, isFrameDrawnActive, hasBeenShown, isClosed;

	public DesktopWindow(Desktop desktop, ILibreHandleRegistry handles, in LibreWindowCreateOptions options, ILibreWindowEvents events)
	{
		(this.desktop, this.handles, Events) = (desktop, handles, events);
		CoordinateMode = options.CoordinateMode;
		scalesItself = options.ScaleOnDpiChange;
		IsPopup = options.Options.HasFlag(LibreWindowOptions.Popup);
		IsTransparentForInput = options.Options.HasFlag(LibreWindowOptions.InputTransparent);
		isTopMost = options.Options.HasFlag(LibreWindowOptions.TopMost);
		border = !options.Options.HasFlag(LibreWindowOptions.Decorated) ? LibreWindowBorder.Hidden
			: options.Options.HasFlag(LibreWindowOptions.Resizable) ? LibreWindowBorder.Resizable : LibreWindowBorder.Fixed;
		(title, owner, opacity, minimum, maximum) = (options.Title, options.Owner, options.Opacity, options.MinimumSize, options.MaximumSize);
		(canMinimize, canMaximize, canClose, ShowInTaskbar) = (options.CanMinimize, options.CanMaximize, options.CanClose, options.ShowInTaskbar);
		knownScale = desktop.Scale;
		bounds = normalBounds = Limit(options.Bounds);
		state = options.InitialState;
		if (state is LibreWindowState.Maximized or LibreWindowState.FullScreen)
			bounds = FillingBounds();
		Root.AddChild(frame);
		Root.AddChild(picture.Root);
		Root.Opacity = (float)opacity;
		Handle = handles.Allocate(this, LibreHandleKind.Window);
		desktop.Add(this);
		if (options.Options.HasFlag(LibreWindowOptions.Visible))
			Show();
	}

	public ILibreWindowEvents Events { get; }
	public LibreHandle Handle { get; }
	public LibreWindowCoordinateMode CoordinateMode { get; }
	public ContainerVisual Root { get; } = new();
	public bool IsPopup { get; }
	public bool IsTransparentForInput { get; }
	public bool ShowInTaskbar { get; set; }
	public bool Visible { get; private set; }
	public double FramebufferScale => desktop.Scale;
	public double DpiScale => desktop.Scale;
	public LibreCursorShape? Cursor => isCursorVisible ? cursor : null;
	public DesktopWindow? OwnerWindow => handles.TryGet(owner, out DesktopWindow? window) ? window : null;
	/// <summary>Not when the window that it belongs to is minimized.</summary>
	public bool IsOnDesktop => Visible && !isClosed && OwnerWindow?.state != LibreWindowState.Minimized;
	public bool HasTitle => border != LibreWindowBorder.Hidden && state != LibreWindowState.FullScreen;

	/// <summary>Device pixels for each unit of the bounds.</summary>
	double Unit => CoordinateMode == LibreWindowCoordinateMode.Logical ? desktop.Scale : 1;

	public string Title
	{
		get => title;
		set {
			title = value;
			DrawFrame();
		}
	}

	public LibreHandle Owner
	{
		get => owner;
		set {
			if (value == Handle)
				throw new ArgumentException("A window cannot own itself.", nameof(value));
			owner = value;
			desktop.Arrange();
		}
	}

	public LibreRectangle Bounds
	{
		get => bounds;
		set {
			value = Limit(value);
			if (state is LibreWindowState.Normal)
				normalBounds = value;
			else if (state is not LibreWindowState.Minimized)
				return;
			SetBounds(value);
		}
	}

	void SetBounds(LibreRectangle value)
	{
		if (isClosed || value == bounds)
			return;
		bool isResized = (value.Width, value.Height) != (bounds.Width, bounds.Height);
		bounds = value;
		Place();
		if (isResized) {
			DrawFrame();
			RequestPaint(null);
		}
		Events.BoundsChanged(bounds);
	}

	LibreRectangle Limit(LibreRectangle value)
	{
		static int Within(int size, int least, int most) => Math.Max(Math.Max(1, least), most > 0 ? Math.Min(size, most) : size);
		return new(value.X, value.Y, Within(value.Width, minimum.Width, maximum.Width), Within(value.Height, minimum.Height, maximum.Height));
	}

	public LibreWindowState State
	{
		get => state;
		set {
			if (isClosed || state == value)
				return;
			LibreWindowState previous = state;
			state = value;
			hot = WindowPart.None;
			desktop.Arrange();
			if (value is LibreWindowState.Minimized)
				desktop.ActivateAnother(this);
			else {
				SetBounds(value == LibreWindowState.Normal ? normalBounds : FillingBounds());
				if (previous == LibreWindowState.Minimized) {
					RequestPaint(null);
					desktop.Activate(this);
				}
			}
			DrawFrame();
			Place();
			if (!isClosed)
				Events.StateChanged(value);
		}
	}

	/// <summary>All of the desktop, below the title bar.</summary>
	LibreRectangle FillingBounds()
	{
		double top = HasTitle ? TitleHeight : 0, scale = desktop.Scale / Unit;
		return new(0, (int)Math.Round(top * scale), Math.Max(1, (int)(desktop.Size.Width * scale)), Math.Max(1, (int)((desktop.Size.Height - top) * scale)));
	}

	public bool Enabled
	{
		get => isEnabled;
		set {
			if (isEnabled == value)
				return;
			isEnabled = value;
			if (!value)
				desktop.Send(this, new(LibreInputEventKind.FocusLost, Desktop.Now, default, default, null, default, default, default), evenIfDisabled: true);
			else
				desktop.FocusAgain(this);
		}
	}

	public bool TopMost
	{
		get => isTopMost;
		set {
			isTopMost = value;
			desktop.Arrange();
		}
	}

	public LibreWindowBorder Border { get => border; set => Change(ref border, value); }
	public bool CanMinimize { get => canMinimize; set => Change(ref canMinimize, value); }
	public bool CanMaximize { get => canMaximize; set => Change(ref canMaximize, value); }
	public bool CanClose { get => canClose; set => Change(ref canClose, value); }

	void Change<T>(ref T field, T value)
	{
		if (EqualityComparer<T>.Default.Equals(field, value))
			return;
		field = value;
		if (state == LibreWindowState.Maximized)
			SetBounds(FillingBounds());
		DrawFrame();
	}

	public double Opacity
	{
		get => opacity;
		set {
			opacity = value;
			Root.Opacity = (float)value;
			desktop.Render();
		}
	}

	public void SetZOrder(LibreWindowZOrder value) => desktop.Move(this, value == LibreWindowZOrder.Front);

	public void SetCursor(LibreCursorShape shape)
	{
		cursor = shape;
		desktop.UpdateCursor();
	}

	public void SetCursorVisible(bool visible)
	{
		isCursorVisible = visible;
		desktop.UpdateCursor();
	}

	public void SetSizeConstraints(LibreSize minimum, LibreSize maximum)
	{
		(this.minimum, this.maximum) = (minimum, maximum);
		if (state == LibreWindowState.Normal)
			Bounds = bounds;
	}

	public void SetIcons(IReadOnlyList<LibreWindowIcon> icons)
	{
		icon?.Dispose();
		icon = null;
		if (icons.Count > 0) {
			int size = (int)Math.Round(16 * desktop.Scale);
			LibreWindowIcon best = (icons.Where(image => image.Width >= size).MinBy(image => image.Width) ?? icons.MaxBy(image => image.Width)!).Resize(size, size);
			var pixels = new byte[best.PixelByteLength];
			best.CopyPixelsTo(pixels);
			for (int i = 0; i < pixels.Length; i += 4)
				(pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
			icon = new Bitmap(size, size, PixelFormat.Format32bppArgb);
			BitmapData data = icon.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
			for (int row = 0; row < size; row++)
				Marshal.Copy(pixels, row * size * 4, data.Scan0 + row * data.Stride, size * 4);
			icon.UnlockBits(data);
		}
		DrawFrame();
	}

	public void Show()
	{
		ObjectDisposedException.ThrowIf(isClosed, this);
		if (Visible)
			return;
		Visible = true;
		bool isFirst = !hasBeenShown;
		hasBeenShown = true;
		if (isFirst && state is (LibreWindowState.Maximized or LibreWindowState.FullScreen))
			Events.BoundsChanged(bounds); // It has only asked for its normal ones.
		else if (isFirst && HasTitle && state == LibreWindowState.Normal)
			MoveIntoView();
		DrawFrame();
		Place();
		desktop.Move(this, toFront: true);
		if (!IsPopup)
			desktop.Activate(this);
		RequestPaint(null);
	}

	/// <summary>A new window at the usual place may go beyond the tab, and its title bar has to be there to move it.</summary>
	public void MoveIntoView()
	{
		double scale = desktop.Scale / Unit;
		int Fit(int start, int length, double before, double all) => (int)Math.Max(before * scale, Math.Min(start, (all - 1) * scale - length));
		SetBounds(normalBounds = bounds with {
			X = Fit(bounds.X, bounds.Width, 1, desktop.Size.Width),
			Y = Fit(bounds.Y, bounds.Height, TitleHeight + 1, desktop.Size.Height),
		});
	}

	public void Hide()
	{
		if (!Visible)
			return;
		Visible = false;
		desktop.Arrange();
		desktop.ActivateAnother(this);
	}

	public void Activate()
	{
		if (state == LibreWindowState.Minimized)
			State = LibreWindowState.Normal;
		desktop.Move(this, toFront: true);
		desktop.Activate(this);
	}

	public void Close()
	{
		if (!isClosed && Events.Closing())
			Dispose();
	}

	public void Dispose()
	{
		if (isClosed)
			return;
		isClosed = true;
		Visible = false;
		desktop.Remove(this);
		handles.Release(Handle);
		icon?.Dispose();
		Events.Closed();
	}

	/// <summary>The tab has another size, or the browser another zoom.</summary>
	public void FollowDesktop()
	{
		double scale = desktop.Scale, change = scale / knownScale;
		knownScale = scale;
		if (change != 1 && CoordinateMode == LibreWindowCoordinateMode.DevicePixels) {
			int Scaled(int value) => (int)Math.Round(value * change);
			normalBounds = new(Scaled(normalBounds.X), Scaled(normalBounds.Y), scalesItself ? Scaled(normalBounds.Width) : normalBounds.Width,
				scalesItself ? Scaled(normalBounds.Height) : normalBounds.Height);
		}
		if (state is LibreWindowState.Maximized or LibreWindowState.FullScreen)
			SetBounds(FillingBounds());
		else
			SetBounds(normalBounds);
		if (change != 1 && !isClosed) {
			Events.PresentationScaleChanged(scale);
			DrawFrame();
			RequestPaint(null);
		}
		Place();
	}

	/// <summary>Where the content is on the page, in units of WPF.</summary>
	public System.Windows.Rect Area
	{
		get {
			double scale = Unit / desktop.Scale;
			return new(bounds.X * scale, bounds.Y * scale, bounds.Width * scale, bounds.Height * scale);
		}
	}

	System.Windows.Rect FrameArea
	{
		get {
			if (state == LibreWindowState.Minimized)
				return new(8 + desktop.PlaceOfMinimized(this) * (MinimizedWidth + 8), desktop.Size.Height - TitleHeight - 8, MinimizedWidth, TitleHeight);
			System.Windows.Rect area = Area;
			return HasTitle ? new(area.X, area.Y - TitleHeight, area.Width, area.Height + TitleHeight) : area;
		}
	}

	public LibrePoint ToContent(System.Windows.Point point)
	{
		System.Windows.Rect area = Area;
		double scale = desktop.Scale / Unit;
		return new((int)Math.Floor((point.X - area.X) * scale), (int)Math.Floor((point.Y - area.Y) * scale));
	}

	public LibrePoint ToScreen(System.Windows.Point point)
	{
		double scale = desktop.Scale / Unit;
		return new((int)Math.Floor(point.X * scale), (int)Math.Floor(point.Y * scale));
	}

	/// <summary>Moves or resizes the window as far as the mouse has gone since it held the title bar or an edge.</summary>
	public void DragTo(WindowPart part, LibreRectangle start, System.Windows.Vector distance)
	{
		double scale = desktop.Scale / Unit;
		int x = (int)Math.Round(distance.X * scale), y = (int)Math.Round(distance.Y * scale);
		if (part == WindowPart.Title) {
			Bounds = start with { X = start.X + x, Y = Math.Max((int)(TitleHeight * scale), start.Y + y) };
			return;
		}
		int width = start.Width + (part.HasFlag(WindowPart.Right) ? x : part.HasFlag(WindowPart.Left) ? -x : 0);
		int height = start.Height + (part.HasFlag(WindowPart.Bottom) ? y : part.HasFlag(WindowPart.Top) ? -y : 0);
		LibreRectangle size = Limit(new(0, 0, Math.Max((int)(SmallestWidth * scale), width), Math.Max(1, height)));
		Bounds = new(part.HasFlag(WindowPart.Left) ? start.Right - size.Width : start.X, part.HasFlag(WindowPart.Top) ? start.Bottom - size.Height : start.Y,
			size.Width, size.Height);
	}

	public WindowPart HitTest(System.Windows.Point point)
	{
		System.Windows.Rect area = FrameArea;
		bool isInside = area.Contains(point);
		if (HasTitle && isInside && point.Y < area.Y + TitleHeight) {
			double fromRight = area.Right - point.X;
			foreach (WindowPart button in ButtonsFromRight()) {
				if ((fromRight -= ButtonWidth) < 0 && point.Y >= area.Y + 3)
					return button;
			}
		}
		if (HasTitle && border == LibreWindowBorder.Resizable && state == LibreWindowState.Normal) {
			// Mostly outside, so that the content has its own edge.
			System.Windows.Rect outer = area, inner = area;
			outer.Inflate(EdgeWidth, EdgeWidth);
			inner.Inflate(-1, -3);
			if (outer.Contains(point) && !inner.Contains(point)) {
				const double Corner = 12;
				WindowPart part = WindowPart.None;
				if (point.X < area.Left + Corner && (point.X < inner.Left || point.Y < inner.Top || point.Y > inner.Bottom))
					part |= WindowPart.Left;
				else if (point.X > area.Right - Corner && (point.X > inner.Right || point.Y < inner.Top || point.Y > inner.Bottom))
					part |= WindowPart.Right;
				if (point.Y < area.Top + Corner && (point.Y < inner.Top || part != 0 && (point.X < inner.Left || point.X > inner.Right)))
					part |= WindowPart.Top;
				else if (point.Y > area.Bottom - Corner && (point.Y > inner.Bottom || part != 0 && (point.X < inner.Left || point.X > inner.Right)))
					part |= WindowPart.Bottom;
				return part;
			}
		}
		return !isInside ? WindowPart.None
			: HasTitle && point.Y < area.Y + TitleHeight ? WindowPart.Title
			: state == LibreWindowState.Minimized ? WindowPart.None : WindowPart.Content;
	}

	IEnumerable<WindowPart> ButtonsFromRight()
	{
		if (canClose)
			yield return WindowPart.Close;
		if (canMaximize)
			yield return WindowPart.Maximize;
		if (canMinimize)
			yield return WindowPart.Minimize;
	}

	/// <summary>The button of the title bar that the mouse is over.</summary>
	public void SetHot(WindowPart part)
	{
		part &= WindowPart.Buttons;
		if (hot == part)
			return;
		hot = part;
		DrawFrame();
	}

	public void UpdateActive()
	{
		if (isFrameDrawnActive != (desktop.ActiveWindow == this))
			DrawFrame();
	}

	public void Place()
	{
		if (isClosed)
			return;
		double scale = desktop.Scale;
		System.Windows.Rect area = Area, whole = FrameArea;
		// On whole pixels, or text gets blurred.
		static Vector2 Pixels(double x, double y) => new((float)Math.Round(x), (float)Math.Round(y));
		Vector2 origin = Pixels(whole.X * scale, whole.Y * scale);
		Root.Offset = origin;
		Root.Size = Pixels(whole.Width * scale, whole.Height * scale);
		frame.Scale = new((float)scale, (float)scale, 1);
		picture.Root.Offset = Pixels(area.X * scale, area.Y * scale) - origin;
		picture.Root.Scale = new((float)Unit, (float)Unit, 1);
		picture.Root.IsVisible = state != LibreWindowState.Minimized;
		picture.Resize(new(bounds.Width, bounds.Height));
		desktop.Render();
	}

	/// <summary>The title bar, a line around the window and its shadow.</summary>
	void DrawFrame()
	{
		if (!Visible)
			return;
		frame.Context.Clear();
		bool isActive = isFrameDrawnActive = desktop.ActiveWindow == this;
		if (HasTitle) {
			System.Windows.Rect area = FrameArea;
			int width = (int)Math.Round(area.Width), height = (int)Math.Round(area.Height), titleHeight = (int)TitleHeight;
			using Graphics graphics = Graphics.FromProGpuDrawingContext(frame.Context, new RectangleF(-10, -10, width + 20, height + 20), Matrix4x4.Identity, 96, 96, (float)desktop.Scale);
			graphics.SmoothingMode = SmoothingMode.AntiAlias;
			if (state != LibreWindowState.Maximized) {
				for (int ring = isActive ? 7 : 4; ring > 1; ring--) {
					using var shadow = new SolidBrush(Color.FromArgb(7, 0, 0, 0));
					graphics.FillRectangle(shadow, -ring, 2 - ring, width + 2 * ring, height + 2 * ring);
				}
				using var line = new SolidBrush(isActive ? Color.FromArgb(120, 124, 132) : Color.FromArgb(176, 180, 188));
				graphics.FillRectangle(line, -1, -1, width + 2, height + 2);
			}
			using var back = new SolidBrush(isActive ? Color.White : Color.FromArgb(243, 243, 243));
			graphics.FillRectangle(back, 0, 0, width, state == LibreWindowState.Minimized ? height : titleHeight);
			Color text = isActive ? Color.FromArgb(26, 26, 26) : Color.FromArgb(128, 128, 128);
			int right = width;
			foreach (WindowPart button in ButtonsFromRight()) {
				right -= ButtonWidth;
				DrawButton(graphics, button, right, text);
			}
			int left = 9;
			if (icon != null) {
				graphics.DrawImage(icon, new Rectangle(left, (titleHeight - 16) / 2, 16, 16));
				left += 23;
			}
			if (right - left > 10) {
				using var font = new Font("Segoe UI", 9);
				using var brush = new SolidBrush(text);
				using var format = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
				graphics.DrawString(title, font, brush, new RectangleF(left, 0, right - left - 4, titleHeight), format);
			}
		}
		frame.Invalidate();
		desktop.Render();
	}

	void DrawButton(Graphics graphics, WindowPart button, int left, Color color)
	{
		if (hot == button) {
			using var back = new SolidBrush(button == WindowPart.Close ? Color.FromArgb(196, 43, 28) : Color.FromArgb(229, 229, 229));
			graphics.FillRectangle(back, left, 0, ButtonWidth, (int)TitleHeight);
			if (button == WindowPart.Close)
				color = Color.White;
		}
		using var pen = new Pen(color, 1);
		float x = left + ButtonWidth / 2 - 5 + 0.5f, y = (int)TitleHeight / 2 - 5 + 0.5f;
		switch (button) {
			case WindowPart.Close:
				graphics.DrawLine(pen, x, y, x + 9, y + 9);
				graphics.DrawLine(pen, x + 9, y, x, y + 9);
				break;
			case WindowPart.Maximize when state == LibreWindowState.Normal:
				graphics.DrawRectangle(pen, x, y, 9, 9);
				break;
			case WindowPart.Maximize:
				graphics.DrawRectangle(pen, x, y + 2, 7, 7);
				graphics.DrawLines(pen, [new PointF(x + 2, y + 2), new PointF(x + 2, y), new PointF(x + 9, y), new PointF(x + 9, y + 7), new PointF(x + 7, y + 7)]);
				break;
			case WindowPart.Minimize:
				graphics.DrawLine(pen, x, y + 5, x + 9, y + 5);
				break;
		}
	}

	// ---- What the program draws

	float Dpi => CoordinateMode == LibreWindowCoordinateMode.DevicePixels ? LibreWindowCoordinates.ToDeviceDpi(desktop.Scale) : 96;

	public void RequestPaint(LibreRectangle? area)
	{
		if (isClosed)
			return;
		if (!isPaintWanted)
			dirty = area;
		else if (dirty is { } known && area is { } added) {
			int x = Math.Min(known.X, added.X), y = Math.Min(known.Y, added.Y);
			dirty = new(x, y, Math.Max(known.Right, added.Right) - x, Math.Max(known.Bottom, added.Bottom) - y);
		} else
			dirty = null;
		isPaintWanted = true;
		desktop.SchedulePaint();
	}

	/// <summary>Control.Update. What it draws is seen in the page's next frame.</summary>
	public void PresentPendingPaint()
	{
		if (!isPaintWanted || isPainting || isClosed || !Visible)
			return;
		var surface = new LibreRectangle(0, 0, bounds.Width, bounds.Height);
		LibreRectangle area = dirty ?? surface;
		(isPaintWanted, dirty, isPainting) = (false, null, true);
		try {
			using (WgpuContext.PushCurrent(desktop.Gpu)) {
				using var paint = new WindowPicture.Frame(picture, surface, area,
					(context, size) => Graphics.FromProGpuDrawingContext(context, size, Matrix4x4.Identity, Dpi, Dpi, (float)Unit));
				Events.PaintRequested(paint);
			}
		} finally {
			isPainting = false;
		}
		desktop.Render();
	}

	Graphics Record(DrawingContext recording, RectangleF size, Matrix4x4 transform, Action<FlushIntention> flushed, Action completed)
		=> Graphics.FromProGpuDrawingContext(recording, size, transform, Dpi, Dpi, (float)Unit, desktop.Gpu, flushed, completed);

	/// <summary>Control.CreateGraphics.</summary>
	public Graphics CreateGraphics(LibrePoint origin, LibreRectangle clip)
	{
		var recording = new DrawingContext();
		int withoutContent = 0;
		void Commit()
		{
			if (!isClosed && recording.Commands.Count > withoutContent) {
				picture.DrawDirectly(recording);
				desktop.Render();
			}
			recording.Clear();
		}
		Graphics graphics = Record(recording, PaintService.ToRectangle(clip), Matrix4x4.CreateTranslation(origin.X, origin.Y, 0), _ => Commit(), Commit);
		graphics.SetClip(new RectangleF(clip.X - origin.X, clip.Y - origin.Y, clip.Width, clip.Height));
		withoutContent = recording.Commands.Count + 1; // The end of the clip.
		return graphics;
	}

	public Graphics CreateAdorner(LibreAdornerId id, LibreRectangle area, LibreRectangle clip)
	{
		var recording = new DrawingContext();
		Graphics graphics = Record(recording, new RectangleF(0, 0, area.Width, area.Height), Matrix4x4.Identity, _ => { }, () => {
			if (!isClosed) {
				picture.SetAdorner(id, area, clip, recording);
				desktop.Render();
			}
			recording.Clear();
		});
		graphics.SetClip(new RectangleF(clip.X - area.X, clip.Y - area.Y, clip.Width, clip.Height));
		return graphics;
	}

	public void RemoveAdorner(LibreAdornerId id)
	{
		picture.RemoveAdorner(id);
		desktop.Render();
	}
}
