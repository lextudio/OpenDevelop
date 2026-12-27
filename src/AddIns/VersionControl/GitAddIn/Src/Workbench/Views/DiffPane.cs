#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop;
using ICSharpCode.GitAddIn.Repositories;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>
/// One side of a file's changes. It has a line for each row of the diff, empty where only the other side has one, so the same
/// line number is the same row on both sides.
/// </summary>
sealed class DiffPane : TextEditor
{
    readonly bool isOld;
    readonly RowNumberMargin numbers;
    IReadOnlyList<DiffRow> rows = [];
    Func<int, Brush>? brushOfRow;

    static DiffPane() => DefaultStyleKeyProperty.OverrideMetadata(typeof(DiffPane), new FrameworkPropertyMetadata(typeof(TextEditor)));

    public DiffPane(bool isOld)
    {
        this.isOld = isOld;
        IsReadOnly = true;
        ShowLineNumbers = false;
        Prepare(this);
        // Always, so that both sides have the same height.
        HorizontalScrollBarVisibility = ScrollBarVisibility.Visible;
        VerticalScrollBarVisibility = isOld ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        TextArea.TextView.BackgroundRenderers.Add(new RowBackground(this));
        numbers = new RowNumberMargin(this);
        numbers.SetResourceReference(TextBlock.ForegroundProperty, "MutedForeground");
        TextArea.LeftMargins.Add(numbers);
        // The empty lines are not in the file.
        CommandManager.AddPreviewExecutedHandler(this, (_, e) => {
            if (e.Command != ApplicationCommands.Copy || SelectionLength == 0)
                return;
            e.Handled = true;
            Clipboard.SetText(TextOfSelection());
        });
    }

    /// <summary>The font and the colors of the IDE's editor.</summary>
    public static void Prepare(TextEditor editor)
    {
        var options = SD.EditorControlService.GlobalOptions;
        editor.FontFamily = new FontFamily(options.FontFamily);
        editor.FontSize = options.FontSize;
        editor.SetResourceReference(BackgroundProperty, SystemColors.WindowBrushKey);
        editor.SetResourceReference(ForegroundProperty, SystemColors.WindowTextBrushKey);
    }

    /// <summary>Colors the changed rows otherwise than as removed and added.</summary>
    public void SetColors(Func<int, Brush> brushes)
    {
        brushOfRow = brushes;
        TextArea.TextView.InvalidateLayer(KnownLayer.Background);
    }

    public void Show(IReadOnlyList<DiffRow> newRows, string path)
    {
        rows = newRows;
        Text = string.Join("\n", rows.Select(row => TextOf(LineOf(row))));
        numbers.InvalidateMeasure();
        numbers.InvalidateVisual();
        SD.EditorControlService.ApplySyntaxHighlighting(this, Path.GetExtension(path));
    }

    DiffLine? LineOf(DiffRow row) => isOld ? row.Old : row.New;

    static string TextOf(DiffLine? line) => line == null ? "" : line.Text.EndsWith('\r') ? line.Text[..^1] : line.Text;

    /// <summary>Those with a part of the selection; without a selection none.</summary>
    public IEnumerable<int> SelectedRows()
    {
        if (SelectionLength == 0)
            return [];
        var last = Document.GetLineByOffset(SelectionStart + SelectionLength);
        // Up to the start of a line does not mean that line.
        int end = last.Offset == SelectionStart + SelectionLength ? last.LineNumber - 1 : last.LineNumber;
        int start = Document.GetLineByOffset(SelectionStart).LineNumber;
        return Enumerable.Range(start - 1, end - start + 1);
    }

    string TextOfSelection()
    {
        var text = new StringBuilder();
        int end = SelectionStart + SelectionLength;
        for (var line = Document.GetLineByOffset(SelectionStart); line != null && line.Offset <= end; line = line.NextLine) {
            if (line.LineNumber > rows.Count || LineOf(rows[line.LineNumber - 1]) == null)
                continue;
            int from = Math.Max(line.Offset, SelectionStart), to = Math.Min(line.EndOffset, end);
            text.Append(Document.GetText(from, to - from));
            if (end > line.EndOffset)
                text.Append(Environment.NewLine);
        }
        return text.ToString();
    }

    /// <summary>The row at the top, and how far it is scrolled out.</summary>
    public (int Row, double Hidden) Top
    {
        get {
            var view = TextArea.TextView;
            var line = view.GetDocumentLineByVisualTop(view.VerticalOffset);
            return (line.LineNumber - 1, view.VerticalOffset - view.GetVisualTopByDocumentLine(line.LineNumber));
        }
        set {
            if (value.Row < Document.LineCount)
                ScrollToVerticalOffset(TextArea.TextView.GetVisualTopByDocumentLine(value.Row + 1) + value.Hidden);
        }
    }

    sealed class RowBackground(DiffPane pane) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView view, DrawingContext drawing)
        {
            if (!view.VisualLinesValid)
                return;
            foreach (var visual in view.VisualLines) {
                int i = visual.FirstDocumentLine.LineNumber - 1;
                if (i >= pane.rows.Count || !pane.rows[i].IsChanged)
                    continue;
                var row = pane.rows[i];
                var line = pane.LineOf(row);
                var brush = line == null ? Palette.MissingLine : pane.brushOfRow != null ? pane.brushOfRow(i) : pane.isOld ? Palette.RemovedLine : Palette.AddedLine;
                drawing.DrawRectangle(brush, null, new Rect(0, visual.VisualTop - view.VerticalOffset, view.ActualWidth, visual.Height));
                if (row.Old == null || row.New == null)
                    continue;
                // What differs inside of the line, unless that is all of it.
                var (start, oldEnd, newEnd) = FileDiff.FindDifference(TextOf(row.Old), TextOf(row.New));
                int end = pane.isOld ? oldEnd : newEnd;
                if (end <= start || start == 0 && end == TextOf(line).Length)
                    continue;
                var segment = new TextSegment { StartOffset = visual.FirstDocumentLine.Offset + start, Length = end - start };
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(view, segment))
                    drawing.DrawRectangle(brush, null, rect);
            }
        }
    }

    /// <summary>The numbers of the lines in the file, which the empty lines do not have.</summary>
    sealed class RowNumberMargin(DiffPane pane) : AbstractMargin
    {
        FormattedText Format(string text) => new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(pane.FontFamily, pane.FontStyle, pane.FontWeight, pane.FontStretch), pane.FontSize, (Brush)GetValue(TextBlock.ForegroundProperty), VisualTreeHelper.GetDpi(this).PixelsPerDip);

        protected override Size MeasureOverride(Size availableSize) => new(Format(new string('9', Math.Max(3, pane.rows.Count.ToString().Length))).Width + 14, 0);

        protected override void OnTextViewChanged(TextView oldTextView, TextView newTextView)
        {
            if (oldTextView != null)
                oldTextView.VisualLinesChanged -= VisualLinesChanged;
            base.OnTextViewChanged(oldTextView, newTextView);
            if (newTextView != null)
                newTextView.VisualLinesChanged += VisualLinesChanged;
        }

        void VisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext drawing)
        {
            if (TextView is not { VisualLinesValid: true } view)
                return;
            foreach (var visual in view.VisualLines) {
                int i = visual.FirstDocumentLine.LineNumber - 1;
                if (i >= pane.rows.Count || pane.LineOf(pane.rows[i]) is not { } line)
                    continue;
                var text = Format(line.Number.ToString(CultureInfo.CurrentCulture));
                drawing.DrawText(text, new Point(RenderSize.Width - 8 - text.Width, visual.VisualTop + (visual.Height - text.Height) / 2 - view.VerticalOffset));
            }
        }
    }
}
