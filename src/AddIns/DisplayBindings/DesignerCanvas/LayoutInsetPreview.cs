#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>The margins or the Canvas position shown while an element is dragged, before the host has measured the result.</summary>
public static class LayoutInsetPreview
{
	/// <summary>The edges of the container stay where they are, so each distance changes by the way of its edge. The canvas does not know the
	/// alignment: an edge at 0 opposite one that is not counts as not anchored and keeps its 0, as most hosts write only the anchored one.</summary>
	public static DesignerLayoutInsets? At(DesignerLayoutInsets? insets, Rect start, Rect now)
	{
		if (insets == null) return null;
		var (left, right) = Moved(insets.Left, insets.Right, now.Left - start.Left, now.Right - start.Right);
		var (top, bottom) = Moved(insets.Top, insets.Bottom, now.Top - start.Top, now.Bottom - start.Bottom);
		return new DesignerLayoutInsets { Kind = insets.Kind, Left = left, Top = top, Right = right, Bottom = bottom };
	}

	/// <summary>The rectangle that the margins of <paramref name="element"/> are measured in: its parent, or the cells of a Grid
	/// that it is in. null when the marks are no margins.</summary>
	public static Rect? Container(DesignerElementNode? parent, Rect element, DesignerLayoutInsets? insets)
	{
		if (parent == null || insets is not { Kind: "Margin" }) return null;
		var (x, width) = Cells(parent.GridTracks?.ColumnTracks, parent.X, parent.Width, element.Left - insets.Left, element.Right + insets.Right);
		var (y, height) = Cells(parent.GridTracks?.RowTracks, parent.Y, parent.Height, element.Top - insets.Top, element.Bottom + insets.Bottom);
		return new Rect(x, y, width, height);
	}

	static (double Start, double Size) Cells(IReadOnlyList<DesignerGridTrackInfo>? tracks, double start, double size, double near, double far)
	{
		if (tracks == null || tracks.Count == 0) return (start, System.Math.Max(0, size));
		var first = tracks.LastOrDefault(track => start + track.Offset <= near + 0.5) ?? tracks[0];
		var last = tracks.FirstOrDefault(track => start + track.Offset + track.Size >= far - 0.5) ?? tracks[tracks.Count - 1];
		return (start + first.Offset, System.Math.Max(0, last.Offset + last.Size - first.Offset));
	}

	static (double Near, double Far) Moved(double near, double far, double nearWay, double farWay)
		=> (near == 0 && far != 0 ? 0 : near + nearWay, far == 0 ? 0 : far - farWay);
}
