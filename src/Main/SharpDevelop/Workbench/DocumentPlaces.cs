using System.Collections.Generic;
using System.Linq;
using AvalonDock.Layout;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// A layout is about the pads: the documents stay where the user put them when another one is loaded, for example when debugging starts.
/// AvalonDock would import them all into the first group of the main window, in the order they were opened.
/// </summary>
static class DocumentPlaces
{
    /// <summary>
    /// Gives <paramref name="to"/>, before it is shown, the documents of <paramref name="from"/>: the same groups and order in the main window.
    /// The documents are new entries for the same content, because the shown layout must not change on the way out. The windows of their own stay
    /// open, see <see cref="AvalonDock.DockingManager.KeepDocumentWindowsOnLayoutChange"/>.
    /// </summary>
    public static void Copy(LayoutRoot from, LayoutRoot to)
    {
        if (from == null || to.RootPanel.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault() is not { } place)
            return;
        var panes = from.RootPanel.Descendents().OfType<LayoutDocumentPane>().Where(p => Documents(p).Any()).ToList();
        if (panes.Count == 0)
            return;
        // Tab groups side by side are in one group of groups. Without it they have pads between them, and there is no place for that in another layout.
        var group = OutermostGroup(panes[0]);
        if (group != null && panes.All(p => OutermostGroup(p) == group)) {
            var copy = Copy(group);
            copy.DockWidth = place.DockWidth;
            copy.DockHeight = place.DockHeight;
            place.Parent.ReplaceChild(place, copy);
        } else {
            foreach (var pane in panes)
                CopyDocuments(pane, place);
        }
    }

    /// <summary>
    /// A document in a window of its own stays the same entry in the new layout, and still has the tab group of the old one as the place to go
    /// back to. Docked there, it would be in no window at all.
    /// </summary>
    public static void ForgetPlacesOfOtherLayouts(LayoutRoot layout)
    {
        foreach (ILayoutPreviousContainer document in layout.FloatingWindows.SelectMany(window => window.Descendents()).OfType<LayoutDocument>()) {
            if (document.PreviousContainer is { } place && place.Root != layout)
                document.PreviousContainer = null;
        }
    }

    static LayoutDocumentPaneGroup OutermostGroup(ILayoutElement element)
    {
        LayoutDocumentPaneGroup outermost = null;
        for (var parent = element.Parent; parent != null; parent = parent.Parent)
            outermost = parent as LayoutDocumentPaneGroup ?? outermost;
        return outermost;
    }

    /// <returns>null when no document is in it.</returns>
    static LayoutDocumentPaneGroup Copy(LayoutDocumentPaneGroup group)
    {
        var copy = new LayoutDocumentPaneGroup { Orientation = group.Orientation };
        CopySize(group, copy);
        foreach (var child in group.Children) {
            if (child is LayoutDocumentPaneGroup nested) {
                if (Copy(nested) is { } nestedCopy)
                    copy.Children.Add(nestedCopy);
            } else if (child is LayoutDocumentPane pane && Documents(pane).Any()) {
                var paneCopy = new LayoutDocumentPane { ShowHeader = pane.ShowHeader };
                CopySize(pane, paneCopy);
                copy.Children.Add(paneCopy);
                CopyDocuments(pane, paneCopy);
            }
        }
        return copy.Children.Count == 0 ? null : copy;
    }

    static IEnumerable<LayoutDocument> Documents(LayoutDocumentPane pane) => pane.Children.OfType<LayoutDocument>().Where(d => d.Content != null);

    static void CopyDocuments(LayoutDocumentPane from, LayoutDocumentPane to)
    {
        LayoutDocument selected = null;
        foreach (var document in Documents(from)) {
            var copy = new LayoutDocument {
                Content = document.Content,
                Title = document.Title,
                ContentId = document.ContentId,
                LastActivationTimeStamp = document.LastActivationTimeStamp,
                FloatingLeft = document.FloatingLeft,
                FloatingTop = document.FloatingTop,
                FloatingWidth = document.FloatingWidth,
                FloatingHeight = document.FloatingHeight,
                IsMaximized = document.IsMaximized
            };
            to.Children.Add(copy);
            if (document.IsSelected)
                selected = copy;
        }
        if (selected != null)
            selected.IsSelected = true;
    }

    static void CopySize<T>(LayoutPositionableGroup<T> from, LayoutPositionableGroup<T> to) where T : class, ILayoutElement
    {
        to.DockWidth = from.DockWidth;
        to.DockHeight = from.DockHeight;
        to.DockMinWidth = from.DockMinWidth;
        to.DockMinHeight = from.DockMinHeight;
        to.FloatingLeft = from.FloatingLeft;
        to.FloatingTop = from.FloatingTop;
        to.FloatingWidth = from.FloatingWidth;
        to.FloatingHeight = from.FloatingHeight;
        to.IsMaximized = from.IsMaximized;
    }
}
