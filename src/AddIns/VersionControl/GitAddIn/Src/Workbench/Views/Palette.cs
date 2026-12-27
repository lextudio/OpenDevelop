#nullable enable
using System.Linq;
using System.Windows.Media;
using ICSharpCode.GitAddIn.Repositories;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>Colors that have a meaning of their own; they are readable on the light and on the dark theme.</summary>
static class Palette
{
    static readonly Brush[] lanes = [
        Make(0x1F, 0x8F, 0xE0), Make(0xE0, 0x4F, 0x5F), Make(0x2E, 0xA0, 0x4F), Make(0xD9, 0x82, 0x1B),
        Make(0x96, 0x5F, 0xD4), Make(0x12, 0xA3, 0xA3), Make(0xD0, 0x4F, 0xAE), Make(0x8F, 0x8A, 0x1E),
    ];

    public static Brush Uncommitted { get; } = Make(0x8A, 0x8A, 0x8A);

    public static Brush AddedLine { get; } = Make(0x2E, 0xA0, 0x4F, 0x38);
    public static Brush RemovedLine { get; } = Make(0xE0, 0x4F, 0x5F, 0x38);
    /// <summary>Where only the other side has a line.</summary>
    public static Brush MissingLine { get; } = Make(0x80, 0x80, 0x80, 0x28);

    /// <summary>The two sides of a merge; neither is the old one.</summary>
    public static Brush LeftSide { get; } = Make(0x1F, 0x8F, 0xE0, 0x38);
    public static Brush RightSide { get; } = Make(0xD9, 0x82, 0x1B, 0x38);

    public static Brush Lane(int color) => lanes[color % lanes.Length];

    // Frozen and shared: the graph draws them for each line of each row that scrolls into view.
    static readonly Pen[] lanePens = [.. lanes.Select(brush => MakePen(brush))];
    public static Pen UncommittedPen { get; } = MakePen(Uncommitted);
    public static Pen DashedPen { get; } = MakePen(Uncommitted, new DashStyle([1.5, 1.5], 0));
    public static Pen LanePen(int color) => lanePens[color % lanePens.Length];

    public static Brush Change(ChangeKind kind) => kind switch {
        ChangeKind.Added or ChangeKind.Untracked or ChangeKind.Copied => lanes[2],
        ChangeKind.Deleted or ChangeKind.Conflicted => lanes[1],
        ChangeKind.Renamed => lanes[0],
        _ => lanes[3],
    };

    static Pen MakePen(Brush brush, DashStyle? dashes = null)
    {
        var pen = new Pen(brush, 2);
        if (dashes != null)
            pen.DashStyle = dashes;
        pen.Freeze();
        return pen;
    }

    static Brush Make(byte r, byte g, byte b, byte a = 0xFF)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}
