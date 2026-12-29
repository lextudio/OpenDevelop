#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <param name="Rows">The two sides, compared with each other.</param>
sealed record MergeSource(GitRepository Repository, FileConflict Conflict, ConflictNames Names, IReadOnlyList<DiffRow> Rows);

/// <summary>
/// Merges a file: the two sides at the top, and the file of the working tree below, in which git put markers around each conflict.
/// The markers stay in the text until a conflict is resolved, with the buttons beside it or by typing. So the text always
/// is all there is to save, and nothing gets lost with a half-merged file.
/// </summary>
public partial class MergeView : UserControl, IDisposable
{
    readonly RepositorySession session = RepositorySession.Current;
    readonly DiffPanes panes;
    readonly TextEditor result = new() { ShowLineNumbers = true };
    MergeSource? source;
    List<MarkedConflict> conflicts = [];
    List<(int Row, int Count)> places = [];
    bool isLoading;

    public MergeView()
    {
        InitializeComponent();
        bars.Host = this;
        panes = new DiffPanes(leftHost, rightHost);
        panes.Old.SetColors(row => IsInConflict(row) ? Palette.LeftSide : Palette.MissingLine);
        panes.New.SetColors(row => IsInConflict(row) ? Palette.RightSide : Palette.MissingLine);
        DiffPane.Prepare(result);
        resultHost.Child = result;
        result.TextArea.TextView.BackgroundRenderers.Add(new ConflictBackground(this));
        result.TextArea.TextView.VisualLinesChanged += (_, _) => PlaceTools();
        result.TextChanged += (_, _) => {
            FindConflicts();
            if (!isLoading)
                Edited?.Invoke();
        };
        session.Refreshed += ShowState;
        session.StateChanged += ShowState;
        session.Attach(this);
    }

    public void Dispose()
    {
        session.Refreshed -= ShowState;
        session.StateChanged -= ShowState;
        session.Detach(this);
        bars.Dispose();
    }

    /// <summary>The user changed the text.</summary>
    internal event Action? Edited;

    /// <summary>The user is done with the file.</summary>
    internal event Action? Resolved;

    internal MergeSource? Source => source;

    internal string Text => result.Text;

    internal ICSharpCode.AvalonEdit.Document.TextDocument Document => result.Document;

    /// <summary>The conflict is the one that git still has, so staging the file resolves it.</summary>
    bool IsWaiting => source != null && session.Repository == source.Repository
        && session.Changes(ChangeArea.Unstaged).Any(change => change.Kind == ChangeKind.Conflicted && change.Path == source.Conflict.Path);

    internal void Show(MergeSource newSource)
    {
        source = newSource;
        string path = newSource.Conflict.Path;
        leftTitle.Text = L("Left") + ": " + newSource.Names.Left;
        rightTitle.Text = L("Right") + ": " + newSource.Names.Right;
        resultTitle.Text = L("Result") + ": " + path;
        panes.Old.Show(newSource.Rows, path);
        panes.New.Show(newSource.Rows, path);
        ICSharpCode.SharpDevelop.SD.EditorControlService.ApplySyntaxHighlighting(result, Path.GetExtension(path));
        FindConflicts();
        GoToFirst();
    }

    /// <summary>When the lines have their places. The file may be read before the sides or after them.</summary>
    void GoToFirst() => Dispatcher.InvokeAsync(() => GoTo(0), DispatcherPriority.ContextIdle);

    /// <param name="canEdit">False when the text could not be read as it is, so that saving would damage it.</param>
    internal void Load(string text, bool canEdit)
    {
        result.IsReadOnly = !canEdit;
        if (text == result.Text)
            return;
        isLoading = true;
        try {
            if (result.Document.TextLength == 0) {
                result.Text = text;
                GoToFirst();
            } else {
                // A step that Undo takes back, unlike the first one.
                result.Document.Text = text;
            }
        } finally {
            isLoading = false;
        }
    }

    void FindConflicts()
    {
        string text = result.Text;
        conflicts = MarkedConflict.Find(text);
        places = source == null ? [] : MarkedConflict.FindRows(text, conflicts, source.Rows);
        foreach (var editor in new TextEditor[] { panes.Old, panes.New, result })
            editor.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        ShowState();
    }

    bool IsInConflict(int row) => places.Any(place => row >= place.Row && row < place.Row + place.Count);

    void ShowState()
    {
        bool isWaiting = IsWaiting;
        previousButton.IsEnabled = nextButton.IsEnabled = conflicts.Count > 0;
        resolvedButton.IsEnabled = isWaiting && conflicts.Count == 0 && session.Busy == null;
        countText.Text = conflicts.Count > 0 || isWaiting ? L("ConflictsLeft", conflicts.Count) : "";
        PlaceTools();
    }

    // Conflicts

    /// <summary>Puts the buttons beside the conflicts that can be seen.</summary>
    void PlaceTools()
    {
        conflictTools.Children.Clear();
        var view = result.TextArea.TextView;
        if (source == null || result.IsReadOnly || !view.VisualLinesValid)
            return;
        foreach (var lines in view.VisualLines.GroupBy(line => ConflictAt(line.StartOffset)).Where(group => group.Key >= 0)) {
            int index = lines.Key;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Width = conflictTools.Width };
            panel.Children.Add(ChoiceButton(L("Left"), L("Use", source.Names.Left), index, MergeChoice.Left));
            panel.Children.Add(ChoiceButton(L("Right"), L("Use", source.Names.Right), index, MergeChoice.Right));
            panel.Children.Add(ChoiceButton(L("Both"), L("UseBoth", source.Names.Left), index, MergeChoice.Both));
            Canvas.SetTop(panel, Math.Max(0, lines.First().VisualTop - view.VerticalOffset - 1));
            conflictTools.Children.Add(panel);
        }
    }

    Button ChoiceButton(string text, string toolTip, int index, MergeChoice choice)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), Content = new TextBlock { Text = text, FontSize = 11 }, ToolTip = toolTip, Padding = new Thickness(5, 1, 5, 1) };
        button.Click += (_, _) => Choose(index, choice);
        return button;
    }

    int ConflictAt(int offset) => conflicts.FindIndex(conflict => offset >= conflict.Start && offset < conflict.End);

    internal bool Choose(int index, MergeChoice choice)
    {
        if (index < 0 || index >= conflicts.Count || result.IsReadOnly)
            return false;
        var conflict = conflicts[index];
        result.Document.Replace(conflict.Start, conflict.End - conflict.Start, conflict.Resolve(result.Text, choice));
        result.TextArea.Caret.Offset = conflict.Start;
        result.Focus();
        return true;
    }

    void GoTo(int index)
    {
        if (index < 0 || index >= conflicts.Count)
            return;
        var line = result.Document.GetLineByOffset(conflicts[index].Start);
        result.TextArea.Caret.Offset = line.Offset;
        result.ScrollToVerticalOffset(result.TextArea.TextView.GetVisualTopByDocumentLine(Math.Max(1, line.LineNumber - 4)));
        if (places[index].Row >= 0)
            panes.GoTo(places[index].Row);
    }

    /// <summary>After the last conflict comes the first again: one goes round until none is left.</summary>
    void GoToNeighbor(bool next)
    {
        int offset = result.CaretOffset;
        int found = next ? conflicts.FindIndex(conflict => conflict.Start > offset) : conflicts.FindLastIndex(conflict => conflict.Start < offset);
        GoTo(found >= 0 ? found : next ? 0 : conflicts.Count - 1);
    }

    void PreviousClick(object sender, RoutedEventArgs e) => GoToNeighbor(false);

    void NextClick(object sender, RoutedEventArgs e) => GoToNeighbor(true);

    void ViewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers != ModifierKeys.Alt || key is not (Key.Up or Key.Down))
            return;
        e.Handled = true;
        GoToNeighbor(key == Key.Down);
    }

    void ResolvedClick(object sender, RoutedEventArgs e) => Resolved?.Invoke();

    sealed class ConflictBackground(MergeView owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView view, DrawingContext drawing)
        {
            if (!view.VisualLinesValid)
                return;
            foreach (var visual in view.VisualLines) {
                int offset = visual.StartOffset, i = owner.ConflictAt(offset);
                if (i < 0)
                    continue;
                var conflict = owner.conflicts[i];
                // The markers, and the common ancestor if git wrote it, are gray.
                var brush = offset >= conflict.LeftStart && offset < conflict.LeftEnd ? Palette.LeftSide
                    : offset >= conflict.RightStart && offset < conflict.RightEnd ? Palette.RightSide : Palette.MissingLine;
                drawing.DrawRectangle(brush, null, new Rect(0, visual.VisualTop - view.VerticalOffset, view.ActualWidth, visual.Height));
            }
        }
    }

    // For the DevFlow actions

    internal object Describe() => new {
        success = source != null,
        path = source?.Conflict.Path,
        left = leftTitle.Text,
        right = rightTitle.Text,
        text = result.Text,
        conflicts = conflicts.Count,
        rows = places.Select(place => place.Row).ToArray(),
        tools = conflictTools.Children.Count,
        canResolve = resolvedButton.IsEnabled,
        busy = session.Busy != null,
        problem = session.Problem,
    };

    internal bool Finish()
    {
        if (!resolvedButton.IsEnabled)
            return false;
        Resolved?.Invoke();
        return true;
    }
}
