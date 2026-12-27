#nullable enable
using System.Windows;
using System.Windows.Media;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>Draws one row of the graph. The lines meet those of the rows above and below, so the rows must touch.</summary>
public sealed class GraphCell : FrameworkElement
{
    const double LaneWidth = 14, Inset = 9, Radius = 4;

    public static readonly DependencyProperty RowProperty = DependencyProperty.Register(nameof(Row), typeof(CommitRow), typeof(GraphCell),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>What the dot of HEAD is filled with, to look like a ring.</summary>
    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(nameof(Background), typeof(Brush), typeof(GraphCell),
        new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    public GraphCell() => ClipToBounds = true;

    public CommitRow? Row {
        get => (CommitRow?)GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public Brush Background {
        get => (Brush)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    /// <summary>The width a graph of so many columns needs.</summary>
    public static double WidthOf(int columns) => 2 * Inset + (columns - 1) * LaneWidth;

    static double X(int column) => Inset + column * LaneWidth;

    /// <summary>A cell is as wide as its content asks; the column cuts off the rest.</summary>
    protected override Size MeasureOverride(Size availableSize) => new(Row == null ? 0 : WidthOf(Row.Graph.Width), 0);

    protected override void OnRender(DrawingContext drawing)
    {
        if (Row is not { } row)
            return;
        double middle = ActualHeight / 2;
        foreach (var segment in row.Graph.Segments) {
            var pen = segment.Dashed ? Palette.DashedPen : Palette.LanePen(segment.Color);
            var from = new Point(X(segment.From), segment.Upper ? 0 : middle);
            var to = new Point(X(segment.To), segment.Upper ? middle : ActualHeight);
            if (segment.From == segment.To) {
                drawing.DrawLine(pen, from, to);
                continue;
            }
            // Upright at the edge of the row, level at the dot.
            var bend = segment.Upper ? new Point(from.X, to.Y) : new Point(to.X, from.Y);
            var curve = new StreamGeometry();
            using (var context = curve.Open()) {
                context.BeginFigure(from, false, false);
                context.QuadraticBezierTo(bend, to, true, false);
            }
            curve.Freeze();
            drawing.DrawGeometry(null, pen, curve);
        }

        var center = new Point(X(row.Graph.Column), middle);
        var color = row.IsUncommitted || row.Stash != null ? Palette.Uncommitted : Palette.Lane(row.Graph.Color);
        var outline = row.IsUncommitted || row.Stash != null ? Palette.UncommittedPen : Palette.LanePen(row.Graph.Color);
        if (row.Stash != null)
            drawing.DrawRectangle(Background, outline, new Rect(center.X - Radius, center.Y - Radius, 2 * Radius, 2 * Radius));
        else if (row.IsHead || row.IsUncommitted)
            drawing.DrawEllipse(Background, outline, center, Radius, Radius);
        else
            drawing.DrawEllipse(color, null, center, Radius, Radius);
    }
}
