using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

/// <summary>The margin marks beside an element follow it while it is dragged.</summary>
public class LayoutInsetPreviewTests
{
	static readonly Rect Start = new(200, 20, 80, 30);

	static (double, double, double, double) At(double left, double top, double right, double bottom, Rect now)
	{
		var insets = new DesignerLayoutInsets { Kind = "Margin", Left = left, Top = top, Right = right, Bottom = bottom };
		var shown = LayoutInsetPreview.At(insets, Start, now)!;
		Assert.Equal("Margin", shown.Kind);
		Assert.Equal((left, top, right, bottom), (insets.Left, insets.Top, insets.Right, insets.Bottom));
		return (shown.Left, shown.Top, shown.Right, shown.Bottom);
	}

	[Fact]
	public void Move_ChangesTheAnchoredEdges()
	{
		var now = new Rect(215, 15, 80, 30);
		Assert.Equal((215, 15, 0, 0), At(200, 20, 0, 0, now));
		Assert.Equal((0, 0, 45, 75), At(0, 0, 60, 70, now));
		Assert.Equal((215, 15, 45, 75), At(200, 20, 60, 70, now));
		Assert.Equal((15, -5, 0, 0), At(0, 0, 0, 0, now));
	}

	[Fact]
	public void Resize_ChangesOnlyTheEdgeThatMoves()
	{
		Assert.Equal((200, 20, 50, 70), At(200, 20, 60, 70, new Rect(200, 20, 90, 30)));
		Assert.Equal((190, 20, 60, 70), At(200, 20, 60, 70, new Rect(190, 20, 90, 30)));
	}

	[Fact]
	public void WithoutMarks_NoneAppear() => Assert.Null(LayoutInsetPreview.At(null, Start, Start));

	static readonly DesignerLayoutInsets Margins = new() { Kind = "Margin", Left = 10, Top = 5 };

	[Fact]
	public void Container_IsTheParent()
	{
		var parent = new DesignerElementNode { X = 100, Y = 50, Width = 300, Height = 200 };
		Assert.Equal(new Rect(100, 50, 300, 200), LayoutInsetPreview.Container(parent, new Rect(110, 55, 80, 30), Margins));
		Assert.Null(LayoutInsetPreview.Container(null, Start, Margins));
		Assert.Null(LayoutInsetPreview.Container(parent, Start, new DesignerLayoutInsets { Kind = "CanvasPosition" }));
	}

	[Fact]
	public void Container_IsTheCellsOfAGrid()
	{
		var grid = new DesignerElementNode {
			X = 100, Y = 50, Width = 300, Height = 200,
			GridTracks = new DesignerGridGuides {
				ColumnTracks = { new() { Offset = 0, Size = 100 }, new() { Offset = 100, Size = 200 } },
				RowTracks = { new() { Offset = 0, Size = 80 }, new() { Offset = 80, Size = 120 } }
			}
		};
		// The second cell of the second row.
		Assert.Equal(new Rect(200, 130, 200, 120), LayoutInsetPreview.Container(grid, new Rect(210, 135, 80, 30), Margins));
		// Over both columns.
		Assert.Equal(new Rect(100, 50, 300, 80), LayoutInsetPreview.Container(grid, new Rect(110, 55, 280, 30), Margins));
	}
}
