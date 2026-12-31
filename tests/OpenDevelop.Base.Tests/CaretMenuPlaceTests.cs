using System.Windows;
using System.Windows.Controls.Primitives;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Shift+F10 in the editor opens the menu below the caret, and inside the visible text when the caret is not in view.</summary>
public sealed class CaretMenuPlaceTests
{
	/// <summary>A text of 200 long lines in a view of 400 x 200, without the theme that would put the view into the text area.</summary>
	static TextArea Editor()
	{
		var area = new TextArea {
			Document = new TextDocument(string.Join("\n", Enumerable.Range(1, 200).Select(line => "line " + line + new string('x', 300)))),
		};
		IScrollInfo scroll = area.TextView;
		scroll.CanHorizontallyScroll = scroll.CanVerticallyScroll = true;
		Layout(area);
		return area;
	}

	static void Layout(TextArea area)
	{
		area.TextView.Measure(new Size(400, 200));
		area.TextView.Arrange(new Rect(0, 0, 400, 200));
	}

	[UIFact]
	public void TheCaretInView_IsThePlace()
	{
		var area = Editor();
		area.Caret.Position = new TextViewPosition(3, 5);

		Rect place = CaretMenuPlace.Of(area);

		Assert.Equal(area.Caret.CalculateCaretRectangle(), place);
		Assert.True(place.Left > 0 && place.Top > 0 && place.Height > 0);
	}

	[UITheory]
	[InlineData(3, 1, 100, 0)] // above
	[InlineData(180, 1, 0, 0)] // below
	[InlineData(3, 250, 0, 0)] // right
	[InlineData(3, 1, 0, 500)] // left
	public void TheCaretScrolledOut_GivesAPlaceInTheView(int line, int column, int firstLine, double left)
	{
		var area = Editor();
		var view = area.TextView;
		area.Caret.Position = new TextViewPosition(line, column);
		IScrollInfo scroll = view;
		scroll.SetVerticalOffset(firstLine * view.DefaultLineHeight);
		scroll.SetHorizontalOffset(left);
		Layout(area);
		Assert.Equal(firstLine * view.DefaultLineHeight, view.VerticalOffset, 0.01);
		Assert.Equal(left, view.HorizontalOffset, 0.01);
		var visible = new Rect(0, 0, 400, 200);
		Rect caret = area.Caret.CalculateCaretRectangle();
		caret.Offset(-view.ScrollOffset);
		Assert.False(visible.Contains(caret));

		Assert.True(visible.Contains(CaretMenuPlace.Of(area)));
	}
}
