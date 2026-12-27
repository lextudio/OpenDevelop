#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;
using static ICSharpCode.GitAddIn.Workbench.Views.Menus;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>
/// The changes of a file side by side. Those of the index and the working tree can be staged, unstaged and discarded by the
/// block, with the buttons between the sides, or by the line, with the menu; and they follow the file.
/// </summary>
public partial class DiffView : UserControl, IDisposable
{
    readonly RepositorySession session = RepositorySession.Current;
    readonly DiffPanes panes;
    DiffSource? source;
    FileDiff? diff;
    string text = "";
    CancellationTokenSource? loading;

    public DiffView()
    {
        InitializeComponent();
        bars.Host = this;
        panes = new DiffPanes(oldHost, newHost);
        foreach (var pane in new[] { oldPane, newPane }) {
            pane.ContextMenu = new ContextMenu();
            pane.ContextMenuOpening += MenuOpening;
        }
        newPane.TextArea.TextView.VisualLinesChanged += (_, _) => PlaceBlockTools();
        session.Refreshed += Reload;
        session.StateChanged += ShowState;
        session.Attach(this);
    }

    DiffPane oldPane => panes.Old;
    DiffPane newPane => panes.New;

    public void Dispose()
    {
        session.Refreshed -= Reload;
        session.StateChanged -= ShowState;
        session.Detach(this);
        bars.Dispose();
        loading?.Cancel();
    }

    bool IsChangeable => source is { IsWorking: true } && session.Repository == source.Repository && diff != null;

    bool IsStaged => source!.File.Area == ChangeArea.Staged;

    internal void Show(DiffSource newSource, string newText)
    {
        loading?.Cancel();
        source = newSource;
        oldTitle.Text = newSource.OldTitle;
        newTitle.Text = newSource.NewTitle;
        ShowText(newText);
        // When the lines have their places.
        Dispatcher.InvokeAsync(() => {
            if (source == newSource && diff != null)
                GoTo(0);
        }, DispatcherPriority.ContextIdle);
    }

    void ShowText(string newText)
    {
        text = newText;
        diff = FileDiff.Parse(newText);
        var rows = diff?.Rows ?? [];
        oldPane.Show(rows, source!.File.OldPath ?? source.File.Path);
        newPane.Show(rows, source.File.Path);
        messagePanel.Visibility = diff == null ? Visibility.Visible : Visibility.Collapsed;
        messageText.Text = newText.Length == 0 ? source.IsWorking
                ? IsStaged ? L("DiffNothingStaged") : L("DiffNoChanges")
                : L("DiffNoText")
            : string.Join("\n", newText.Split('\n').Where(line => !line.StartsWith("diff --git ", StringComparison.Ordinal) && !line.StartsWith("index ", StringComparison.Ordinal))).Trim();
        int count = diff?.BlockCount ?? 0;
        countText.Text = (count == 0 ? "" : L("DiffCount", count))
            + (diff is { CanBeSplit: false } && source.IsWorking ? ", " + L("DiffWholeOnly") : "");
        ShowState();
    }

    /// <summary>A change of the index or the working tree is read again; what is in a commit stays as it is.</summary>
    void Reload() => session.Guard(async () => {
        if (source is not { IsWorking: true } shown || session.Repository != shown.Repository)
            return;
        loading?.Cancel();
        var reading = loading = new CancellationTokenSource();
        // It may have become another kind of change, like a new file that is partly staged.
        var file = session.Changes(shown.File.Area).FirstOrDefault(change => change.Path == shown.File.Path);
        string newText = file == null || file.Kind == ChangeKind.Conflicted ? "" : await (shown with { File = file }).ReadAsync(reading.Token);
        if (reading.IsCancellationRequested || source != shown)
            return;
        if (file != null)
            source = shown with { File = file };
        if (newText == text)
            return;
        // The user stays where they are.
        var top = newPane.Top;
        ShowText(newText);
        panes.Leader = newPane;
        await Dispatcher.InvokeAsync(() => newPane.Top = top, DispatcherPriority.Loaded);
    });

    void ShowState()
    {
        bool isReady = IsChangeable && session.Busy == null;
        previousButton.IsEnabled = nextButton.IsEnabled = diff != null;
        bool isWorking = source is { IsWorking: true };
        fileSeparator.Visibility = Shown(isWorking);
        stageButton.Visibility = discardButton.Visibility = Shown(isWorking && !IsStaged);
        unstageButton.Visibility = Shown(isWorking && IsStaged);
        // Also a file without lines, like a picture.
        stageButton.IsEnabled = unstageButton.IsEnabled = discardButton.IsEnabled = isWorking && text.Length > 0 && session.Repository == source!.Repository && session.Busy == null;
        blockTools.Visibility = Shown(IsChangeable && diff!.CanBeSplit);
        blockTools.IsEnabled = isReady;
        PlaceBlockTools();
    }

    static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    // Scrolling

    int FirstRowOf(int block) => diff!.Rows.TakeWhile(row => row.Block != block).Count();

    void GoTo(int block)
    {
        if (diff == null || block < 0 || block >= diff.BlockCount)
            return;
        panes.GoTo(FirstRowOf(block));
    }

    void GoToNeighbor(bool next)
    {
        if (diff == null)
            return;
        int row = panes.Leader.TextArea.Caret.Line - 1;
        var starts = Enumerable.Range(0, diff.BlockCount).Select(block => (Block: block, Row: FirstRowOf(block))).ToList();
        var found = next ? starts.Where(start => start.Row > row).Select(start => start.Block).DefaultIfEmpty(-1).First()
            : starts.Where(start => start.Row < row).Select(start => start.Block).DefaultIfEmpty(-1).Last();
        GoTo(found);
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

    // Blocks and lines

    /// <summary>Puts the buttons beside the blocks that can be seen.</summary>
    void PlaceBlockTools()
    {
        blockTools.Children.Clear();
        var view = newPane.TextArea.TextView;
        if (blockTools.Visibility != Visibility.Visible || diff == null || !view.VisualLinesValid)
            return;
        foreach (var lines in view.VisualLines.Where(line => line.FirstDocumentLine.LineNumber <= diff.Rows.Count)
            .GroupBy(line => diff.Rows[line.FirstDocumentLine.LineNumber - 1].Block).Where(group => group.Key >= 0)) {
            int block = lines.Key;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Width = blockTools.Width };
            if (IsStaged) {
                panel.Children.Add(BlockButton("RemoveNoColor", L("UnstageBlock"), block, PartialChange.Unstage));
            } else {
                panel.Children.Add(BlockButton("AddNoColor", L("StageBlock"), block, PartialChange.Stage));
                panel.Children.Add(BlockButton("UndoNoColor", L("DiscardBlock") + "…", block, PartialChange.Discard));
            }
            Canvas.SetTop(panel, Math.Max(0, lines.First().VisualTop - view.VerticalOffset - 1));
            blockTools.Children.Add(panel);
        }
    }

    Button BlockButton(string icon, string toolTip, int block, PartialChange change)
    {
        var button = new Button {
            Style = (Style)FindResource("IconButton"), ToolTip = toolTip, Padding = new Thickness(2),
            Content = new Image { Source = PresentationResourceService.GetImageSource("KnownMonikers." + icon), Style = (Style)FindResource("Icon") },
        };
        button.Click += (_, _) => Apply(RowsOf(block), change);
        return button;
    }

    HashSet<int> RowsOf(int block) => Enumerable.Range(0, diff!.Rows.Count).Where(i => diff.Rows[i].Block == block).ToHashSet();

    bool Apply(HashSet<int> chosen, PartialChange change)
    {
        if (!IsChangeable || !diff!.CanBeSplit)
            return false;
        chosen.RemoveWhere(i => i < 0 || i >= diff.Rows.Count || !diff.Rows[i].IsChanged);
        if (diff.MakePatch(chosen, change) is not { } patch)
            return false;
        var file = source!.File;
        // All of a file that is new or gone is more than its lines.
        bool isWhole = chosen.Count == diff.Rows.Count(row => row.IsChanged) && file.Kind is not (ChangeKind.Modified or ChangeKind.Renamed);
        session.Guard(() => !isWhole ? session.ApplyAsync(file, patch, change) : change switch {
            PartialChange.Stage => session.StageAsync([file]),
            PartialChange.Unstage => session.UnstageAsync([file]),
            _ => session.DiscardAsync([file]),
        });
        return true;
    }

    void MenuOpening(object sender, ContextMenuEventArgs e)
    {
        var pane = (DiffPane)sender;
        var items = new List<Control>();
        if (diff != null && IsChangeable && diff.CanBeSplit && session.Busy == null) {
            var lines = pane.SelectedRows().Where(i => i < diff.Rows.Count && diff.Rows[i].IsChanged).ToHashSet();
            int block = pane.GetPositionFromPoint(Mouse.GetPosition(pane)) is { } position && position.Line <= diff.Rows.Count ? diff.Rows[position.Line - 1].Block : -1;
            foreach (var (what, rows) in new[] { ("Lines", lines), ("Block", block >= 0 ? RowsOf(block) : []) }) {
                if (rows.Count == 0)
                    continue;
                if (IsStaged) {
                    items.Add(Item(L("Unstage" + what), () => Run(rows, PartialChange.Unstage), "RemoveNoColor"));
                } else {
                    items.Add(Item(L("Stage" + what), () => Run(rows, PartialChange.Stage), "AddNoColor"));
                    items.Add(Item(L("Discard" + what) + "…", () => Run(rows, PartialChange.Discard), "UndoNoColor"));
                }
            }
            if (items.Count > 0)
                items.Add(new Separator());
        }
        var copy = new MenuItem { Header = L("Copy"), IsEnabled = pane.SelectionLength > 0 };
        copy.Click += (_, _) => ApplicationCommands.Copy.Execute(null, pane.TextArea);
        items.Add(copy);
        Fill(pane.ContextMenu, items, e);

        Task Run(HashSet<int> rows, PartialChange change)
        {
            Apply(rows, change);
            return Task.CompletedTask;
        }
    }

    // The file

    void StageFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.StageAsync([source!.File]));

    void UnstageFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.UnstageAsync([source!.File]));

    void DiscardFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.DiscardAsync([source!.File]));

    void OpenFileClick(object sender, RoutedEventArgs e) => RepositorySession.OpenFile(source!.Repository, source.File);

    // For the DevFlow actions

    internal object Describe() => new {
        success = source != null,
        title = source?.Title,
        message = messagePanel.Visibility == Visibility.Visible ? messageText.Text : "",
        blocks = diff?.BlockCount ?? 0,
        canBeSplit = IsChangeable && diff!.CanBeSplit,
        busy = session.Busy != null,
        problem = session.Problem,
        tools = blockTools.Children.OfType<StackPanel>().Select(panel => string.Join(", ", panel.Children.OfType<Button>().Select(button => (string)button.ToolTip))).ToArray(),
        rows = (diff?.Rows ?? []).Select(row => (row.IsChanged ? row.Block + ": " : "") + (row.Old?.Text ?? "∅") + (row.IsChanged ? " → " + (row.New?.Text ?? "∅") : "")).ToArray(),
    };

    internal bool ApplyRows(IEnumerable<int> rows) => Apply(rows.ToHashSet(), source is { IsWorking: true } && IsStaged ? PartialChange.Unstage : PartialChange.Stage);
}
