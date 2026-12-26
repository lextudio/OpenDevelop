using System.Windows;
using System.Windows.Controls;
using AvalonDock.Layout;

namespace ICSharpCode.SharpDevelop.Workbench;

static class DockedPadSize
{
    /// <summary>
    /// Gives the group a pad was docked in the size the pad asks for. A group that shows other pads already has the size the user knows, and keeps it.
    /// </summary>
    public static void Set(LayoutAnchorable anchorable, double size)
    {
        if (anchorable.Parent is not LayoutAnchorablePane { ChildrenCount: 1 } pane)
            return;
        if (IsInVerticallyStackedPanel(pane))
            pane.DockHeight = new GridLength(size);
        else
            pane.DockWidth = new GridLength(size);
    }

    static bool IsInVerticallyStackedPanel(LayoutAnchorablePane pane)
    {
        // The pane's docking axis is the orientation of the first LayoutPanel ancestor: a
        // top/bottom strip is a vertically-stacked panel (its panes' height is the sized axis),
        // a left/right side is horizontally-stacked (width).
        ILayoutContainer parent = pane.Parent;
        while (parent != null) {
            if (parent is LayoutPanel panel)
                return panel.Orientation == Orientation.Vertical;
            parent = parent.Parent;
        }
        return false;
    }
}
