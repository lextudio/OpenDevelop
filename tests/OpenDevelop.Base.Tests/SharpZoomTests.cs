using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>When the design surface asks for a frame with more pixels.</summary>
public sealed class SharpZoomTests
{
	[Fact]
	public void The_design_is_drawn_again_once_the_zoom_rests()
		=> WpfTestChild.Run("-method", "*SharpZoomChildTests.The_design_is_drawn_again_once_the_zoom_rests");

	[Fact]
	public void On_a_screen_with_more_pixels_the_design_gets_sharp_after_the_last_edit()
		=> WpfTestChild.Run("-method", "*SharpZoomChildTests.On_a_screen_with_more_pixels_the_design_gets_sharp_after_the_last_edit");
}

public sealed class SharpZoomChildTests
{
	static DesignerRenderFrame Frame(int scale) => new() {
		Width = 100 * scale, Height = 50 * scale, Dpi = scale, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[100 * scale * 50 * scale * 4])
	};

	static void RunFor(int milliseconds)
	{
		var frame = new DispatcherFrame();
		var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
		timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
		timer.Start();
		Dispatcher.PushFrame(frame);
	}

	[UIFact]
	public void The_design_is_drawn_again_once_the_zoom_rests()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by SharpZoomTests in a fresh process.");
		var surface = new DesignSurface();
		surface.Measure(new Size(600, 400));
		surface.Arrange(new Rect(0, 0, 600, 400));
		surface.UpdateLayout();
		var asked = new List<int>();
		var largest = 4;
		using var zoom = new SharpZoom(surface, (scale, _) => {
			asked.Add(scale);
			var frame = Frame(Math.Min(scale, largest));
			surface.SetRender(frame);
			return Task.FromResult<DesignerRenderFrame?>(frame);
		}, TimeSpan.FromMilliseconds(80));

		surface.SetRender(Frame(1));
		surface.SetViewport(1, 0, 0);
		RunFor(400);
		Assert.Empty(asked);

		// Several steps, one frame.
		foreach (var step in new[] { 1.2, 1.4, 1.7 })
			surface.SetViewport(step, 0, 0);
		Assert.Empty(asked);
		RunFor(400);
		Assert.Equal([2], asked);
		Assert.Equal(2, surface.FrameScale);
		// Still enough pixels.
		surface.SetViewport(2, 0, 0);
		RunFor(400);
		Assert.Equal([2], asked);

		// A host that was started again draws as at first.
		surface.SetRender(Frame(1));
		RunFor(400);
		Assert.Equal([2, 2], asked);

		// A design that is too large for the scale is not asked for again and again.
		largest = 3;
		surface.SetViewport(4, 0, 0);
		RunFor(600);
		Assert.Equal([2, 2, 4], asked);
		surface.SetRender(Frame(3));
		RunFor(400);
		Assert.Equal([2, 2, 4], asked);

		surface.SetViewport(1, 0, 0);
		RunFor(400);
		Assert.Equal([2, 2, 4, 1], asked);
		Assert.Equal(1, surface.FrameScale);
	}

	[UIFact]
	public void On_a_screen_with_more_pixels_the_design_gets_sharp_after_the_last_edit()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by SharpZoomTests in a fresh process.");
		var surface = new DesignSurface();
		surface.Measure(new Size(600, 400));
		surface.Arrange(new Rect(0, 0, 600, 400));
		surface.UpdateLayout();
		var asked = new List<(int, int)>();
		var screen = 2d;
		using var zoom = new SharpZoom(surface, (scale, editScale) => {
			asked.Add((scale, editScale));
			var frame = Frame(scale);
			surface.SetRender(frame);
			return Task.FromResult<DesignerRenderFrame?>(frame);
		}, TimeSpan.FromMilliseconds(80), () => screen);

		surface.SetRender(Frame(1));
		surface.SetViewport(1, 0, 0);
		RunFor(400);
		Assert.Equal([(2, 1)], asked);
		Assert.Equal(2, surface.FrameScale);

		// Several edits, one sharp frame after them.
		for (var edit = 0; edit < 3; edit++)
			surface.SetRender(Frame(1));
		Assert.Equal(1, surface.FrameScale);
		Assert.Single(asked);
		RunFor(400);
		Assert.Equal([(2, 1), (2, 1)], asked);

		// Enlarged, the edits have the pixels of the zoom. There are enough for the screen at half of it.
		surface.SetViewport(2, 0, 0);
		RunFor(400);
		Assert.Equal((4, 2), asked[^1]);
		surface.SetViewport(0.5, 0, 0);
		RunFor(400);
		Assert.Equal((1, 1), asked[^1]);

		// The same picture is enough on a plain screen, but the next edits need another scale.
		surface.SetViewport(1, 0, 0);
		RunFor(400);
		Assert.Equal((2, 1), asked[^1]);
		var count = asked.Count;
		screen = 1;
		surface.SetViewport(2, 0, 0);
		RunFor(400);
		Assert.Equal((2, 2), asked[^1]);
		Assert.Equal(count + 1, asked.Count);
	}
}
