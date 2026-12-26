using System.Drawing;
using System.Drawing.Drawing2D;
using System.Numerics;
using LibreWinForms.Platform;
using ProGPU.Scene;

namespace OpenDevelop.Launchers.Browser.WindowsForms;

sealed class PaintService(Desktop desktop, ILibreHandleRegistry handles) : ILibrePaintService, ILibreAdornerService, ILibreReversibleDrawingService
{
	readonly List<(char Kind, LibreRectangle Area, LibrePoint Start, LibrePoint End, LibreArgbColor Color, LibreReversibleFrameStyle Style)> reversible = [];

	DesktopWindow Get(LibreHandle handle) => handles.TryGet(handle, out DesktopWindow? window) ? window
		: throw new ArgumentException("The handle is not that of a window.", nameof(handle));

	public Graphics CreateGraphics(LibreHandle target, LibrePoint origin, LibreRectangle clipRectangle)
	{
		if (handles.TryGet(target, out DesktopWindow? window))
			return window.CreateGraphics(origin, clipRectangle);
		// A control without a window yet: only to measure.
		var recording = new DrawingContext();
		Graphics graphics = Graphics.FromProGpuDrawingContext(recording, ToRectangle(clipRectangle), Matrix4x4.CreateTranslation(origin.X, origin.Y, 0), recording.Clear);
		graphics.SetClip(new RectangleF(clipRectangle.X - origin.X, clipRectangle.Y - origin.Y, clipRectangle.Width, clipRectangle.Height));
		return graphics;
	}

	public void Invalidate(LibreHandle target, LibreRectangle dirtyRectangle) => Get(target).RequestPaint(dirtyRectangle);
	public void InvalidateAll(LibreHandle target) => Get(target).RequestPaint(null);
	public void Present(LibreHandle target) => Get(target).PresentPendingPaint();

	public Graphics CreateGraphics(LibreHandle owner, LibreAdornerId adorner, LibreRectangle bounds, LibreRectangle clipRectangle)
		=> Get(owner).CreateAdorner(adorner, bounds, clipRectangle);

	public void Remove(LibreHandle owner, LibreAdornerId adorner) => Get(owner).RemoveAdorner(adorner);

	public void DrawFrame(LibreRectangle rectangle, LibreArgbColor backColor, LibreReversibleFrameStyle style) => Toggle(('f', rectangle, default, default, backColor, style));
	public void DrawLine(LibrePoint start, LibrePoint end, LibreArgbColor backColor) => Toggle(('l', default, start, end, backColor, default));
	public void FillRectangle(LibreRectangle rectangle, LibreArgbColor backColor) => Toggle(('r', rectangle, default, default, backColor, default));

	/// <summary>The same drawing a second time takes the first one away.</summary>
	void Toggle((char Kind, LibreRectangle Area, LibrePoint Start, LibrePoint End, LibreArgbColor Color, LibreReversibleFrameStyle Style) drawing)
	{
		if (!reversible.Remove(drawing))
			reversible.Add(drawing);
		desktop.DrawOver(graphics => {
			foreach (var (kind, area, start, end, back, style) in reversible) {
				Color color = Color.FromArgb(back.Value).GetBrightness() < 0.5f ? Color.White : Color.Black;
				using var pen = new Pen(color, kind == 'f' && style == LibreReversibleFrameStyle.Thick ? 2 : 1);
				if (kind == 'l')
					graphics.DrawLine(pen, start.X, start.Y, end.X, end.Y);
				else if (area.IsEmpty)
					continue;
				else if (kind == 'f') {
					if (style == LibreReversibleFrameStyle.Dashed)
						pen.DashStyle = DashStyle.Dot;
					graphics.DrawRectangle(pen, area.X, area.Y, area.Width - 1, area.Height - 1);
				} else {
					using var brush = new HatchBrush(HatchStyle.Percent50, color, Color.Transparent);
					graphics.FillRectangle(brush, area.X, area.Y, area.Width, area.Height);
				}
			}
		});
	}

	public static RectangleF ToRectangle(LibreRectangle area) => new(area.X, area.Y, area.Width, area.Height);
}

/// <summary>What a window has drawn: a visual for each control, so that a control that changes is painted alone.</summary>
sealed class WindowPicture
{
	readonly DrawingVisual background = new(), direct = new();
	readonly ContainerVisual adorners = new();
	readonly Dictionary<LibreHandle, DrawingVisual> layers = [];
	readonly Dictionary<LibreAdornerId, DrawingVisual> adornerLayers = [];

	public WindowPicture() => Arrange([]);

	/// <summary>Its scale starts at the top left, not in the middle.</summary>
	public ContainerVisual Root { get; } = new() { RenderTransformOrigin = Vector2.Zero };

	void Arrange(List<DrawingVisual> ordered)
	{
		Visual[] wanted = [background, .. ordered, direct, adorners];
		if (Root.Children.SequenceEqual(wanted))
			return;
		Root.ClearChildren();
		foreach (Visual visual in wanted)
			Root.AddChild(visual);
	}

	public void Resize(Vector2 size)
	{
		Root.Size = adorners.Size = background.Size = direct.Size = size;
		Root.ClipBounds = new(0, 0, size.X, size.Y);
	}

	/// <summary>Adds what a control has drawn outside of its Paint event. The next paint removes it.</summary>
	public void DrawDirectly(DrawingContext recording)
	{
		direct.Context.Append(recording);
		direct.Invalidate();
	}

	public void SetAdorner(LibreAdornerId id, LibreRectangle bounds, LibreRectangle clip, DrawingContext recording)
	{
		if (!adornerLayers.TryGetValue(id, out DrawingVisual? visual)) {
			adornerLayers.Add(id, visual = new DrawingVisual());
			adorners.AddChild(visual);
		}
		Place(visual, bounds, clip);
		visual.Context.Clear();
		visual.Context.Append(recording);
		visual.Invalidate();
	}

	public void RemoveAdorner(LibreAdornerId id)
	{
		if (adornerLayers.Remove(id, out DrawingVisual? visual))
			adorners.RemoveChild(visual);
	}

	static void Place(DrawingVisual visual, LibreRectangle bounds, LibreRectangle clip)
	{
		visual.Offset = new(bounds.X, bounds.Y);
		visual.Size = new(bounds.Width, bounds.Height);
		visual.ClipBounds = new(clip.X - bounds.X, clip.Y - bounds.Y, clip.Width, clip.Height);
	}

	/// <summary>One paint of the window.</summary>
	public sealed class Frame : ILibreRetainedPaintFrame, IDisposable
	{
		readonly WindowPicture picture;
		readonly Func<DrawingContext, RectangleF, Graphics> record;
		readonly List<DrawingVisual> ordered = [];
		readonly HashSet<LibreHandle> visited = [];

		public Frame(WindowPicture picture, LibreRectangle surface, LibreRectangle dirty, Func<DrawingContext, RectangleF, Graphics> record)
		{
			(this.picture, this.record, SurfaceBounds, DirtyRectangle) = (picture, record, surface, dirty);
			picture.direct.Context.Clear();
			picture.direct.Invalidate();
			picture.background.Context.Clear();
			Graphics = record(picture.background.Context, PaintService.ToRectangle(surface));
		}

		public Graphics Graphics { get; }
		public LibreRectangle SurfaceBounds { get; }
		public LibreRectangle DirtyRectangle { get; }

		public ILibrePaintLayer OpenLayer(LibreHandle target, LibreRectangle bounds, LibreRectangle clipRectangle)
		{
			if (!visited.Add(target))
				throw new InvalidOperationException("A control has one layer in a paint.");
			bool isNew = !picture.layers.TryGetValue(target, out DrawingVisual? visual);
			if (isNew)
				picture.layers.Add(target, visual = new DrawingVisual());
			ordered.Add(visual!);
			Place(visual!, bounds, clipRectangle);
			if (!isNew && !ToRectangle(bounds).IntersectsWith(ToRectangle(DirtyRectangle)))
				return new Layer(null, null);
			visual!.Context.Clear();
			Graphics graphics = record(visual.Context, new RectangleF(0, 0, bounds.Width, bounds.Height));
			graphics.SetClip(new RectangleF(clipRectangle.X - bounds.X, clipRectangle.Y - bounds.Y, clipRectangle.Width, clipRectangle.Height));
			return new Layer(graphics, visual);
		}

		static Rectangle ToRectangle(LibreRectangle area) => new(area.X, area.Y, area.Width, area.Height);

		public void Dispose()
		{
			Graphics.Dispose();
			picture.background.Invalidate();
			foreach (LibreHandle gone in picture.layers.Keys.Where(handle => !visited.Contains(handle)).ToArray())
				picture.layers.Remove(gone);
			picture.Arrange(ordered);
		}

		sealed class Layer(Graphics? graphics, DrawingVisual? visual) : ILibrePaintLayer
		{
			public Graphics? Graphics => graphics;
			public void Dispose()
			{
				graphics?.Dispose();
				visual?.Invalidate();
			}
		}
	}
}
