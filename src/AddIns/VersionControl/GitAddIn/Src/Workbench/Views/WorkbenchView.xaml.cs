#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.SharpDevelop;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>
/// The graph of the session's repository with the details of the selected commit below it. The menus and buttons are in
/// WorkbenchView.Menus.cs.
/// </summary>
public partial class WorkbenchView : UserControl, IDisposable
{
    sealed record BranchItem(string Name, string? FullName);

    readonly RepositorySession session = RepositorySession.Current;
    readonly Dictionary<GridViewColumn, double> columnWidths = [];
    List<CommitRow> rows = [];
    // The commits that the listed files are the difference of; the first is null for a commit without a parent.
    string? filesFrom, filesTo;
    string notFound = "";
    string? shownRoot;
    CancellationTokenSource? loadingDetails;
    bool updating;

    public WorkbenchView()
    {
        InitializeComponent();
        bars.Host = this;
        commitList.SizeChanged += (_, _) => FitColumns();
        ShowDetails("", null);
        session.RepositoryChanged += ShowRepository;
        session.Loaded += ShowGraph;
        session.StateChanged += ShowState;
        SD.ResourceService.LanguageChanged += LanguageChanged;
        session.Attach(this);
        ShowRepository();
        // The Git Changes window may have loaded it already.
        if (session.Snapshot != null)
            ShowGraph();
        ShowState();
    }

    public void Dispose()
    {
        session.RepositoryChanged -= ShowRepository;
        session.Loaded -= ShowGraph;
        session.StateChanged -= ShowState;
        SD.ResourceService.LanguageChanged -= LanguageChanged;
        session.Detach(this);
        bars.Dispose();
        loadingDetails?.Cancel();
    }

    // Most texts here have numbers and names in them, so they are not bound.
    void LanguageChanged(object? sender, EventArgs e) => SD.MainThread.InvokeAsyncAndForget(() => {
        notFound = "";
        if (session.Snapshot != null)
            ShowGraph();
        ShowState();
    });

    /// <summary>The description takes the room that the other columns leave. In a narrow window the less important ones make way.</summary>
    void FitColumns()
    {
        double room = commitList.ActualWidth - graphColumn.Width - SystemParameters.VerticalScrollBarWidth - 6;
        bool fits = true;
        foreach (var column in (GridViewColumn[])[dateColumn, authorColumn, hashColumn]) {
            // The user may have changed the width.
            if (column.Width > 0)
                columnWidths[column] = column.Width;
            double width = columnWidths[column];
            fits = fits && room - width >= 220;
            column.Width = fits ? width : 0;
            room -= column.Width;
        }
        descriptionColumn.Width = Math.Max(220, room);
    }

    // The repository

    void ShowRepository()
    {
        updating = true;
        repositoryBox.ItemsSource = session.Repositories;
        repositoryBox.SelectedItem = session.Repositories.FirstOrDefault(item => item.Path == session.Repository?.Root);
        repositoryBox.Visibility = session.Repositories.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        remotesBox.IsChecked = session.Options.ShowRemoteBranches;
        updating = false;
        if (shownRoot == session.Repository?.Root)
            return;
        shownRoot = session.Repository?.Root;
        updating = true;
        branchBox.ItemsSource = null;
        commitList.ItemsSource = rows = [];
        updating = false;
        notFound = "";
        moreButton.Visibility = Visibility.Collapsed;
        loadingDetails?.Cancel();
        ShowDetails("", null);
    }

    void RepositoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && repositoryBox.SelectedItem is RepositoryItem item)
            session.Open(item);
    }

    // The graph

    void ShowGraph()
    {
        var loaded = session.Snapshot!;
        var options = session.Options;
        var tree = loaded.WorkingTree;
        var commits = loaded.Commits.ToList();
        if (tree.Changes.Count > 0 && (options.OnlyRef == null || commits.Any(commit => commit.Hash == tree.Head))) {
            int count = tree.Changes.Select(change => change.Path).Distinct().Count();
            commits.Insert(0, new Commit(GraphLayout.Uncommitted, tree.Head == null ? [] : [tree.Head], "", "", default, L("Uncommitted", count)));
        }
        var refs = loaded.Refs.ToLookup(reference => reference.Commit);
        var stashes = loaded.Stashes.ToDictionary(stash => stash.Hash);
        var remoteTags = session.RemoteTags;
        var graph = GraphLayout.Compute(commits);
        var selected = commitList.SelectedItems.Cast<CommitRow>().Select(row => row.Commit.Hash).ToHashSet();
        rows = commits.Select((commit, i) => new CommitRow(commit, graph[i], refs[commit.Hash].ToList(), remoteTags, stashes.GetValueOrDefault(commit.Hash),
            commit.Hash == tree.Head, tree.IsDetached)).ToList();

        updating = true;
        graphColumn.Width = GraphCell.WidthOf(Math.Clamp(graph.Select(row => row.Width).DefaultIfEmpty(1).Max(), 4, 14));
        FitColumns();
        commitList.ItemsSource = rows;
        foreach (var row in rows.Where(row => selected.Contains(row.Commit.Hash)))
            commitList.SelectedItems.Add(row);
        if (commitList.SelectedItems.Count == 0 && rows.Count > 0)
            commitList.SelectedItem = rows[0];
        string? shownRef = (branchBox.SelectedItem as BranchItem)?.FullName;
        var branches = new List<BranchItem> { new(L("AllBranches"), null) };
        branches.AddRange(loaded.Refs.Where(reference => reference.Kind != RefKind.Tag).Select(reference => new BranchItem(reference.Name, reference.FullName)));
        branchBox.ItemsSource = branches;
        branchBox.SelectedItem = branches.FirstOrDefault(branch => branch.FullName == shownRef) ?? branches[0];
        updating = false;

        moreButton.Visibility = loaded.HasMore ? Visibility.Visible : Visibility.Collapsed;
        session.Guard(ShowSelectedAsync);
    }

    /// <summary>Enables the buttons that can do something now, and tells on Pull and Push what waits for them.</summary>
    void ShowState()
    {
        var tree = session.Snapshot?.WorkingTree;
        bool ready = tree != null && session.Busy == null;
        repositoryBox.IsEnabled = session.Busy == null;
        newBranchButton.IsEnabled = ready && rows.Any(row => row.IsHead);
        commitTools.IsEnabled = ready;
        cancelButton.Visibility = session.Busy == null ? Visibility.Collapsed : Visibility.Visible;
        RemoteButtons.Update(fetchButton, pullButton, pullCount, pushButton, pushCount, stashButton);
        ShowStatus();
    }

    void ShowStatus()
    {
        if (session.Busy != null || session.Snapshot is not { } shown) {
            statusText.Text = session.Busy ?? session.Notice;
            return;
        }
        if (notFound.Length > 0) {
            statusText.Text = notFound;
            return;
        }
        var tree = shown.WorkingTree;
        string name = session.Repository!.Name;
        var parts = new List<string> { tree.Branch == null ? L("StatusDetached", name, CommitRow.Short(tree.Head ?? "")) : L("StatusOn", name, tree.Branch) };
        if (tree.Upstream != null)
            parts.Add(tree is { Ahead: 0, Behind: 0 } ? L("StatusUpToDate", tree.Upstream) : L("StatusAheadBehind", tree.Upstream, tree.Ahead, tree.Behind));
        int count = shown.Commits.Count(commit => shown.Stashes.All(stash => stash.Hash != commit.Hash));
        parts.Add(L(shown.HasMore ? "StatusMore" : "StatusLoaded", count));
        statusText.Text = string.Join("; ", parts);
    }

    void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (updating)
            return;
        session.Options = session.Options with { ShowRemoteBranches = remotesBox.IsChecked == true, OnlyRef = (branchBox.SelectedItem as BranchItem)?.FullName };
        session.Refresh();
    }

    void RefreshClick(object sender, RoutedEventArgs e) => session.RefreshAll();

    void MoreClick(object sender, RoutedEventArgs e)
    {
        session.Options = session.Options with { MaxCount = session.Options.MaxCount + AddInOptions.CommitCount };
        session.Refresh();
    }

    void CancelClick(object sender, RoutedEventArgs e) => session.Cancel();

    // Find

    void FindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) {
            e.Handled = true;
            findBox.Text = "";
            notFound = "";
            ShowStatus();
        }
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        Find(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
    }

    void FindChanged(object sender, TextChangedEventArgs e) => findHint.Visibility = findBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Selects the next loaded commit that matches, starting again at the other end.</summary>
    internal bool Find(int step)
    {
        string text = findBox.Text.Trim();
        if (text.Length == 0 || rows.Count == 0)
            return false;
        int start = Math.Max(commitList.SelectedIndex, step > 0 ? -1 : 0);
        for (int i = 1; i <= rows.Count; i++) {
            var row = rows[((start + step * i) % rows.Count + rows.Count) % rows.Count];
            if (row.Matches(text)) {
                Select(row);
                notFound = "";
                ShowStatus();
                return true;
            }
        }
        notFound = L("NoMatch", text) + (session.Snapshot?.HasMore == true ? " " + L("NoMatchMore") : "");
        ShowStatus();
        return false;
    }

    void Select(CommitRow row)
    {
        commitList.SelectedItem = row;
        commitList.ScrollIntoView(row);
    }

    // Details

    void CommitSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!updating)
            session.Guard(ShowSelectedAsync);
    }

    async Task ShowSelectedAsync()
    {
        loadingDetails?.Cancel();
        var source = loadingDetails = new CancellationTokenSource();
        if (session.Repository is not { } repository || session.Snapshot is not { } shown)
            return;
        // In the order of the list, the newest first.
        var selected = rows.Where(row => commitList.SelectedItems.Contains(row)).ToList();
        if (selected.Count == 1 && selected[0].IsUncommitted) {
            ShowWorkingTree(shown.WorkingTree);
        } else if (selected.Count == 1) {
            var details = await repository.GetDetailsAsync(selected[0].Commit.Hash, source.Token);
            if (!source.IsCancellationRequested)
                ShowCommit(details, selected[0]);
        } else if (selected.Count == 2 && !selected[0].IsUncommitted) {
            string to = selected[0].Commit.Hash, from = selected[1].Commit.Hash;
            var changes = await repository.CompareAsync(from, to, source.Token);
            if (source.IsCancellationRequested)
                return;
            ShowDetails(L("Comparison"), L("From") + ": " + selected[1].ShortHash + ", " + selected[1].Subject + "\n" + L("To") + ": " + selected[0].ShortHash + ", " + selected[0].Subject);
            ShowFiles(from, to, changes);
        } else {
            ShowDetails("", selected.Count == 0 ? null : L("SelectHint"));
        }
    }

    /// <summary>Only to look at: the Git Changes window stages and commits.</summary>
    void ShowWorkingTree(WorkingTree tree)
    {
        ShowDetails(L("Uncommitted", tree.Changes.Select(change => change.Path).Distinct().Count()), L("WorkingTreeText", tree.Changes.Count(change => change.Area == ChangeArea.Staged),
            tree.Changes.Count(change => change.Area == ChangeArea.Unstaged)) + "\n\n" + L("WorkingTreeHint"));
        changesButton.Visibility = Visibility.Visible;
        ShowFiles(null, null, tree.Changes);
    }

    void ShowCommit(CommitDetails details, CommitRow row)
    {
        var commit = details.Commit;
        // The message first; the rest is looked up less often.
        var text = new StringBuilder().AppendLine(details.Message.TrimEnd()).AppendLine();
        text.Append(L("Author")).Append(": ").Append(commit.Author).Append(" <").Append(commit.Email).AppendLine(">");
        text.Append(L("Date")).Append(": ").AppendLine(commit.Date.LocalDateTime.ToString("f"));
        if (details.Committer != commit.Author || details.CommitterEmail != commit.Email)
            text.Append(L("Committer")).Append(": ").Append(details.Committer).Append(" <").Append(details.CommitterEmail).AppendLine(">");
        if (details.CommitDate != commit.Date)
            text.Append(L("CommitDate")).Append(": ").AppendLine(details.CommitDate.LocalDateTime.ToString("f"));
        if (row.Badges.Count > 0)
            text.Append(L("Refs")).Append(": ").AppendLine(string.Join(", ", row.Badges.Select(badge => badge.Description)));
        if (commit.Parents.Count > 0)
            text.Append(L("Parents")).Append(": ").AppendLine(string.Join(", ", commit.Parents.Select(CommitRow.Short)));
        ShowDetails(L(row.Stash == null ? "Commit" : "StashEntry") + " " + row.ShortHash, text.Append(L("Hash")).Append(": ").Append(commit.Hash).ToString());
        // A stash entry has its own menu.
        commitTools.Visibility = row.Stash == null ? Visibility.Visible : Visibility.Collapsed;
        ShowFiles(commit.Parents.FirstOrDefault(), commit.Hash, details.Files);
    }

    void ShowDetails(string title, string? text)
    {
        changesButton.Visibility = Visibility.Collapsed;
        commitTools.Visibility = Visibility.Collapsed;
        detailsTitle.Text = title;
        detailsText.Text = text ?? "";
        ShowFiles(null, null, []);
    }

    void ShowFiles(string? from, string? to, IReadOnlyList<FileChange> changes)
    {
        filesFrom = from;
        filesTo = to;
        fileList.ItemsSource = changes.Select(change => new FileRow(change)).ToList();
        // One that is partly staged is there twice.
        int count = changes.Select(change => change.Path).Distinct().Count();
        filesTitle.Text = count == 0 ? "" : L("ChangedFiles", count);
    }

    void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: FileRow row })
            session.Guard(() => ShowDiffAsync(row.Change));
    }

    void FileKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && fileList.SelectedItem is FileRow row) {
            e.Handled = true;
            session.Guard(() => ShowDiffAsync(row.Change));
        }
    }

    async Task ShowDiffAsync(FileChange file)
    {
        if (file.Area != ChangeArea.Committed)
            await session.ShowWorkingDiffAsync(file);
        else if (session.Repository is { } repository && filesTo is { } to)
            await DiffViewContent.ShowAsync(new DiffSource(repository, file, filesFrom, to));
    }

    // For the DevFlow actions

    internal object Describe() => new {
        success = session.Snapshot != null,
        repository = session.Repository?.Root,
        repositories = session.Repositories.Select(item => item.Name).ToArray(),
        busy = session.Busy != null,
        branch = session.Snapshot?.WorkingTree.Branch,
        pending = session.Snapshot?.Pending.ToString(),
        problem = session.Problem,
        status = statusText.Text,
        details = detailsText.Text,
        hasMore = session.Snapshot?.HasMore,
        selected = (commitList.SelectedItem as CommitRow)?.Commit.Hash,
        files = fileList.Items.Cast<FileRow>().Select(row => row.Letter + " " + row.Path).ToArray(),
        rows = rows.Select(row => new { hash = row.Commit.Hash, subject = row.Subject, column = row.Graph.Column, width = row.Graph.Width, badges = row.Badges.Select(badge => string.Join(" | ", badge.Parts.Select(part => part.Text).Prepend(badge.Text))).ToArray() }).ToArray(),
    };

    internal bool SelectCommits(IEnumerable<string> hashes)
    {
        var wanted = rows.Where(row => hashes.Contains(row.Commit.Hash)).ToList();
        updating = true;
        commitList.SelectedItems.Clear();
        foreach (var row in wanted)
            commitList.SelectedItems.Add(row);
        updating = false;
        if (wanted.Count > 0)
            commitList.ScrollIntoView(wanted[0]);
        session.Guard(ShowSelectedAsync);
        return wanted.Count > 0;
    }

    internal bool ShowDiff(string path)
    {
        var row = fileList.Items.Cast<FileRow>().FirstOrDefault(row => row.Change.Path == path);
        if (row != null)
            session.Guard(() => ShowDiffAsync(row.Change));
        return row != null;
    }
}
