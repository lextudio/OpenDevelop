#nullable enable
using System.Windows.Controls;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>The two sides of a comparison, which scroll together.</summary>
sealed class DiffPanes
{
    public DiffPanes(Border oldHost, Border newHost)
    {
        Leader = New;
        foreach (var (pane, host) in new[] { (Old, oldHost), (New, newHost) }) {
            host.Child = pane;
            pane.PreviewMouseWheel += (_, _) => Leader = pane;
            pane.PreviewMouseDown += (_, _) => Leader = pane;
            pane.PreviewKeyDown += (_, _) => Leader = pane;
            pane.TextArea.TextView.ScrollOffsetChanged += (_, _) => Follow(pane);
        }
    }

    public DiffPane Old { get; } = new(true);
    public DiffPane New { get; } = new(false);

    /// <summary>The side the user scrolls; the other follows.</summary>
    public DiffPane Leader { get; set; }

    void Follow(DiffPane pane)
    {
        if (pane != Leader)
            return;
        var other = pane == Old ? New : Old;
        // By the row, not the distance: a line with other characters may be higher on one side.
        other.Top = pane.Top;
        // The scroll viewer, which TextEditor.HorizontalOffset asks, knows it only later.
        other.ScrollToHorizontalOffset(pane.TextArea.TextView.HorizontalOffset);
    }

    /// <summary>Shows a row on both sides, with some lines above it.</summary>
    public void GoTo(int row)
    {
        Leader = New;
        New.TextArea.Caret.Line = row + 1;
        New.TextArea.Caret.Column = 1;
        New.Top = (System.Math.Max(0, row - 5), 0);
    }
}
