// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Threading.Tasks;
using System.Windows.Threading;

using ICSharpCode.SharpDevelop.Designer.Remote;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// Keeps an enlarged design sharp. A zoom enlarges the picture that is there at once; when it has come to rest, the host is asked
/// to draw the design with as many pixels as the zoom needs (<see cref="DesignerRenderScale"/>). The host keeps that scale for the
/// frames that follow. One that forgot it, because it was started again, is asked again.
/// </summary>
public sealed class SharpZoom : IDisposable
{
	static readonly TimeSpan rest = TimeSpan.FromMilliseconds(250);
	const int MaximumTries = 5;

	readonly DesignSurface surface;
	readonly Func<int, Task<DesignerRenderFrame?>> redraw;
	readonly DispatcherTimer timer;
	bool drawing, disposed, unsupported;
	int tries;
	// The last scale asked for, and the one of the answer, which is smaller for a large design.
	int asked = 1;
	double answered = 1;

	/// <param name="redraw">Asks the host for a frame at a scale and shows it, unless it is temporary. Returns the frame, or null
	/// when it cannot be had now. A host that does not draw at another scale returns one without a picture.</param>
	public SharpZoom(DesignSurface surface, Func<int, Task<DesignerRenderFrame?>> redraw, TimeSpan? pause = null)
	{
		this.surface = surface;
		this.redraw = redraw;
		timer = new DispatcherTimer(DispatcherPriority.Background, surface.Dispatcher) { Interval = pause ?? rest };
		timer.Tick += OnRest;
		surface.ViewportChanged += OnViewportChanged;
	}

	bool IsSharp(int wanted) => surface.FrameScale == wanted || asked == wanted && surface.FrameScale == answered;

	void OnViewportChanged(object? sender, EventArgs e)
	{
		if (disposed || unsupported || !surface.HasRender)
			return;
		if (IsSharp(DesignerRenderScale.ForZoom(surface.ViewportScale))) {
			timer.Stop();
			return;
		}
		tries = 0;
		// From the last step of the zoom on.
		timer.Stop();
		timer.Start();
	}

	async void OnRest(object? sender, EventArgs e)
	{
		// A drag goes on with the picture it began with.
		if (drawing || surface.IsMouseCaptureWithin)
			return;
		timer.Stop();
		var wanted = DesignerRenderScale.ForZoom(surface.ViewportScale);
		if (IsSharp(wanted))
			return;
		drawing = true;
		var before = (asked, answered);
		var done = false;
		try {
			// Known before the frame is shown, which raises ViewportChanged.
			asked = wanted;
			answered = double.NaN;
			var frame = await redraw(wanted);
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
			(asked, answered) = before;
		// The zoom may have gone on meanwhile, or the host could not draw now.
		if (!IsSharp(DesignerRenderScale.ForZoom(surface.ViewportScale)) && (done || ++tries < MaximumTries))
			timer.Start();
	}

	public void Dispose()
	{
		disposed = true;
		timer.Stop();
		surface.ViewportChanged -= OnViewportChanged;
	}
}
