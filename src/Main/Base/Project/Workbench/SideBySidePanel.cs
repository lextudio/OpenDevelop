#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ICSharpCode.SharpDevelop
{
	/// <summary>
	/// Shows its children under each other, and in a wide window the last one in a column at the right of the others. A collapsed last
	/// child leaves the whole width to the others.
	/// </summary>
	public sealed class SideBySidePanel : Panel
	{
		const double WideWidth = 900, MinimumSideWidth = 340, MaximumSideWidth = 440;

		double SideWidth(double width)
		{
			bool isWide = InternalChildren.Count > 1 && InternalChildren[^1].Visibility != Visibility.Collapsed && !double.IsInfinity(width) && width >= WideWidth;
			return isWide ? Math.Clamp(width * 0.36, MinimumSideWidth, MaximumSideWidth) : 0;
		}

		protected override Size MeasureOverride(Size availableSize)
		{
			UIElement[] children = InternalChildren.Cast<UIElement>().ToArray();
			if (children.Length == 0)
				return new Size();
			UIElement last = children[^1];
			double side = SideWidth(availableSize.Width);
			foreach (UIElement child in children)
				child.Measure(new Size(side == 0 ? availableSize.Width : child == last ? side : availableSize.Width - side, double.PositiveInfinity));
			double others = children[..^1].Sum(child => child.DesiredSize.Height);
			return side == 0
				? new Size(children.Max(child => child.DesiredSize.Width), others + last.DesiredSize.Height)
				: new Size(children[..^1].Max(child => child.DesiredSize.Width) + side, Math.Max(others, last.DesiredSize.Height));
		}

		protected override Size ArrangeOverride(Size finalSize)
		{
			double side = SideWidth(finalSize.Width), top = 0;
			for (int i = 0; i < InternalChildren.Count; i++) {
				UIElement child = InternalChildren[i];
				bool isAtTheSide = side > 0 && i == InternalChildren.Count - 1;
				child.Arrange(isAtTheSide
					? new Rect(finalSize.Width - side, 0, side, child.DesiredSize.Height)
					: new Rect(0, top, finalSize.Width - side, child.DesiredSize.Height));
				top += child.DesiredSize.Height;
			}
			return finalSize;
		}
	}
}
