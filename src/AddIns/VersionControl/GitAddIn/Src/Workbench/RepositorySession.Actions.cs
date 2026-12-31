#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.GitAddIn.Repositories;
using static ICSharpCode.GitAddIn.Repositories.Texts;
using ICSharpCode.GitAddIn.Workbench.Views;

namespace ICSharpCode.GitAddIn.Workbench;

// What the user can do with the repository, and the questions it asks.
partial class RepositorySession
{
    string CurrentName => Snapshot?.WorkingTree.Branch is { } branch ? "\"" + branch + "\"" : L("CheckedOutCommit");

    // Commits

    public async Task CreateBranchAsync(Commit commit)
    {
        var prompt = new Prompt("CreateBranch", L("CreateBranchQuestion", CommitRow.Short(commit.Hash), commit.Subject));
        var name = prompt.AddText(L("Name"));
        var checkout = prompt.AddCheck(L("CheckItOut"), true);
        if (prompt.Ask())
            await ChangeAsync(L("CreateBranch"), (repo, token) => repo.CreateBranchAsync(name.Text.Trim(), commit.Hash, checkout.IsChecked == true, token));
    }

    public async Task CreateTagAsync(Commit commit)
    {
        var prompt = new Prompt("CreateTag", L("CreateTagQuestion", CommitRow.Short(commit.Hash), commit.Subject));
        var name = prompt.AddText(L("Name"));
        var message = prompt.AddText(L("TagMessage"), isRequired: false, lines: true);
        if (prompt.Ask())
            if (await ChangeAsync(L("CreateTag"), (repo, token) => repo.CreateTagAsync(name.Text.Trim(), commit.Hash, message.Text, token), usesFiles: false))
                AskForTags();
    }

    /// <summary>For a merge commit git must know against which parent its changes are meant.</summary>
    static ComboBox? AddMainline(Prompt prompt, Commit commit)
        => commit.IsMerge ? prompt.AddChoice(L("Mainline"), commit.Parents.Select((parent, i) => L("Parent", i + 1, CommitRow.Short(parent)))) : null;

    public async Task CherryPickAsync(CommitRow row)
    {
        var prompt = new Prompt("CherryPick", L("CherryPickQuestion", row.ShortHash, row.Subject, CurrentName));
        var mainline = AddMainline(prompt, row.Commit);
        var origin = prompt.AddCheck(L("NameOrigin"));
        var noCommit = prompt.AddCheck(L("NoCommit"));
        if (prompt.Ask())
            await ChangeAsync(L("CherryPick"), (repo, token) => repo.CherryPickAsync(row.Commit.Hash, mainline?.SelectedIndex + 1, origin.IsChecked == true, noCommit.IsChecked == true, token));
    }

    public async Task RevertAsync(CommitRow row)
    {
        var prompt = new Prompt("Revert", L("RevertQuestion", row.ShortHash, row.Subject, CurrentName));
        var mainline = AddMainline(prompt, row.Commit);
        if (prompt.Ask())
            await ChangeAsync(L("Revert"), (repo, token) => repo.RevertAsync(row.Commit.Hash, mainline?.SelectedIndex + 1, token));
    }

    public async Task ResetAsync(CommitRow row)
    {
        var prompt = new Prompt("Reset", L("ResetQuestion", row.ShortHash, row.Subject, CurrentName));
        var mode = prompt.AddChoice(L("ResetChanges"), [
            L("ResetSoft"), L("ResetMixed"), L("ResetHard")], 1);
        if (prompt.Ask())
            await ChangeAsync(L("Reset"), (repo, token) => repo.ResetAsync(row.Commit.Hash, (ResetMode)mode.SelectedIndex, token));
    }

    public async Task MergeAsync(string name, string revision)
    {
        var prompt = new Prompt("Merge", L("MergeQuestion", name, CurrentName));
        var how = prompt.AddChoice(L("How"), [L("MergeFastForward"), L("MergeCommit"), L("MergeSquash")]);
        if (prompt.Ask())
            await ChangeAsync(L("Merge"), (repo, token) => repo.MergeAsync(revision, how.SelectedIndex == 1, how.SelectedIndex == 2, token));
    }

    public async Task RebaseAsync(string name, string onto)
    {
        var prompt = new Prompt("Rebase", L("RebaseQuestion", CurrentName, name));
        var autoStash = prompt.AddCheck(L("AutoStash"), Snapshot?.WorkingTree.Changes.Any(change => change.Kind != ChangeKind.Untracked) == true);
        if (prompt.Ask())
            await ChangeAsync(L("Rebase"), (repo, token) => repo.RebaseAsync(onto, autoStash.IsChecked == true, token));
    }

    // Branches and tags

    public async Task CheckoutAsync(CommitRow row)
    {
        if (Prompt.Confirm("CheckOut", L("CheckOutQuestion", row.ShortHash)))
            await ChangeAsync(L("CheckOut"), (repo, token) => repo.CheckoutCommitAsync(row.Commit.Hash, token));
    }

    public async Task DeleteTagAsync(GitRef tag)
    {
        var prompt = new Prompt("Delete", L("DeleteTagQuestion", tag.Name));
        var checks = RemotesWith(tag).Select(remote => (Remote: remote, Box: prompt.AddCheck(L("AlsoOnRemote", remote)))).ToList();
        if (!prompt.Ask())
            return;
        var remotes = checks.Where(check => check.Box.IsChecked == true).Select(check => check.Remote).ToList();
        await ChangeAsync(L("Delete"), async (repo, token) => {
            // The remote may refuse; then the tag is still here.
            foreach (string remote in remotes)
                await repo.DeleteRemoteTagAsync(remote, tag.Name, token);
            await repo.DeleteTagAsync(tag.Name, token);
        }, usesFiles: false);
        if (remotes.Count > 0)
            AskForTags();
    }

    /// <summary>The remotes known to have a tag of this name, on this commit or another.</summary>
    public List<string> RemotesWith(GitRef tag) => RemoteTags.Where(known => known.Tags?.ContainsKey(tag.Name) == true).Select(known => known.Remote).ToList();

    public async Task DeleteRemoteTagAsync(GitRef tag, string remote)
    {
        if (!Prompt.Confirm("Delete", L("DeleteRemoteTagQuestion", tag.Name, remote)))
            return;
        await ChangeAsync(L("DeleteOn", remote), (repo, token) => repo.DeleteRemoteTagAsync(remote, tag.Name, token), usesFiles: false);
        AskForTags();
    }

    public async Task CheckoutAsync(GitRef reference)
    {
        if (reference.Kind == RefKind.LocalBranch) {
            await ChangeAsync(L("CheckOut"), (repo, token) => repo.CheckoutBranchAsync(reference.Name, token));
        } else if (reference.Kind == RefKind.Tag) {
            if (Prompt.Confirm("CheckOut", L("CheckOutQuestion", reference.Name)))
                await ChangeAsync(L("CheckOut"), (repo, token) => repo.CheckoutCommitAsync(reference.Commit, token));
        } else if (Snapshot!.Refs.FirstOrDefault(local => local.Kind == RefKind.LocalBranch && local.Upstream == reference.Name) is { } local) {
            await ChangeAsync(L("CheckOut"), (repo, token) => repo.CheckoutBranchAsync(local.Name, token));
        } else {
            var prompt = new Prompt("CheckOut", L("CheckOutRemoteQuestion", reference.Name));
            var name = prompt.AddText(L("Name"), GitRepository.SplitRemoteBranch(reference.Name, Snapshot.Remotes)?.Branch ?? reference.Name);
            if (prompt.Ask())
                await ChangeAsync(L("CheckOut"), (repo, token) => repo.CheckoutRemoteBranchAsync(reference.Name, name.Text.Trim(), token));
        }
    }

    public async Task RenameAsync(GitRef branch)
    {
        var prompt = new Prompt("Rename", L("RenameQuestion", branch.Name));
        var name = prompt.AddText(L("Name"), branch.Name);
        if (prompt.Ask() && name.Text.Trim() != branch.Name)
            await ChangeAsync(L("Rename"), (repo, token) => repo.RenameBranchAsync(branch.Name, name.Text.Trim(), token), usesFiles: false);
    }

    public async Task DeleteBranchAsync(GitRef branch)
    {
        var prompt = new Prompt("Delete", L("DeleteBranchQuestion", branch.Name));
        var force = prompt.AddCheck(L("DeleteUnmerged"));
        if (prompt.Ask())
            await ChangeAsync(L("Delete"), (repo, token) => repo.DeleteBranchAsync(branch.Name, force.IsChecked == true, token), usesFiles: false);
    }

    public async Task DeleteRemoteBranchAsync(GitRef branch)
    {
        if (GitRepository.SplitRemoteBranch(branch.Name, Snapshot!.Remotes) is not var (remote, name)) {
            ShowProblem(L("NoRemoteFor", branch.Name));
            return;
        }
        if (Prompt.Confirm("Delete", L("DeleteRemoteBranchQuestion", name, remote)))
            await ChangeAsync(L("DeleteOn", remote), (repo, token) => repo.DeleteRemoteBranchAsync(remote, name, token), usesFiles: false);
    }

    bool HasRemote()
    {
        if (Snapshot?.Remotes.Count > 0)
            return true;
        ShowProblem(L("NoRemote"));
        return false;
    }

    public async Task PushTagAsync(GitRef tag)
    {
        if (!HasRemote())
            return;
        var prompt = new Prompt("Push", L("PushTagQuestion", tag.Name));
        // The first that lacks it.
        var remote = prompt.AddChoice(L("Remote"), Snapshot!.Remotes, Math.Max(0, RemoteTags.ToList().FindIndex(known => known.Tags?.ContainsKey(tag.Name) != true)));
        var replace = RemoteTags.Any(known => known.Tags?.TryGetValue(tag.Name, out string? commit) == true && commit != tag.Commit)
            ? prompt.AddCheck(L("ReplaceTag")) : null;
        if (!prompt.Ask())
            return;
        await ChangeAsync(L("Push"), (repo, token) => repo.PushTagAsync((string)remote.SelectedItem, tag.Name, replace?.IsChecked == true, token), usesFiles: false);
        AskForTags();
    }

    public async Task PushAsync(GitRef branch)
    {
        if (!HasRemote())
            return;
        var onBranch = await Repository!.GetTagsOfBranchAsync(branch.Name);
        var remotes = Snapshot!.Remotes;
        var upstream = branch.Upstream == null ? null : GitRepository.SplitRemoteBranch(branch.Upstream, remotes);
        var prompt = new Prompt("Push", upstream == null ? L("PushQuestion", branch.Name) : L("PushFollowsQuestion", branch.Name, branch.Upstream));
        var choice = prompt.AddChoice(L("Remote"), remotes, Math.Max(0, remotes.ToList().IndexOf(upstream?.Remote ?? "origin")));
        var follow = prompt.AddCheck(L("PushFollow"), upstream == null);
        var force = prompt.AddCheck(L("PushForce"));
        var withTags = prompt.AddCheck("");
        // Another remote lacks other tags.
        List<string> missing = [];
        void ShowTags()
        {
            var known = RemoteTags.FirstOrDefault(known => known.Remote == (string)choice.SelectedItem)?.Tags;
            missing = known == null ? [] : onBranch.Where(tag => !known.ContainsKey(tag)).ToList();
            withTags.IsEnabled = missing.Count > 0;
            withTags.Content = Prompt.TextOf(known == null ? L("PushTagsUnknown")
                : missing.Count == 0 ? L("PushTagsNone")
                : L("PushTags", Names(missing)));
        }
        choice.SelectionChanged += (_, _) => ShowTags();
        ShowTags();
        withTags.Visibility = onBranch.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!prompt.Ask())
            return;
        string remote = (string)choice.SelectedItem;
        string[] tags = withTags.IsChecked == true && withTags.IsEnabled ? missing.ToArray() : [];
        string? remoteBranch = upstream is var (known, name) && known == remote ? name : null;
        await ChangeAsync(L("Push"), (repo, token) => repo.PushAsync(remote, branch.Name, remoteBranch, follow.IsChecked == true, force.IsChecked == true, tags, token), usesFiles: false);
        AskForTags();
    }

    public async Task FetchAsync()
    {
        if (HasRemote())
            if (await ChangeAsync(L("Fetch"), (repo, token) => repo.FetchAsync(true, token), usesFiles: false))
                AskForTags();
    }

    public async Task PushAsync()
    {
        if (Snapshot?.Refs.FirstOrDefault(reference => reference.IsCurrent) is { } branch)
            await PushAsync(branch);
        else
            ShowProblem(L("NothingToPush"));
    }

    public async Task PullAsync()
    {
        if (Snapshot?.WorkingTree is not { Upstream: { } upstream }) {
            ShowProblem(L("NothingToPull"));
            return;
        }
        var prompt = new Prompt("Pull", L("PullQuestion", upstream, CurrentName));
        var mode = prompt.AddChoice(L("How"), [L("PullConfigured"), L("PullFastForward"), L("Rebase")]);
        if (prompt.Ask())
            if (await ChangeAsync(L("Pull"), (repo, token) => repo.PullAsync((PullMode)mode.SelectedIndex, token)))
                AskForTags();
    }

    // Stash entries

    public async Task StashAsync()
    {
        var prompt = new Prompt("Stash", L("StashQuestion"));
        var message = prompt.AddText(L("StashMessage"), isRequired: false);
        var untracked = prompt.AddCheck(L("StashNewFiles"), true);
        if (prompt.Ask())
            await ChangeAsync(L("Stash"), (repo, token) => repo.StashAsync(message.Text.Trim(), untracked.IsChecked == true, token));
    }

    public Task ApplyStashAsync(Stash stash, bool drop)
        => ChangeAsync(L(drop ? "StashPop" : "StashApply"), (repo, token) => repo.ApplyStashAsync(stash, drop, token));

    public async Task DropStashAsync(Stash stash)
    {
        if (Prompt.Confirm("StashDrop", L("StashDropQuestion", stash.Message)))
            await ChangeAsync(L("StashDrop"), (repo, token) => repo.DropStashAsync(stash, token), usesFiles: false);
    }

    // The working tree

    public List<FileChange> Changes(ChangeArea area) => Snapshot?.WorkingTree.Changes.Where(change => change.Area == area).ToList() ?? [];

    public async Task<bool> StageAsync(List<FileChange> changes)
    {
        if (changes.Count == 0 || Repository is not { } repository)
            return false;
        var conflicts = changes.Where(change => change.Kind == ChangeKind.Conflicted).Select(change => change.Path).ToList();
        // git takes a staged file for resolved, whatever is in it.
        if (conflicts.Count > 0) {
            if (!SaveFiles(repository.Root))
                return false;
            var marked = conflicts.Where(path => HasMarkers(Path.Combine(repository.Root, path))).ToList();
            if (marked.Count > 0 && !Prompt.Confirm("Stage", L("MarkersQuestion", Names(marked))))
                return false;
        }
        return await ChangeAsync(L("Stage"), (repo, token) => repo.StageAsync(changes, token));
    }

    static bool HasMarkers(string path)
    {
        try {
            return File.Exists(path) && MarkedConflict.Find(File.ReadAllText(path)).Count > 0;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // git will say what is wrong with it.
            return false;
        }
    }

    public Task UnstageAsync(List<FileChange> changes)
        => changes.Count == 0 ? Task.CompletedTask : ChangeAsync(L("Unstage"), (repo, token) => repo.UnstageAsync(changes, token), usesFiles: false);

    public async Task DiscardAsync(List<FileChange> changes)
    {
        // Neither side of a conflict is the one to go back to.
        changes = changes.Where(change => change.Kind != ChangeKind.Conflicted).ToList();
        var deleted = changes.Where(change => change.Kind == ChangeKind.Untracked).Select(change => change.Path).ToList();
        if (changes.Count > 0 && Prompt.Confirm("Discard", L("DiscardQuestion", Names(changes.Select(change => change.Path).ToList()))
            + (deleted.Count > 0 ? "\n" + L("DiscardNewFiles", Names(deleted)) : "")))
            await ChangeAsync(L("Discard"), (repo, token) => repo.DiscardAsync(changes, token));
    }

    /// <param name="patch">Of some lines of <paramref name="file"/>.</param>
    public async Task ApplyAsync(FileChange file, string patch, PartialChange change)
    {
        if (change == PartialChange.Discard && !Prompt.Confirm("Discard", L("DiscardLinesQuestion", file.Path)))
            return;
        await ChangeAsync(change switch { PartialChange.Stage => L("Stage"), PartialChange.Unstage => L("Unstage"), _ => L("Discard") },
            (repo, token) => repo.ApplyAsync(patch, change, token), usesFiles: change != PartialChange.Unstage);
    }

    public async Task<bool> CommitAsync(string message, bool amend)
    {
        string? made = null;
        bool done = await ChangeAsync(L("Commit"), async (repo, token) => {
            await repo.CommitAsync(message, amend, token);
            made = await repo.DescribeHeadAsync(CancellationToken.None);
        });
        if (done) {
            Done = L("Committed", made);
            StateChanged?.Invoke();
        }
        return done;
    }

    /// <summary>Makes a repository in the folder of the solution, which has none, and shows it.</summary>
    public async Task CreateRepositoryAsync()
    {
        if (FolderWithoutRepository is not { } folder || changing != null)
            return;
        ShowProblem(null);
        if (!IsTrusted(folder)) {
            ShowProblem(L("NotTrusted", folder));
            return;
        }
        changing = new CancellationTokenSource();
        Busy = L("CreateRepository") + "…";
        StateChanged?.Invoke();
        string? noIgnoreFile;
        try {
            // The SDK's file does not name .od, and a cache of an older version has no .gitignore of its own.
            if (Directory.Exists(Path.Combine(folder, ".od")))
                SolutionCacheFolder.CreateFor(Path.Combine(folder, ".od", "x"));
            noIgnoreFile = await NewRepository.CreateAsync(git, folder, async (target, token)
                => await SdkIgnoreFile.CreateAsync(await Task.Run(DotNetSdkService.ResolveEffectiveSdk), target, token), changing.Token);
        } finally {
            changing = null;
            Busy = null;
            StateChanged?.Invoke();
        }
        RepositoryCreated?.Invoke(folder);
        await StartAsync(folder);
        if (noIgnoreFile != null)
            ShowProblem(L("NoIgnoreFile", noIgnoreFile));
        // Also when this session has nothing new to show.
        OverlayIconManager.Refresh(folder);
    }

    /// <summary>A folder has a repository now. For what looks for one only when a solution is opened.</summary>
    public static event Action<string>? RepositoryCreated;

    // An operation that stopped

    public static string NameOf(PendingOperation operation) => L(operation.ToString());

    public async Task ContinueAsync()
    {
        if (Snapshot is { Pending: not PendingOperation.None } shown)
            await ChangeAsync(L("Continue"), (repo, token) => repo.ContinueAsync(shown.Pending, token));
    }

    public async Task AbortAsync()
    {
        if (Snapshot is { Pending: not PendingOperation.None } shown
            && Prompt.Confirm("Abort", L("AbortQuestion", NameOf(shown.Pending))))
            await ChangeAsync(L("Abort"), (repo, token) => repo.AbortAsync(shown.Pending, token));
    }

    // Files

    /// <summary>Shows the changes of a file of the working tree, or merges it when it is in conflict.</summary>
    public async Task ShowWorkingDiffAsync(FileChange file)
    {
        if (Repository is not { } repository)
            return;
        if (file.Kind == ChangeKind.Conflicted)
            await MergeAsync(repository, file);
        else
            await DiffViewContent.ShowAsync(new DiffSource(repository, file, null, null));
    }

    async Task MergeAsync(GitRepository repository, FileChange file)
    {
        var conflict = (await repository.GetConflictsAsync()).FirstOrDefault(conflict => conflict.Path == file.Path);
        if (conflict == null) {
            // Resolved meanwhile, outside of the IDE.
            await RefreshAsync();
        } else if (conflict is { Left: { IsText: true } left, Right: { IsText: true } right } && MergeViewContent.CanEdit(Path.Combine(repository.Root, file.Path))
            && FileDiff.Parse(await repository.GetConflictDiffAsync(left, right)) is { } diff) {
            var names = await GetConflictNamesAsync(repository);
            MergeViewContent.Show(new MergeSource(repository, conflict, names, diff.Rows));
        } else {
            await ChooseSideAsync([file]);
        }
    }

    /// <summary>The names of the two sides, with what they are when that is not plain.</summary>
    async Task<ConflictNames> GetConflictNamesAsync(GitRepository repository)
    {
        var pending = Snapshot?.Pending ?? PendingOperation.None;
        var (left, right) = await repository.GetConflictNamesAsync(pending, Snapshot?.WorkingTree.Branch);
        return pending switch {
            PendingOperation.Rebase => new(L("NewBase", left), L("Rebased", right)),
            PendingOperation.Revert => new(left, L("Before", right)),
            // A stash entry, or a merge that makes no merge commit.
            PendingOperation.None => new(left, L("Incoming")),
            _ => new(left, right),
        };
    }

    /// <summary>Resolves conflicts by taking one side of whole files: for a file that is deleted on one side, or has no lines, there is
    /// no other way.</summary>
    public async Task ChooseSideAsync(List<FileChange> files)
    {
        files = files.Where(file => file.Kind == ChangeKind.Conflicted).ToList();
        if (files.Count == 0 || Repository is not { } repository)
            return;
        var names = await GetConflictNamesAsync(repository);
        var conflict = files.Count > 1 ? null : (await repository.GetConflictsAsync()).FirstOrDefault(conflict => conflict.Path == files[0].Path);
        string Deleted(string name, ConflictSide? side) => conflict != null && side == null ? L("SideDeleted", name) : name;
        var prompt = new Prompt("UseOneSide", L("UseOneSideQuestion", Names(files.Select(file => file.Path).ToList())));
        var side = prompt.AddChoice(L("Side"), [Deleted(names.Left, conflict?.Left), Deleted(names.Right, conflict?.Right)]);
        if (prompt.Ask())
            await ChangeAsync(L("UseOneSide"), (repo, token) => repo.ResolveAsync(files, side.SelectedIndex == 0, token));
    }

    public void OpenFile(FileChange file) => OpenFile(Repository!, file);

    public static void OpenFile(GitRepository repository, FileChange file)
    {
        string path = Path.Combine(repository.Root, file.Path);
        if (File.Exists(path))
            SD.FileService.OpenFile(FileName.Create(path));
        else
            Current.ShowProblem(L("NotInWorkingTree", file.Path));
    }
}
