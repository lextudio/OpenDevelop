using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

/// <summary>
/// The font list tells monospaced fonts apart by measuring them, which loads each font for the life of the process. All
/// fonts of a Mac together took gigabytes each time an options page with the list was opened.
/// </summary>
public class FontSelectorTests
{
	[Xunit.UIFactAttribute]
	public void ClosedList_MeasuresAtMostTheChosenFont()
	{
		int before = FontSelector.MeasuredFontCount;
		var selector = new FontSelector { SelectedFontFamily = Fonts.SystemFontFamilies.First(), SelectedFontSize = 12 };
		Assert.Equal(before, FontSelector.MeasuredFontCount);
		selector.Measure(new Size(400, 200));
		selector.Arrange(new Rect(0, 0, 400, 200));
		selector.UpdateLayout();
		Assert.InRange(FontSelector.MeasuredFontCount - before, 0, 1);

		// The open list creates, and so measures, the fonts scrolled into view only.
		ComboBox list = Assert.IsType<Grid>(selector.Content).Children.OfType<ComboBox>().First();
		Assert.Equal(Fonts.SystemFontFamilies.Count, list.Items.Count);
		Assert.Equal(typeof(VirtualizingStackPanel), list.ItemsPanel.VisualTree.Type);
		Assert.True(VirtualizingPanel.GetIsVirtualizing(list));
		Assert.True(ScrollViewer.GetCanContentScroll(list));
	}
}
