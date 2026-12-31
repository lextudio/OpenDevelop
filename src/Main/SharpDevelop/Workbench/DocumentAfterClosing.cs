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
        var last = manager.Layout.Descendents().OfType<LayoutDocument>().Where(document => document.Content != null && document.IsEnabled)
            .OrderByDescending(document => document.LastActivationTimeStamp.GetValueOrDefault()).FirstOrDefault();
        if (last != null)
            last.IsActive = true;
    }
}
