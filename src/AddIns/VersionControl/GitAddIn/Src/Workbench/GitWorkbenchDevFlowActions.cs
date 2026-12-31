#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using ICSharpCode.GitAddIn.Repositories;
using ICSharpCode.GitAddIn.Workbench.Views;

namespace ICSharpCode.GitAddIn.Workbench;

/// <summary>The od.git-workbench.* actions that the integration tests drive. They come on a request thread; the view belongs to the main one.</summary>
public static class GitWorkbenchDevFlowActions
{
    static Task<string> OnViewAsync(Func<WorkbenchView, object> action) => SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(
        WorkbenchViewContent.Current is { } content ? action(content.View) : new { success = false, error = "The Git Workbench is not open." }));

    [DevFlowAction("od.git-workbench.open", Description = "Show the repository of a file or folder in the Git Workbench (empty: of the solution)")]
    public static Task<string> OpenAsync(string path) => SD.MainThread.InvokeAsync(() => {
        WorkbenchViewContent.Show(string.IsNullOrEmpty(path) ? null : path);
        return JsonSerializer.Serialize(new { success = true });
    });

    [DevFlowAction("od.git-workbench.state", Description = "The repository, rows, details and files the Git Workbench shows")]
    public static Task<string> StateAsync() => OnViewAsync(view => view.Describe());

    [DevFlowAction("od.git-workbench.select", Description = "Select commits by their hashes, separated by spaces (empty: the uncommitted changes)")]
    public static Task<string> SelectAsync(string hashes) => OnViewAsync(view => new { success = view.SelectCommits(hashes.Split(' ')) });

    [DevFlowAction("od.git-workbench.show-diff", Description = "Open the changes of a file listed for the selected commit; od.git-workbench.diff gives them")]
    public static Task<string> ShowDiffAsync(string path) => OnViewAsync(view => new { success = view.ShowDiff(path) });

    [DevFlowAction("od.git-workbench.diff", Description = "What the tab with a file's changes shows: the rows of both sides, the block of each, and what can be done with a block")]
    public static Task<string> DiffAsync() => OnDiffAsync(view => view.Describe());

    [DevFlowAction("od.git-workbench.diff-apply", Description = "Stage or unstage rows of the shown changes, by their indexes separated by spaces")]
    public static Task<string> DiffApplyAsync(string rows) => OnDiffAsync(view => new { success = view.ApplyRows(rows.Split(' ').Select(int.Parse)) });

    static Task<string> OnDiffAsync(Func<DiffView, object> action) => SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(
        DiffViewContent.Current is { } content ? action(content.View) : new { success = false, error = "No changes are shown." }));

    [DevFlowAction("od.git-workbench.merge", Description = "What the tab that merges a file shows; with a path, that file in conflict is opened first")]
    public static async Task<string> MergeAsync(string path = "")
    {
        if (path.Length > 0) {
            await await SD.MainThread.InvokeAsync(() => {
                var session = RepositorySession.Current;
                return session.Changes(ChangeArea.Unstaged).FirstOrDefault(change => change.Path == path) is { } file ? session.ShowWorkingDiffAsync(file) : Task.CompletedTask;
            });
        }
        return await OnMergeAsync(view => view.Describe());
    }

    [DevFlowAction("od.git-workbench.merge-choose", Description = "Resolve a conflict of the shown file, by its index, with Left, Right or Both")]
    public static Task<string> MergeChooseAsync(int index, string choice) => OnMergeAsync(view => new { success = view.Choose(index, Enum.Parse<MergeChoice>(choice)) });

    [DevFlowAction("od.git-workbench.merge-finish", Description = "Mark the shown file as resolved")]
    public static Task<string> MergeFinishAsync() => OnMergeAsync(view => new { success = view.Finish() });

    static Task<string> OnMergeAsync(Func<MergeView, object> action) => SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(
        MergeViewContent.Current is { } content ? action(content.View) : new { success = false, error = "No file is being merged." }));

    [DevFlowAction("od.git-workbench.changes", Description = "What the Git Changes window shows; it is opened if need be")]
    public static Task<string> ChangesAsync() => OnChangesAsync(view => view.Describe());

    [DevFlowAction("od.git-workbench.commit", Description = "Stage all changes and commit them, in the Git Changes window")]
    public static Task<string> CommitAsync(string message) => OnChangesAsync(view => {
        view.Commit(message);
        return new { success = true };
    });

    [DevFlowAction("od.git-workbench.create-repository", Description = "Make a repository in the folder of the open solution, as the button of the Git Changes window does")]
    public static Task<string> CreateRepositoryAsync() => OnChangesAsync(_ => {
        var session = RepositorySession.Current;
        bool possible = session.FolderWithoutRepository != null;
        session.Guard(session.CreateRepositoryAsync);
        return new { success = possible };
    });

    static async Task<string> OnChangesAsync(Func<ChangesView, object> action)
    {
        await await SD.MainThread.InvokeAsync(() => ChangesToolWindow.ShowAsync(false));
        return await SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(action(ChangesView.Instance)));
    }

    [DevFlowAction("od.git-workbench.menu", Description = "The context menu of a commit, with the submenus of its branches as Name/Item; with click, that entry is chosen")]
    public static Task<string> MenuAsync(string hash, string click = "") => OnViewAsync(view => {
        var row = view.commitList.Items.Cast<CommitRow>().FirstOrDefault(row => row.Commit.Hash == hash);
        if (row == null)
            return new { success = false, error = "No such commit is shown." };
        var items = Flatten(view.RowMenu(row), "").ToList();
        var chosen = items.FirstOrDefault(item => item.Name == click).Item;
        if (click.Length > 0 && chosen == null)
            return new { success = false, error = "No such entry." };
        // Later: it may ask in a modal window.
        if (chosen != null)
            _ = view.Dispatcher.InvokeAsync(() => chosen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, chosen)));
        return new { success = true, items = items.Select(item => item.Name).ToArray() };
    });

    static IEnumerable<(string Name, MenuItem Item)> Flatten(IEnumerable<Control> controls, string prefix)
    {
        foreach (var item in controls.OfType<MenuItem>()) {
            string name = prefix + ((string)item.Header).Replace("__", "_");
            yield return (name, item);
            foreach (var child in Flatten(item.Items.OfType<Control>(), name + "/"))
                yield return child;
        }
    }
}
