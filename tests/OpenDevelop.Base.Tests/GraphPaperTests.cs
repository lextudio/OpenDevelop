using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The graph paper around a design.</summary>
public sealed class GraphPaperTests
{
	[Fact]
	public void Two_strong_lines_cross_at_the_corner_of_the_design()
		=> WpfTestChild.Run("-method", "*GraphPaperChildTests.Two_strong_lines_cross_at_the_corner_of_the_design");
}

public sealed class GraphPaperChildTests
{
	static IEnumerable<DependencyObject> Below(DependencyObject parent)
		=> Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(parent)).Select(index => VisualTreeHelper.GetChild(parent, index)).SelectMany(child => Below(child).Prepend(child));

	[UIFact]
	public void Two_strong_lines_cross_at_the_corner_of_the_design()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by GraphPaperTests in a fresh process.");
		var strong = new SolidColorBrush(Colors.Red);
		var surface = new DesignSurface();
		surface.Resources["EdgePatternLine"] = new SolidColorBrush(Colors.Blue);
		surface.Resources["EdgePatternStrongLine"] = strong;
		void Layout()
		{
			surface.Measure(new Size(600, 400));
			surface.Arrange(new Rect(0, 0, 600, 400));
			surface.UpdateLayout();
		}
		Layout();
		surface.SetRender(new DesignerRenderFrame { Width = 900, Height = 700, Dpi = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[900 * 700 * 4]) });
		var paper = Below(surface).OfType<FrameworkElement>().Single(element => element.GetType().Name == "GraphPaperBackdrop");
		var scroller = Below(surface).OfType<ScrollViewer>().Single(viewer => viewer.Content is Canvas);
		var frame = Below(scroller).OfType<Image>().First(image => image.ActualWidth > 0 || image.Width > 0);

		Point Check()
		{
			Layout();
			var corner = frame.TranslatePoint(default, paper);
			var lines = VisualTreeHelper.GetDrawing(paper).Children.OfType<GeometryDrawing>().Where(drawing => ReferenceEquals(drawing.Brush, strong)).Select(drawing => drawing.Bounds).ToArray();
			Assert.NotEmpty(lines);
			bool IsOnLine(double place, IEnumerable<double> all) => all.Any(line => Math.Abs((line - place) % 60) < 0.6 || Math.Abs((line - place) % 60) > 59.4);
			Assert.True(IsOnLine(corner.X, lines.Where(line => line.Width == 1).Select(line => line.X)), $"{corner}: {string.Join(" ", lines)}");
			Assert.True(IsOnLine(corner.Y, lines.Where(line => line.Height == 1).Select(line => line.Y)), $"{corner}: {string.Join(" ", lines)}");
			// The paper is not cut off: a line within each 60 pixels, also before the design.
			Assert.InRange(lines.Where(line => line.Width == 1).Min(line => line.X), 0, 59.9);
			return corner;
		}

		surface.SetViewport(1, 0, 0);
		var still = Check();
		surface.SetViewport(1, 17, -9);
		var panned = Check();
		Assert.Equal(17, panned.X - still.X, 3);
		scroller.ScrollToHorizontalOffset(45);
		scroller.ScrollToVerticalOffset(70);
		Layout();
		Assert.Equal(panned.X - 45, Check().X, 3);
		surface.SetViewport(1.5, 0, 0);
		Check();
	}
}
