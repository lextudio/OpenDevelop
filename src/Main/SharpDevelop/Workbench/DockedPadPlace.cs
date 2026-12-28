using System.Linq;
using AvalonDock;
using AvalonDock.Layout;
using ICSharpCode.ILSpy.ViewModels;

namespace ICSharpCode.SharpDevelop.Workbench;

static class DockedPadPlace
{
    /// <summary>
    /// Whether the group a pad was hidden from is still in the layout. When it is not, AvalonDock would show the pad in the first group it
    /// finds, which is the one on the left.
    /// </summary>
    public static bool Remembers(LayoutRoot layout, ILayoutContainer previous) => previous is ILayoutGroup && previous.Root == layout;

    /// <summary>Docks a pad that is hidden, floating or in no place yet at its side: in the group that is there, else in a new one.</summary>
    public static void Dock(DockingManager dockingManager, LayoutAnchorable anchorable, PreferredDockSide side)
    {
        var layout = dockingManager.Layout;
        // AddToLayout takes only a pad without a place. A floating pad that is docked again without a pane to go back to (it was the only
        // one there) comes here from its window, and AddToLayout would find the emptied window again.
        if (anchorable.Parent is ILayoutContainer parent) {
            var hidden = anchorable.IsHidden;
            parent.RemoveChild(anchorable);
            if (!hidden)
                layout.CollectGarbage();
        }
        var strategy = ToShowStrategy(side);
        // Nor into the window of another floating pad, which AddToLayout counts as a pane of the right side.
        if (!layout.Descendents().OfType<LayoutAnchorablePane>().Any(p => !p.IsHostedInFloatingWindow && ToShowStrategy(p.GetSide()) == strategy))
            strategy |= AnchorableShowStrategy.Most;
        anchorable.AddToLayout(dockingManager, strategy);
    }

    /// <summary>Shows a pad in front of those that share its place, and leaves the focus where it is.</summary>
    public static void BringForward(DockingManager dockingManager, LayoutAnchorable anchorable)
    {
        var active = dockingManager.ActiveContent;
        if (anchorable.IsHidden)
            anchorable.Show();
        anchorable.IsSelected = true;
        if (!ReferenceEquals(dockingManager.ActiveContent, active))
            dockingManager.ActiveContent = active;
    }

    static AnchorableShowStrategy ToShowStrategy(AnchorSide side) => side switch {
        AnchorSide.Left => AnchorableShowStrategy.Left,
        AnchorSide.Right => AnchorableShowStrategy.Right,
        AnchorSide.Top => AnchorableShowStrategy.Top,
        _ => AnchorableShowStrategy.Bottom,
    };

    static AnchorableShowStrategy ToShowStrategy(PreferredDockSide side) => side switch {
        PreferredDockSide.Left => AnchorableShowStrategy.Left,
        PreferredDockSide.Right => AnchorableShowStrategy.Right,
        PreferredDockSide.Top => AnchorableShowStrategy.Top,
        PreferredDockSide.Bottom => AnchorableShowStrategy.Bottom,
        _ => AnchorableShowStrategy.Most,
    };
}
