// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop.Designer.Remote;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// Keeps a design sharp that is enlarged, or shown on a screen with more than one pixel for a unit. A zoom enlarges the picture
/// that is there at once; when it has come to rest, the host is asked to draw the design with as many pixels as the zoom and the
/// screen need (<see cref="DesignerRenderScale"/>). The pixels of the screen do not count for the frames of edits, which have to
/// come fast: after the last one the sharp picture is asked for again. So is it when the host was started again.
/// </summary>
public sealed class SharpZoom : IDisposable
{
	static readonly TimeSpan rest = TimeSpan.FromMilliseconds(250);
	const int MaximumTries = 5;

	readonly DesignSurface surface;
	readonly Func<int, int, Task<DesignerRenderFrame?>> redraw;
	readonly Func<double> screenScale;
	readonly DispatcherTimer timer;
	bool drawing, disposed, unsupported;
	int tries;
	// The last scale asked for, and the one of the answer, which is smaller for a large design.
	int asked = 1;
	// The scale that the host uses for the frames of edits.
	int askedForEdits = 1;
	double answered = 1;

	/// <param name="redraw">Asks the host for a frame at a scale, with the scale for the frames of edits after it, and shows it, unless
	/// it is temporary. Returns the frame, or null when it cannot be had now. A host that does not draw at another scale returns one
	/// without a picture.</param>
	/// <param name="screenScale">The pixels of the screen for each unit; null: of the screen that shows the surface.</param>
	public SharpZoom(DesignSurface surface, Func<int, int, Task<DesignerRenderFrame?>> redraw, TimeSpan? pause = null, Func<double>? screenScale = null)
	{
		this.screenScale = screenScale ?? (() => PresentationSource.FromVisual(surface)?.CompositionTarget?.TransformToDevice.M11 ?? 1);
		this.surface = surface;
		this.redraw = redraw;
		timer = new DispatcherTimer(DispatcherPriority.Background, surface.Dispatcher) { Interval = pause ?? rest };
		timer.Tick += OnRest;
		surface.ViewportChanged += OnViewportChanged;
	}

	(int Scale, int ForEdits) Wanted
		=> (DesignerRenderScale.ForZoom(surface.ViewportScale * Math.Max(1, screenScale())), DesignerRenderScale.ForZoom(surface.ViewportScale));

	bool IsSharp((int Scale, int ForEdits) wanted)
		=> askedForEdits == wanted.ForEdits && (surface.FrameScale == wanted.Scale || asked == wanted.Scale && surface.FrameScale == answered);

	void OnViewportChanged(object? sender, EventArgs e)
	{
		if (disposed || unsupported || !surface.HasRender)
			return;
		if (IsSharp(Wanted)) {
			timer.Stop();
			return;
		}
		tries = 0;
		// From the last step of the zoom, or the last edit, on.
		timer.Stop();
		timer.Start();
	}

	async void OnRest(object? sender, EventArgs e)
	{
		// A drag goes on with the picture it began with.
		if (drawing || surface.IsMouseCaptureWithin)
			return;
		timer.Stop();
		var wanted = Wanted;
		if (IsSharp(wanted))
			return;
		drawing = true;
		var before = (asked, askedForEdits, answered);
		var done = false;
		try {
			// Known before the frame is shown, which raises ViewportChanged.
			(asked, askedForEdits) = wanted;
			answered = double.NaN;
			var frame = await redraw(wanted.Scale, wanted.ForEdits);
			if (frame is { IsTemporary: false }) {
				done = true;
				answered = frame.Dpi;
				unsupported = string.IsNullOrEmpty(frame.Data) && string.IsNullOrEmpty(frame.PngBase64);
			}
		} catch (Exception exception) {
			if (exception is not OperationCanceledException)
				AddInLog.Log.Warn("Designer: could not draw the design for the zoom: " + exception.Message);
		} finally {
			drawing = false;
		}
		if (disposed || unsupported)
			return;
		if (!done)
			(asked, askedForEdits, answered) = before;
		// The zoom may have gone on meanwhile, or the host could not draw now.
		if (!IsSharp(Wanted) && (done || ++tries < MaximumTries))
			timer.Start();
	}

	public void Dispose()
	{
		disposed = true;
		timer.Stop();
		surface.ViewportChanged -= OnViewportChanged;
	}
}
