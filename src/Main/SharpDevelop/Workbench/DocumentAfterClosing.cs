using System.Collections.Generic;
using System.Linq;

using AvalonDock;
using AvalonDock.Layout;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// AvalonDock goes on to another tab of the same group when a document closes. After the last tab of a group, or of a window of its own, nothing is
/// active, and the commands for the active document would be off although other documents are open.
/// </summary>
static class DocumentAfterClosing
{
    /// <summary>Goes to the document that was used last, unless a document or a pad is active.</summary>
    public static void Activate(DockingManager manager)
    {
        if (manager.ActiveContent != null)
            return;
        if (Opened(manager).FirstOrDefault() is { } last)
            last.IsActive = true;
    }

    /// <summary>The document in front that was used last. The commands go to it while a pad is active.</summary>
    public static object InFront(DockingManager manager) => Opened(manager).OrderByDescending(document => document.IsSelected).FirstOrDefault()?.Content;

    static IEnumerable<LayoutDocument> Opened(DockingManager manager)
        => manager.Layout.Descendents().OfType<LayoutDocument>().Where(document => document.Content != null && document.IsEnabled)
            .OrderByDescending(document => document.LastActivationTimeStamp.GetValueOrDefault());
}
