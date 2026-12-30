using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class BrushEyedropperTests
{
	[Fact]
	public void SamplesTheClickedPixelAndUnpremultipliesIt()
	{
		// 2x1 premultiplied BGRA: opaque red, then 50%-alpha blue (premultiplied to 0x80).
		var pixels = new byte[] { 0, 0, 255, 255, 0x80, 0, 0, 0x80 };
		var frame = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Pbgra32, null, pixels, 8);
		Assert.Equal(Color.FromArgb(255, 255, 0, 0), BrushEyedropper.Sample(frame, 0.1, 0.5));
		Assert.Equal(Color.FromArgb(0x80, 0, 0, 255), BrushEyedropper.Sample(frame, 0.9, 0.5));
		// The far edge belongs to the last pixel; outside the frame there is nothing to pick.
		Assert.Equal(Color.FromArgb(0x80, 0, 0, 255), BrushEyedropper.Sample(frame, 1, 1));
		Assert.Null(BrushEyedropper.Sample(frame, 1.5, 0.5));
		Assert.Null(BrushEyedropper.Sample(frame, -0.1, 0.5));
	}

	[Fact]
	public void TheButtonShowsItsWholeText_AlsoInANarrowPad()
		=> WpfTestChild.Run("-method", "*BrushEyedropperChildTests.TheButtonShowsItsWholeText_AlsoInANarrowPad");
}

public sealed class BrushEyedropperChildTests
{
	[UIFact]
	public void TheButtonShowsItsWholeText_AlsoInANarrowPad()
	{
		if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by BrushEyedropperTests in a fresh process.");
		foreach (var width in new[] { 160.0, 190, 220, 300 }) {
			var panel = new BrushEditorPanel(new BrushEditModel(new DesignerBrushInfo { Kind = BrushEditModel.SolidKind, Color = "#FF010203" })) {
				DesignFrame = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Pbgra32, null, new byte[4], 4)
			};
			var button = All(panel).OfType<ToggleButton>().Single(item => item.Content is "Pick");
			button.Content = "Aufnehmen";
			var alone = new ToggleButton { Content = button.Content, Padding = button.Padding, Margin = button.Margin };
			alone.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			panel.Measure(new Size(width, double.PositiveInfinity));
			panel.Arrange(new Rect(0, 0, width, panel.DesiredSize.Height));
			panel.UpdateLayout();

			Assert.True(button.ActualWidth >= alone.DesiredSize.Width - 12.5, $"{button.ActualWidth} of {alone.DesiredSize.Width - 12} at {width}");
			var hex = All(panel).OfType<TextBox>().Single(box => box.Text.StartsWith('#'));
			Rect Place(FrameworkElement element) => element.TransformToAncestor(panel).TransformBounds(new Rect(element.RenderSize));
			var shared = Rect.Intersect(Place(button), Place(hex));
			Assert.True(shared.IsEmpty || shared.Width * shared.Height == 0, $"{Place(button)} over {Place(hex)} at {width}");
			Assert.True(Place(hex).Right <= width + 0.5, $"{Place(hex)} at {width}");
		}
	}

	static IEnumerable<DependencyObject> All(DependencyObject element)
		=> LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>().SelectMany(child => All(child).Prepend(child));
}
