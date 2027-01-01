using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ICSharpCode.AvalonEdit.AddIn.XmlDoc;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The size of the editor's tool tip with a document.</summary>
public sealed class DocumentBorderTests
{
	const string Sentence = "Writes the text representation of the given object and a line end to the standard output. ";

	static (Size Tip, double TextWidth, Visibility ScrollBar) Measure(params string[] paragraphs)
	{
		var document = new FlowDocument { FontSize = 13 };
		double textWidth = 0;
		foreach (string text in paragraphs) {
			var paragraph = new Paragraph(new Run(text)) { Margin = new Thickness(0, 0, 0, 6), TextAlignment = TextAlignment.Left };
			document.Blocks.Add(paragraph);
			var line = new TextBlock { Text = text, FontSize = 13, FontFamily = document.FontFamily };
			line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			textWidth = Math.Max(textWidth, line.DesiredSize.Width);
		}
		var viewer = new FlowDocumentScrollViewer { Document = document, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
		var border = new DocumentBorder { BorderThickness = new Thickness(1), MaxHeight = 400, Child = viewer };
		border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
		border.Arrange(new Rect(border.DesiredSize));
		border.UpdateLayout();
		viewer.ApplyTemplate();
		var scroll = (ScrollViewer)viewer.Template.FindName("PART_ContentHost", viewer);
		return (border.DesiredSize, textWidth, scroll.ComputedVerticalScrollBarVisibility);
	}

	[UIFact]
	public void OneShortLine_IsAsWideAsItsText()
	{
		var (tip, text, bar) = Measure("class System.Console");
		Assert.InRange(tip.Width, text, text + 60);
		Assert.Equal(Visibility.Collapsed, bar);
	}

	[UIFact]
	public void TheLongestLine_IsNotWrapped()
	{
		var one = Measure("int count");
		var (tip, text, _) = Measure("int count", "The number of the entries in the list.");
		Assert.InRange(tip.Width, text, text + 60);
		Assert.InRange(tip.Height, one.Tip.Height + 1, one.Tip.Height * 2.2);
	}

	[UIFact]
	public void LongText_Wraps()
	{
		var (tip, _, bar) = Measure(Sentence + Sentence + Sentence);
		Assert.InRange(tip.Width, 300, 502);
		Assert.Equal(Visibility.Collapsed, bar);
	}

	[UIFact]
	public void TextThatIsTooHigh_Scrolls()
	{
		var (tip, _, bar) = Measure([.. Enumerable.Repeat(Sentence, 40)]);
		Assert.Equal(502, tip.Width, 1);
		Assert.Equal(400, tip.Height, 1);
		Assert.Equal(Visibility.Visible, bar);
	}
}
