#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.SharpDevelop;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;
using static ICSharpCode.GitAddIn.Workbench.Views.Menus;

namespace ICSharpCode.GitAddIn.Workbench.Views;

// The menus of commits, branches, tags, stash entries and files, and the buttons.
partial class WorkbenchView
{
    void CommitMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A badge without a menu of its own belongs to its row, which need not be the selected one.
        var container = e.OriginalSource is DependencyObject element ? ItemsControl.ContainerFromElement(commitList, element) as ListViewItem : null;
        var row = (container?.Content ?? commitList.SelectedItem) as CommitRow;
        var items = e.OriginalSource is FrameworkElement { DataContext: RefBadge { Ref: { } reference } } ? RefMenu(reference)
            : row != null ? RowMenu(row) : [];
        Fill(commitList.ContextMenu, items, e);
    }

    void CommitDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (e.OriginalSource as FrameworkElement)?.DataContext is not RefBadge badge)
            return;
        // On the remote part too it is the local branch that one wants.
        if ((badge.Local ?? badge.Ref) is { IsCurrent: false } reference)
            session.Guard(() => session.CheckoutAsync(reference));
    }

    internal List<Control> RowMenu(CommitRow row)
    {
        if (row.IsUncommitted)
            return [
                Item(L("Changes"), () => ChangesToolWindow.Show(true), "Commit"),
                Item(L("StageAll"), () => session.StageAsync(session.Changes(ChangeArea.Unstaged)), "AddNoColor"),
                Item(L("Stash") + "…", session.StashAsync, "Stash"),
                Item(L("DiscardAll") + "…", () => session.DiscardAsync(session.Changes(ChangeArea.Unstaged)), "UndoNoColor"),
            ];
        var commit = row.Commit;
        if (row.Stash is { } stash)
            return [
                Item(L("StashApply"), () => session.ApplyStashAsync(stash, false)),
                Item(L("StashPop"), () => session.ApplyStashAsync(stash, true)),
                Item(L("StashDrop") + "…", () => session.DropStashAsync(stash), "Delete"),
                new Separator(),
                CopyItem(L("CopyHash"), commit.Hash),
            ];

        // A badge is a small target, so the menus of the branches and tags are here too.
        var items = row.Refs.Select(reference => (Control)Submenu(reference.Name, RefMenu(reference))).ToList();
        if (items.Count > 0)
            items.Add(new Separator());
        items.AddRange([
            Item(L("CreateBranch") + "…", () => session.CreateBranchAsync(commit), "NewBranch"),
            Item(L("CreateTag") + "…", () => session.CreateTagAsync(commit)),
            Item(L("CheckOutCommit") + "…", () => session.CheckoutAsync(row)),
            new Separator(),
            Item(L("CherryPick") + "…", () => session.CherryPickAsync(row), "PickBranch"),
            Item(L("Revert") + "…", () => session.RevertAsync(row), "UndoNoColor"),
            new Separator(),
        ]);
        if (!row.IsHead)
            items.AddRange([
                Item(L("MergeInto") + "…", () => session.MergeAsync(row.ShortHash, commit.Hash), "Merge"),
                Item(L("RebaseOnto") + "…", () => session.RebaseAsync(row.ShortHash, commit.Hash), "Rebase"),
            ]);
        items.AddRange([
            Item(L("ResetTo") + "…", () => session.ResetAsync(row)),
            new Separator(),
            CopyItem(L("CopyHash"), commit.Hash),
            CopyItem(L("CopySubject"), commit.Subject),
        ]);
        return items;
    }

    internal List<Control> RefMenu(GitRef reference)
    {
        var items = new List<Control>();
        if (!reference.IsCurrent) {
            items.Add(Item(L("CheckOut") + (reference.Kind == RefKind.LocalBranch ? "" : "…"), () => session.CheckoutAsync(reference)));
            items.Add(Item(L("MergeInto") + "…", () => session.MergeAsync(reference.Name, reference.FullName), "Merge"));
            if (reference.Kind != RefKind.Tag)
                items.Add(Item(L("RebaseOnto") + "…", () => session.RebaseAsync(reference.Name, reference.FullName), "Rebase"));
        }
        switch (reference.Kind) {
            case RefKind.LocalBranch:
                items.Add(Item(L("Push") + "…", () => session.PushAsync(reference), "Push"));
                items.Add(Item(L("Rename") + "…", () => session.RenameAsync(reference), "Rename"));
                if (!reference.IsCurrent)
                    items.Add(Item(L("Delete") + "…", () => session.DeleteBranchAsync(reference), "Delete"));
                break;
            case RefKind.RemoteBranch:
                items.Add(Item(L("DeleteOn", GitRepository.SplitRemoteBranch(reference.Name, session.Snapshot!.Remotes)?.Remote ?? L("Remote")) + "…", () => session.DeleteRemoteBranchAsync(reference), "Delete"));
                break;
            default:
                items.Add(Item(L("Push") + "…", () => session.PushTagAsync(reference), "Push"));
                items.Add(Item(L("Delete") + "…", () => session.DeleteTagAsync(reference), "Delete"));
                foreach (string remote in session.RemotesWith(reference))
                    items.Add(Item(L("DeleteOn", remote) + "…", () => session.DeleteRemoteTagAsync(reference, remote), "Delete"));
                break;
        }
        items.Add(new Separator());
        items.Add(CopyItem(L("CopyName"), reference.Name));
        return items;
    }

    // The buttons beside the title of the selected commit

    void ForSelected(Func<CommitRow, Task> run)
    {
        if (commitList.SelectedItem is CommitRow { IsUncommitted: false } row)
            session.Guard(() => run(row));
    }

    void CopyHashClick(object sender, RoutedEventArgs e) => ForSelected(row => {
        SD.Clipboard.SetText(row.Commit.Hash);
        return Task.CompletedTask;
    });

    void BranchHereClick(object sender, RoutedEventArgs e) => ForSelected(row => session.CreateBranchAsync(row.Commit));

    void CherryPickClick(object sender, RoutedEventArgs e) => ForSelected(session.CherryPickAsync);

    void RevertClick(object sender, RoutedEventArgs e) => ForSelected(session.RevertAsync);

    void NewBranchClick(object sender, RoutedEventArgs e)
    {
        if (rows.FirstOrDefault(row => row.IsHead) is { } head)
            session.Guard(() => session.CreateBranchAsync(head.Commit));
    }

    void FetchClick(object sender, RoutedEventArgs e) => session.Guard(session.FetchAsync);

    void PullClick(object sender, RoutedEventArgs e) => session.Guard(session.PullAsync);

    void PushClick(object sender, RoutedEventArgs e) => session.Guard(session.PushAsync);

    void StashClick(object sender, RoutedEventArgs e) => session.Guard(session.StashAsync);

    void ChangesClick(object sender, RoutedEventArgs e) => ChangesToolWindow.Show(true);

    // Files

    void FileMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var selected = fileList.SelectedItems.Cast<FileRow>().Select(row => row.Change).ToList();
        Fill(fileList.ContextMenu, selected.Count == 1 ? FileMenu(selected[0]) : [], e);
    }

    List<Control> FileMenu(FileChange file)
    {
        var items = new List<Control> {
            Item(L("ShowChanges"), () => ShowDiffAsync(file), "CompareFiles"),
            Item(L("OpenFile"), () => session.OpenFile(file), "OpenFile"),
        };
        // A deleted file is only in the commit before.
        string? hash = file.Kind == ChangeKind.Deleted ? filesFrom : filesTo;
        if (file.Area == ChangeArea.Committed && hash != null)
            items.Add(Item(L("ShowFileAt", CommitRow.Short(hash)), async () =>
                TextViewContent.Show(System.IO.Path.GetFileName(file.Path) + " (" + CommitRow.Short(hash) + ")", await session.Repository!.GetFileAsync(hash, file.Path), file.Path)));
        items.Add(CopyItem(L("CopyPath"), file.Path));
        return items;
    }
}
