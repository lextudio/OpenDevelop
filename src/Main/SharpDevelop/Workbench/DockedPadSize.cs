using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AvalonDock.Layout;

namespace ICSharpCode.SharpDevelop.Workbench;

static class DockedPadSize
{
    /// <summary>The height of a group at the bottom that has none of its own.</summary>
    const double BottomHeight = 188;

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

    /// <summary>
    /// Gives the groups at the bottom that a layout has at the least height, where only their tabs show, a height again. 6.0.0 saved
    /// such layouts: the first pad of the group, by its translated title, asked for no height.
    /// </summary>
    public static void RepairFlatGroups(LayoutRoot layout)
    {
        foreach (var group in layout.Descendents().OfType<LayoutPanel>().Where(panel => panel.Orientation == Orientation.Vertical)
            .SelectMany(panel => panel.Children).ToList()) {
            if (group is LayoutAnchorablePane pane)
                RepairFlat(pane);
            else if (group is LayoutAnchorablePaneGroup panes)
                RepairFlat(panes);
        }
    }

    static void RepairFlat<T>(LayoutPositionableGroup<T> group) where T : class, ILayoutElement
    {
        if (group.DockHeight.IsAbsolute && group.DockHeight.Value <= group.DockMinHeight)
            group.DockHeight = new GridLength(BottomHeight);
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
