#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.Core.Presentation;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.SharpDevelop;
using static ICSharpCode.GitAddIn.Repositories.Texts;
using static ICSharpCode.GitAddIn.Workbench.Views.Menus;

namespace ICSharpCode.GitAddIn.Workbench.Views;

/// <summary>The content of the Git Changes window: the commit message, and what is staged and not staged of the session's repository.</summary>
public partial class ChangesView : UserControl
{
    static ChangesView? instance;

    readonly RepositorySession session = RepositorySession.Current;
    string? shownRoot;
    bool updating;

    /// <summary>The window is made once and then only hidden.</summary>
    public static ChangesView Instance => instance ??= new ChangesView();

    public static bool IsShown => instance is { IsVisible: true };

    ChangesView()
    {
        InitializeComponent();
        bars.Host = this;
        session.RepositoryChanged += ShowRepository;
        session.Loaded += ShowChanges;
        session.StateChanged += ShowState;
        // These texts are not bound, as they have numbers and names in them.
        SD.ResourceService.LanguageChanged += (_, _) => SD.MainThread.InvokeAsyncAndForget(() => {
            ShowChanges();
            ShowState();
        });
        session.Attach(this);
        ShowRepository();
        ShowChanges();
        ShowState();
    }

    void ShowRepository()
    {
        updating = true;
        repositoryBox.ItemsSource = session.Repositories;
        repositoryBox.SelectedItem = session.Repositories.FirstOrDefault(item => item.Path == session.Repository?.Root);
        repositoryBox.Visibility = session.Repositories.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        updating = false;
        if (shownRoot == session.Repository?.Root)
            return;
        shownRoot = session.Repository?.Root;
        // It was meant for the other one.
        messageBox.Text = "";
        amendBox.IsChecked = false;
        ShowChanges();
    }

    void ShowChanges()
    {
        Fill(stagedList, stagedTitle, "StagedCount", ChangeArea.Staged);
        Fill(unstagedList, unstagedTitle, "NotStagedCount", ChangeArea.Unstaged);
        var tree = session.Snapshot?.WorkingTree;
        branchText.Text = tree == null ? session.Repository?.Name ?? "" : tree.Branch ?? L("DetachedAt", CommitRow.Short(tree.Head ?? ""));
    }

    /// <summary>Keeps the selection, because each click on Stage gives new lists.</summary>
    void Fill(ListBox list, TextBlock title, string name, ChangeArea area)
    {
        var selected = list.SelectedItems.Cast<FileRow>().Select(row => row.Change.Path).ToHashSet();
        var files = session.Changes(area).Select(change => new FileRow(change)).ToList();
        list.ItemsSource = files;
        foreach (var file in files.Where(file => selected.Contains(file.Change.Path)))
            list.SelectedItems.Add(file);
        title.Text = L(name, files.Count);
    }

    void ShowState()
    {
        bool ready = session.Snapshot != null && session.Busy == null;
        repositoryBox.IsEnabled = session.Busy == null;
        RemoteButtons.Update(fetchButton, pullButton, pullCount, pushButton, pushCount, stashButton);
        stageAllButton.IsEnabled = discardAllButton.IsEnabled = ready && unstagedList.Items.Count > 0;
        unstageAllButton.IsEnabled = ready && stagedList.Items.Count > 0;
        busyText.Text = session.Busy ?? (session.Snapshot == null ? session.Notice : session.Done ?? "");
        // With another repository still shown, the bar with the problem has the button.
        createButton.Visibility = session.Busy == null && session.Snapshot == null && session.FolderWithoutRepository != null ? Visibility.Visible : Visibility.Collapsed;
        busyPanel.Visibility = busyText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        cancelButton.Visibility = session.Busy != null ? Visibility.Visible : Visibility.Collapsed;
        EnableCommit();
    }

    void RepositoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updating && repositoryBox.SelectedItem is RepositoryItem item)
            session.Open(item);
    }

    // The tool bar

    void FetchClick(object sender, RoutedEventArgs e) => session.Guard(session.FetchAsync);

    void PullClick(object sender, RoutedEventArgs e) => session.Guard(session.PullAsync);

    void PushClick(object sender, RoutedEventArgs e) => session.Guard(session.PushAsync);

    void StashClick(object sender, RoutedEventArgs e) => session.Guard(session.StashAsync);

    void RefreshClick(object sender, RoutedEventArgs e) => session.RefreshAll();

    void GraphClick(object sender, RoutedEventArgs e) => WorkbenchViewContent.Show(null);

    void CreateRepositoryClick(object sender, RoutedEventArgs e) => session.Guard(session.CreateRepositoryAsync);

    void CancelClick(object sender, RoutedEventArgs e) => session.Cancel();

    // The commit

    void MessageChanged(object sender, TextChangedEventArgs e)
    {
        messageHint.Visibility = messageBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EnableCommit();
    }

    void MessageKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control)
            return;
        e.Handled = true;
        if (commitButton.IsEnabled)
            session.Guard(CommitAsync);
    }

    void EnableCommit() => commitButton.IsEnabled = session.Busy == null && session.Snapshot is { } shown && messageBox.Text.Trim().Length > 0
        && (amendBox.IsChecked == true || shown.Pending != PendingOperation.None || stagedList.Items.Count > 0);

    void AmendClick(object sender, RoutedEventArgs e)
    {
        EnableCommit();
        if (amendBox.IsChecked == true && messageBox.Text.Trim().Length == 0 && session.Repository is { } repository)
            session.Guard(async () => messageBox.Text = await repository.GetLastMessageAsync());
    }

    void CommitClick(object sender, RoutedEventArgs e) => session.Guard(CommitAsync);

    async Task CommitAsync()
    {
        if (await session.CommitAsync(messageBox.Text, amendBox.IsChecked == true)) {
            messageBox.Text = "";
            amendBox.IsChecked = false;
        }
    }

    // The files

    void StageAllClick(object sender, RoutedEventArgs e) => session.Guard(() => session.StageAsync(session.Changes(ChangeArea.Unstaged)));

    void UnstageAllClick(object sender, RoutedEventArgs e) => session.Guard(() => session.UnstageAsync(session.Changes(ChangeArea.Staged)));

    void DiscardAllClick(object sender, RoutedEventArgs e) => session.Guard(() => session.DiscardAsync(session.Changes(ChangeArea.Unstaged)));

    static List<FileChange> FileOf(object button) => ((FrameworkElement)button).DataContext is FileRow row ? [row.Change] : [];

    void StageFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.StageAsync(FileOf(sender)));

    void UnstageFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.UnstageAsync(FileOf(sender)));

    void DiscardFileClick(object sender, RoutedEventArgs e) => session.Guard(() => session.DiscardAsync(FileOf(sender)));

    void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Not for two clicks on a button of the row.
        if (e.OriginalSource is FrameworkElement { DataContext: FileRow row } source && WpfTreeNavigation.TryFindParent<Button>(source) == null)
            session.Guard(() => session.ShowWorkingDiffAsync(row.Change));
    }

    void FileKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ((ListBox)sender).SelectedItem is FileRow row) {
            e.Handled = true;
            session.Guard(() => session.ShowWorkingDiffAsync(row.Change));
        }
    }

    void FileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var list = (ListBox)sender;
        Menus.Fill(list.ContextMenu, FileMenu(list.SelectedItems.Cast<FileRow>().Select(row => row.Change).ToList()), e);
    }

    List<Control> FileMenu(List<FileChange> selected)
    {
        if (selected.Count == 0)
            return [];
        var items = new List<Control>();
        if (selected.Count == 1) {
            var file = selected[0];
            items.AddRange([
                file.Kind == ChangeKind.Conflicted ? Item(L("Merge") + "…", () => session.ShowWorkingDiffAsync(file), "Merge") : Item(L("ShowChanges"), () => session.ShowWorkingDiffAsync(file), "CompareFiles"),
                Item(L("OpenFile"), () => session.OpenFile(file), "OpenFile"),
                CopyItem(L("CopyPath"), file.Path),
                new Separator(),
            ]);
        }
        if (selected[0].Area == ChangeArea.Staged) {
            items.Add(Item(L("Unstage"), () => session.UnstageAsync(selected), "RemoveNoColor"));
        } else {
            if (selected.Any(change => change.Kind == ChangeKind.Conflicted))
                items.Add(Item(L("UseOneSide") + "…", () => session.ChooseSideAsync(selected)));
            items.Add(Item(L("Stage"), () => session.StageAsync(selected), "AddNoColor"));
            if (selected.Any(change => change.Kind != ChangeKind.Conflicted))
                items.Add(Item(L("Discard") + "…", () => session.DiscardAsync(selected), "UndoNoColor"));
        }
        return items;
    }

    // For the DevFlow actions

    internal object Describe() => new {
        success = session.Snapshot != null,
        visible = IsVisible,
        repository = session.Repository?.Root,
        busy = session.Busy != null,
        branch = branchText.Text,
        message = messageBox.Text,
        canCommit = commitButton.IsEnabled,
        pending = session.Snapshot?.Pending.ToString(),
        problem = session.Problem,
        text = busyText.Text,
        folderWithoutRepository = session.FolderWithoutRepository,
        canFetch = fetchButton.IsEnabled,
        staged = stagedList.Items.Cast<FileRow>().Select(row => row.Letter + " " + row.Path).ToArray(),
        unstaged = unstagedList.Items.Cast<FileRow>().Select(row => row.Letter + " " + row.Path).ToArray(),
    };

    internal void Commit(string message)
    {
        messageBox.Text = message;
        session.Guard(async () => {
            await session.StageAsync(session.Changes(ChangeArea.Unstaged));
            await CommitAsync();
        });
    }
}
