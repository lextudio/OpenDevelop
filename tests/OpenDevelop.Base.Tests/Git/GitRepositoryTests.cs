using ICSharpCode.GitAddIn.Repositories;
using Xunit;

#pragma warning disable xUnit1051 // Each git command here ends by itself.

namespace OpenDevelop.Base.Tests;

public class GitRepositoryTests
{
    static readonly LoadOptions Defaults = new();

    /// <summary>And cherry-pick and revert.</summary>
    protected virtual bool HasRebase => true;

    [Fact]
    public async Task EmptyRepository_Loads()
    {
        using var repo = new TemporaryRepository();
        repo.Write("a.txt", "a");
        var snapshot = await (await repo.OpenAsync()).LoadAsync(Defaults);
        Assert.Empty(snapshot.Commits);
        Assert.Null(snapshot.WorkingTree.Head);
        Assert.Equal("main", snapshot.WorkingTree.Branch);
        Assert.Equal(ChangeKind.Untracked, Assert.Single(snapshot.WorkingTree.Changes).Kind);
    }

    [Fact]
    public async Task FirstCommit_CanBeStagedUnstagedAndMade()
    {
        using var repo = new TemporaryRepository();
        repo.Write("a b.txt", "a");
        repo.Write("[x].txt", "x");
        var git = await repo.OpenAsync();
        var changes = (await git.LoadAsync(Defaults)).WorkingTree.Changes;
        await git.StageAsync(changes);
        changes = (await git.LoadAsync(Defaults)).WorkingTree.Changes;
        Assert.All(changes, change => Assert.Equal((ChangeKind.Added, ChangeArea.Staged), (change.Kind, change.Area)));
        await git.UnstageAsync(changes.Where(change => change.Path.StartsWith('[')));
        await git.CommitAsync("First\n\nWith a body: \"ü\" 中文", false);
        var snapshot = await git.LoadAsync(Defaults);
        Assert.Equal("[x].txt", Assert.Single(snapshot.WorkingTree.Changes).Path);
        var details = await git.GetDetailsAsync(Assert.Single(snapshot.Commits).Hash);
        Assert.Equal("First\n\nWith a body: \"ü\" 中文", details.Message);
        Assert.Equal(new FileChange(ChangeKind.Added, ChangeArea.Committed, "a b.txt", null, 1, 0), Assert.Single(details.Files));
        await git.CommitAsync("Amended", true);
        Assert.Equal("Amended", await git.GetLastMessageAsync());
    }

    [Fact]
    public async Task Load_GivesBranchesTagsAndTheirCommits()
    {
        using var origin = new TemporaryRepository(bare: true);
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        repo.Git("tag", "light");
        repo.Git("tag", "-a", "-m", "note", "annotated");
        repo.Git("remote", "add", "origin", origin.Folder);
        repo.Git("push", "--quiet", "-u", "origin", "main");
        repo.Git("remote", "set-head", "origin", "main");
        // A tag on a file is legal, and no commit.
        repo.Git("tag", "blob", "HEAD:a.txt");
        repo.Git("branch", "feature/x");
        string second = repo.Commit("a.txt", "2");
        var git = await repo.OpenAsync();
        var snapshot = await git.LoadAsync(Defaults);

        Assert.Equal([second, first], snapshot.Commits.Select(commit => commit.Hash));
        Assert.Equal(["origin"], snapshot.Remotes);
        Assert.Equal((1, 0, "origin/main"), (snapshot.WorkingTree.Ahead, snapshot.WorkingTree.Behind, snapshot.WorkingTree.Upstream));
        Assert.Equal(first, snapshot.Refs.Single(reference => reference.Name == "annotated").Commit);
        var main = snapshot.Refs.Single(reference => reference.Name == "main");
        Assert.Equal((true, "origin/main", "ahead 1"), (main.IsCurrent, main.Upstream, main.Track));
        Assert.Equal("origin/main", Assert.Single(snapshot.Refs, reference => reference.Kind == RefKind.RemoteBranch).Name);

        Assert.DoesNotContain((await git.LoadAsync(new LoadOptions(ShowRemoteBranches: false))).Refs, reference => reference.Kind == RefKind.RemoteBranch);
        Assert.Equal(first, Assert.Single((await git.LoadAsync(new LoadOptions(OnlyRef: "refs/heads/feature/x"))).Commits).Hash);
        var limited = await git.LoadAsync(new LoadOptions(MaxCount: 1));
        Assert.True(limited.HasMore);
        Assert.Equal(second, Assert.Single(limited.Commits).Hash);
    }

    [Fact]
    public async Task Details_TellRenamesAndCounts_AndDiffsShowThem()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("old name.txt", "1\n2\n3\n4\n5\n6\n7\n8\n");
        repo.Write("data.bin", "\0\u0001\0");
        repo.Git("mv", "old name.txt", "new name.txt");
        string second = repo.Commit("new name.txt", "1\n2\n3\n4\n5\n6\n7\n8\n9\n", "Rename");
        var git = await repo.OpenAsync();
        var files = (await git.GetDetailsAsync(second)).Files;
        var renamed = files.Single(file => file.Path == "new name.txt");
        Assert.Equal(new FileChange(ChangeKind.Renamed, ChangeArea.Committed, "new name.txt", "old name.txt", 1, 0), renamed);
        Assert.Null(files.Single(file => file.Path == "data.bin").Added);
        string diff = await git.GetDiffAsync(first, second, renamed);
        Assert.Contains("rename from old name.txt", diff);
        Assert.Contains("+9", diff);
        Assert.Contains("+1", await git.GetDiffAsync(null, first, new FileChange(ChangeKind.Added, ChangeArea.Committed, "old name.txt")));
        Assert.Equal("1\n2\n3\n4\n5\n6\n7\n8\n", await git.GetFileAsync(first, "old name.txt"));
        Assert.Equal(2, (await git.CompareAsync(first, second)).Count);
    }

    [Fact]
    public async Task WorkingTree_HasBothSidesOfAFile_AndDiscardKeepsTheIndex()
    {
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "1\n");
        repo.Write("a.txt", "2\n");
        repo.Git("add", "a.txt");
        repo.Write("a.txt", "3\n");
        repo.Write("new/file.txt", "new\n");
        var git = await repo.OpenAsync();
        var changes = (await git.LoadAsync(Defaults)).WorkingTree.Changes;
        Assert.Equal([(ChangeArea.Staged, "a.txt"), (ChangeArea.Unstaged, "a.txt"), (ChangeArea.Unstaged, "new/file.txt")], changes.Select(change => (change.Area, change.Path)));
        Assert.Contains("+2", await git.GetWorkingDiffAsync(changes[0]));
        Assert.Contains("+3", await git.GetWorkingDiffAsync(changes[1]));
        Assert.Contains("+new", await git.GetWorkingDiffAsync(changes[2]));
        await git.DiscardAsync(changes);
        Assert.Equal("2\n", repo.Read("a.txt"));
        Assert.False(File.Exists(Path.Combine(repo.Folder, "new/file.txt")));
    }

    [Fact]
    public async Task Stash_IsOneRowOnItsCommit_AndIsFoundAgainByItsHash()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        var git = await repo.OpenAsync();
        repo.Write("a.txt", "2");
        repo.Write("u.txt", "u");
        await git.StashAsync("both files", true);
        Assert.False(File.Exists(Path.Combine(repo.Folder, "u.txt")));
        var snapshot = await git.LoadAsync(Defaults);
        var stash = Assert.Single(snapshot.Stashes);
        Assert.Equal("stash@{0}", stash.Selector);
        Assert.Contains("both files", stash.Message);
        Assert.Equal([stash.Hash, first], snapshot.Commits.Select(commit => commit.Hash));
        Assert.Equal([first], snapshot.Commits[0].Parents);

        repo.Write("a.txt", "3");
        await git.StashAsync(null, false);
        // stash@{0} is another one now.
        await Assert.ThrowsAsync<GitException>(() => git.DropStashAsync(stash));
        await git.ApplyStashAsync((await git.LoadAsync(Defaults)).Stashes.Single(entry => entry.Hash == stash.Hash), true);
        Assert.Equal("2", repo.Read("a.txt"));
        Assert.Single((await git.LoadAsync(Defaults)).Stashes);
    }

    [Fact]
    public async Task Branches_AreMadeRenamedMergedAndDeleted()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        var git = await repo.OpenAsync();
        await git.CreateBranchAsync("work", first, true);
        repo.Commit("b.txt", "1");
        await git.RenameBranchAsync("work", "feature");
        await git.CheckoutBranchAsync("main");
        await Assert.ThrowsAsync<GitException>(() => git.DeleteBranchAsync("feature", false));
        await git.MergeAsync("refs/heads/feature", noFastForward: true, squash: false);
        var head = (await git.LoadAsync(Defaults)).Commits[0];
        Assert.True(head.IsMerge);
        Assert.Equal("Merge branch 'feature'", repo.Git("log", "-1", "--format=%s"));
        await git.DeleteBranchAsync("feature", false);
        if (HasRebase) {
            await git.RevertAsync(head.Hash, 1);
            Assert.False(File.Exists(Path.Combine(repo.Folder, "b.txt")));
        }
        await git.ResetAsync(first, ResetMode.Hard);
        await git.CreateTagAsync("v1", first, "Release\nnotes");
        Assert.Equal("Release\nnotes", repo.Git("for-each-ref", "--format=%(contents)", "refs/tags/v1"));
        await git.DeleteTagAsync("v1");
        await git.CheckoutCommitAsync(first);
        Assert.True((await git.LoadAsync(Defaults)).WorkingTree.IsDetached);
    }

    [Fact]
    public async Task Merge_TakesTheBranchWhenATagHasTheSameName()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        repo.Git("tag", "same");
        repo.Git("checkout", "--quiet", "-b", "same");
        string work = repo.Commit("b.txt", "1");
        repo.Git("checkout", "--quiet", "main");
        var git = await repo.OpenAsync();
        await git.MergeAsync("refs/tags/same", noFastForward: false, squash: false);
        Assert.Equal(first, repo.Git("rev-parse", "HEAD"));
        await git.MergeAsync("refs/heads/same", noFastForward: false, squash: false);
        Assert.Equal(work, repo.Git("rev-parse", "HEAD"));
    }

    [Theory]
    [InlineData(PendingOperation.Merge)]
    [InlineData(PendingOperation.Rebase)]
    [InlineData(PendingOperation.CherryPick)]
    [InlineData(PendingOperation.Revert)]
    public async Task Conflict_LeavesAnOperationToContinueOrAbort(PendingOperation operation)
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "base\n");
        string second = repo.Commit("a.txt", "second\n");
        repo.Git("branch", "other", first);
        repo.Commit("a.txt", "main\n");
        repo.Git("checkout", "--quiet", "other");
        string theirs = repo.Commit("a.txt", "theirs\n");
        repo.Git("checkout", "--quiet", "main");
        string before = repo.Git("rev-parse", "HEAD");
        var git = await repo.OpenAsync();
        Task Start() => operation switch {
            PendingOperation.Merge => git.MergeAsync("refs/heads/other", false, false),
            PendingOperation.Rebase => git.RebaseAsync("refs/heads/other", false),
            PendingOperation.CherryPick => git.CherryPickAsync(theirs, null, false, false),
            _ => git.RevertAsync(second, null),
        };

        var problem = await Assert.ThrowsAsync<GitException>(Start);
        if (!HasRebase && operation != PendingOperation.Merge) {
            // It says so, and changes nothing.
            Assert.Contains("the built-in git cannot do this", problem.Message);
            Assert.Equal(PendingOperation.None, (await git.LoadAsync(Defaults)).Pending);
            Assert.Equal(before, repo.Git("rev-parse", "HEAD"));
            return;
        }
        Assert.Contains("a.txt", problem.Message);
        var snapshot = await git.LoadAsync(Defaults);
        Assert.Equal(operation, snapshot.Pending);
        var conflict = Assert.Single(snapshot.WorkingTree.Changes);
        Assert.Equal(ChangeKind.Conflicted, conflict.Kind);
        await git.AbortAsync(operation);
        Assert.Equal(PendingOperation.None, (await git.LoadAsync(Defaults)).Pending);
        Assert.Equal(before, repo.Git("rev-parse", "HEAD"));

        await Assert.ThrowsAsync<GitException>(Start);
        // A rebase of two commits stops at both.
        for (int i = 0; i < 2 && (snapshot = await git.LoadAsync(Defaults)).Pending != PendingOperation.None; i++) {
            repo.Write("a.txt", "resolved " + i + "\n");
            await git.StageAsync(snapshot.WorkingTree.Changes);
            try {
                await git.ContinueAsync(operation);
            } catch (GitException) when (operation == PendingOperation.Rebase && i == 0) {
            }
        }
        Assert.Equal(PendingOperation.None, (await git.LoadAsync(Defaults)).Pending);
        Assert.NotEqual(before, repo.Git("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task Remotes_FetchPullPushAndDelete()
    {
        using var origin = new TemporaryRepository(bare: true);
        using var one = new TemporaryRepository();
        one.Commit("a.txt", "1");
        one.Git("remote", "add", "origin", origin.Folder);
        var git = await one.OpenAsync();
        await git.PushAsync("origin", "main", null, setUpstream: true, force: false, []);
        using var two = new TemporaryRepository(origin.Folder);
        string theirs = two.Commit("a.txt", "2");
        two.Git("branch", "extra");
        two.Git("push", "--quiet", "origin", "main", "extra");

        await git.FetchAsync(true);
        Assert.Equal(1, (await git.LoadAsync(Defaults)).WorkingTree.Behind);
        await git.PullAsync(PullMode.FastForwardOnly);
        Assert.Equal(theirs, one.Git("rev-parse", "HEAD"));
        await git.CheckoutRemoteBranchAsync("origin/extra", "extra");
        Assert.Equal("origin/extra", (await git.LoadAsync(Defaults)).WorkingTree.Upstream);
        await git.DeleteRemoteBranchAsync("origin", "extra");
        Assert.Equal("", origin.Git("branch", "--list", "extra"));
        await git.CreateTagAsync("v1", theirs, null);
        await git.PushTagAsync("origin", "v1", false);
        Assert.Equal("v1", origin.Git("tag"));

        one.Git("checkout", "--quiet", "main");
        one.Commit("a.txt", "mine");
        two.Commit("a.txt", "theirs");
        two.Git("push", "--quiet", "origin", "main");
        // The remote is not where it was last seen, so even a forced push is refused.
        await Assert.ThrowsAsync<GitException>(() => git.PushAsync("origin", "main", null, false, force: true, []));
        await git.FetchAsync(false);
        await git.PushAsync("origin", "main", null, false, force: true, []);
    }

    [Fact]
    public async Task Submodules_AndLinkedWorktrees_AreRepositories()
    {
        using var inner = new TemporaryRepository();
        inner.Commit("i.txt", "1");
        using var repo = new TemporaryRepository();
        repo.Commit("a.txt", "1");
        repo.Git("submodule", "--quiet", "add", inner.Folder, "libs/inner");
        repo.Git("commit", "--quiet", "-m", "Add submodule");
        var git = await repo.OpenAsync();
        string submodule = Assert.Single(await git.GetSubmodulesAsync());
        Assert.Equal("inner", Path.GetFileName(submodule));
        Assert.Single((await (await GitRepository.FindAsync(TemporaryRepository.Runner, submodule))!.LoadAsync(Defaults)).Commits);

        repo.Git("worktree", "add", "--quiet", "-b", "linked", "linked");
        var linked = (await GitRepository.FindAsync(TemporaryRepository.Runner, Path.Combine(repo.Folder, "linked")))!;
        Assert.NotEqual(linked.GitDirectory, linked.CommonDirectory);
        Assert.Equal(git.CommonDirectory, linked.CommonDirectory);
        Assert.Equal("linked", (await linked.LoadAsync(Defaults)).WorkingTree.Branch);
    }

    [Fact]
    public async Task ReadingAForeignRepository_RunsNoneOfItsPrograms()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1\n");
        string marker = Path.Combine(repo.Folder, ".git", "ran");
        string program = Path.Combine(repo.Folder, ".git", "program.sh");
        File.WriteAllText(program, "#!/bin/sh\necho ran >> \"" + marker + "\"\ncat \"$1\" 2>/dev/null\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        repo.Write(".git/info/attributes", "*.txt diff=evil\n");
        foreach (string name in (string[])["core.fsmonitor", "diff.external", "diff.evil.textconv", "diff.evil.command", "gpg.program", "core.pager"])
            repo.Git("config", name, program);
        repo.Git("config", "log.showSignature", "true");
        repo.Write("a.txt", "2\n");
        var git = await repo.OpenAsync();
        var snapshot = await git.LoadAsync(Defaults);
        var details = await git.GetDetailsAsync(first);
        await git.GetDiffAsync(null, first, details.Files[0]);
        Assert.Contains("+2", await git.GetWorkingDiffAsync(snapshot.WorkingTree.Changes[0]));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task NamesThatLookLikeOptions_AreRefused()
    {
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        var git = await repo.OpenAsync();
        Assert.Throws<GitException>(() => { _ = git.CheckoutBranchAsync("--orphan"); });
        Assert.Throws<GitException>(() => { _ = git.CreateBranchAsync("-f", first, false); });
        Assert.Throws<GitException>(() => { _ = git.CheckoutCommitAsync("--detach"); });
        Assert.Equal(("a/b", "c/d"), GitRepository.SplitRemoteBranch("a/b/c/d", ["a", "a/b"]));
    }

    [Fact]
    public async Task OutsideARepository_FindsNone()
    {
        string folder = Directory.CreateTempSubdirectory("git-workbench-none").FullName;
        try {
            Assert.Null(await GitRepository.FindAsync(TemporaryRepository.Runner, folder));
        } finally {
            Directory.Delete(folder);
        }
    }

    [Fact]
    public async Task RemoteTags_AreThoseThatWerePushed()
    {
        using var remote = new TemporaryRepository(bare: true);
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1"), second = repo.Commit("a.txt", "2");
        repo.Git("remote", "add", "origin", remote.Folder);
        var git = await repo.OpenAsync();
        Assert.Empty(await git.GetRemoteTagsAsync("origin"));
        await git.CreateTagAsync("light", first, null);
        await git.CreateTagAsync("rel/annotated", second, "Release");
        await git.CreateTagAsync("local", second, null);
        await git.PushTagAsync("origin", "light", false);
        await git.PushTagAsync("origin", "rel/annotated", false);
        // The commit, not the tag object, as for the tags here.
        Assert.Equal(new Dictionary<string, string> { ["light"] = first, ["rel/annotated"] = second }, await git.GetRemoteTagsAsync("origin"));
        await Assert.ThrowsAsync<GitException>(() => git.GetRemoteTagsAsync("nowhere"));
        await Assert.ThrowsAsync<GitException>(() => git.GetRemoteTagsAsync("--upload-pack=x"));
    }

    [Fact]
    public async Task Tags_ArePushedWithTheBranchReplacedAndDeleted()
    {
        using var remote = new TemporaryRepository(bare: true);
        using var repo = new TemporaryRepository();
        string first = repo.Commit("a.txt", "1");
        repo.Git("tag", "v1");
        string second = repo.Commit("a.txt", "2");
        repo.Git("tag", "-a", "v2", "-m", "Two");
        repo.Git("checkout", "--quiet", "-b", "other");
        repo.Commit("a.txt", "3");
        repo.Git("tag", "v3");
        repo.Git("remote", "add", "origin", remote.Folder);
        var git = await repo.OpenAsync();
        Assert.Equal(["v1", "v2"], await git.GetTagsOfBranchAsync("main"));

        await git.PushAsync("origin", "main", null, true, force: false, ["v1"]);
        Assert.Equal(new Dictionary<string, string> { ["v1"] = first }, await git.GetRemoteTagsAsync("origin"));
        // The protection of a forced push must not refuse a new tag.
        await git.PushAsync("origin", "main", null, false, force: true, ["v2"]);
        Assert.Equal(["v1", "v2"], (await git.GetRemoteTagsAsync("origin")).Keys);

        repo.Git("tag", "-f", "v1", second);
        await Assert.ThrowsAsync<GitException>(() => git.PushTagAsync("origin", "v1", false));
        await git.PushTagAsync("origin", "v1", true);
        Assert.Equal(second, (await git.GetRemoteTagsAsync("origin"))["v1"]);

        await git.DeleteRemoteTagAsync("origin", "v1");
        Assert.Equal(["v2"], (await git.GetRemoteTagsAsync("origin")).Keys);
        Assert.Contains((await git.LoadAsync(Defaults)).Refs, reference => reference.Name == "v1");
    }
}
