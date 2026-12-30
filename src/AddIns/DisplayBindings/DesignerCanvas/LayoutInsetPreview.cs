#nullable enable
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

	static (double Near, double Far) Moved(double near, double far, double nearWay, double farWay)
		=> (near == 0 && far != 0 ? 0 : near + nearWay, far == 0 ? 0 : far - farWay);
}
