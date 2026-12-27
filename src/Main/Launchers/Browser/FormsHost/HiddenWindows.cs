using System.Drawing;
using System.Numerics;
using LibreWinForms.Platform;
using ProGPU.Scene;

namespace OpenDevelop.Launchers.Browser.FormsHost;

/// <summary>Windows that nobody sees: the design host draws the form into a picture.</summary>
sealed class HiddenWindows(ILibreHandleRegistry handles) : ILibreWindowService, ILibreMonitorService
{
	static readonly LibreRectangle screen = new(0, 0, 4000, 3000);

	public ILibreWindow Create(in LibreWindowCreateOptions options, ILibreWindowEvents events) => new HiddenWindow(handles, options, events);
	public IReadOnlyList<LibreMonitor> GetMonitors() => [new LibreMonitor("none", screen, screen, 1, IsPrimary: true) { NativeCoordinateScale = 1 }];
	public LibreMonitor GetNearest(LibreRectangle bounds) => GetMonitors()[0];
}

sealed class HiddenWindow : ILibreWindow
{
	readonly ILibreHandleRegistry handles;
	readonly ILibreWindowEvents events;
	LibreRectangle bounds;
	bool isClosed;

	public HiddenWindow(ILibreHandleRegistry handles, in LibreWindowCreateOptions options, ILibreWindowEvents events)
	{
		this.handles = handles;
		this.events = events;
		Title = options.Title;
		Owner = options.Owner;
		bounds = options.Bounds;
		State = options.InitialState;
		CoordinateMode = options.CoordinateMode;
		Opacity = options.Opacity;
		Visible = options.Options.HasFlag(LibreWindowOptions.Visible);
		Handle = handles.Allocate(this, LibreHandleKind.Window);
	}

	public LibreHandle Handle { get; }
	public string Title { get; set; }
	public LibreHandle Owner { get; set; }
	public LibreWindowState State { get; set; }
	public bool Visible { get; private set; }
	public bool Enabled { get; set; } = true;
	public bool TopMost { get; set; }
	public LibreWindowBorder Border { get; set; }
	public bool ShowInTaskbar { get; set; }
	public bool CanMinimize { get; set; }
	public bool CanMaximize { get; set; }
	public bool CanClose { get; set; }
	public double Opacity { get; set; }
	public LibreWindowCoordinateMode CoordinateMode { get; }
	public double FramebufferScale => 1;
	public double DpiScale => 1;

	public LibreRectangle Bounds {
		get => bounds;
		set {
			if (value == bounds)
				return;
			bounds = value;
			events.BoundsChanged(value);
		}
	}

	public void SetZOrder(LibreWindowZOrder value) { }
	public void SetCursor(LibreCursorShape shape) { }
	public void SetCursorVisible(bool visible) { }
	public void SetSizeConstraints(LibreSize minimum, LibreSize maximum) { }
	public void SetIcons(IReadOnlyList<LibreWindowIcon> icons) { }
	public void Show() => Visible = true;
	public void Hide() => Visible = false;
	public void Activate() { }
	public void PresentPendingPaint() { }

	public void Close()
	{
		if (!isClosed && events.Closing())
			Dispose();
	}

	public void Dispose()
	{
		if (isClosed)
			return;
		isClosed = true;
		Visible = false;
		events.Closed();
		handles.Release(Handle);
	}
}

/// <summary>Only to measure: nothing that is drawn into a window can be seen.</summary>
sealed class HiddenPainting : ILibrePaintService, ILibreAdornerService
{
	public Graphics CreateGraphics(LibreHandle target, LibrePoint origin, LibreRectangle clipRectangle)
	{
		var recording = new DrawingContext();
		return Graphics.FromProGpuDrawingContext(recording, new RectangleF(clipRectangle.X, clipRectangle.Y, clipRectangle.Width, clipRectangle.Height),
			Matrix4x4.CreateTranslation(origin.X, origin.Y, 0), recording.Clear);
	}

	public Graphics CreateGraphics(LibreHandle owner, LibreAdornerId adorner, LibreRectangle bounds, LibreRectangle clipRectangle)
		=> CreateGraphics(owner, default, clipRectangle);

	public void Remove(LibreHandle owner, LibreAdornerId adorner) { }
	public void Invalidate(LibreHandle target, LibreRectangle dirtyRectangle) { }
	public void InvalidateAll(LibreHandle target) { }
	public void Present(LibreHandle target) { }
}

sealed class NoFileDialogs : ILibreFileDialogService
{
	public LibreFileDialogResult Show(in LibreFileDialogRequest request) => new(false, [], request.FilterIndex, false);
}

sealed class NoDragDrop : ILibreDragDropService
{
	public bool IsSupported => false;
	public void SetTargetEnabled(LibreHandle target, bool enabled) { }
	public LibreDragDropEffects DoDragDrop(LibreDragDropRequest request, ILibreDragDropSession session) => LibreDragDropEffects.None;
}
