#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GitAddIn.Repositories;

public enum ResetMode { Soft, Mixed, Hard }

public enum PullMode { AsConfigured, FastForwardOnly, Rebase }

/// <summary>One working tree: what the graph reads from it and what its menus do to it.</summary>
public sealed class GitRepository
{
    readonly GitRunner git;
    readonly SemaphoreSlim changing = new(1);

    GitRepository(GitRunner git, string root, string gitDirectory, string commonDirectory)
    {
        this.git = git;
        Root = root;
        GitDirectory = gitDirectory;
        CommonDirectory = commonDirectory;
    }

    public string Root { get; }

    /// <summary>Where this working tree's HEAD and index are; for a linked worktree or a submodule not <c>.git</c>.</summary>
    public string GitDirectory { get; }

    /// <summary>Where the branches are; differs from <see cref="GitDirectory"/> in a linked worktree.</summary>
    public string CommonDirectory { get; }

    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root));

    /// <summary>The repository that holds the file or folder, or null. Throws <see cref="GitException"/> when git refuses it.</summary>
    public static async Task<GitRepository?> FindAsync(GitRunner git, string path, CancellationToken cancellationToken = default)
    {
        string? folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (folder == null || !Directory.Exists(folder) || FindRoot(folder) == null)
            return null;
        var result = await git.RunAsync(folder, ["rev-parse", "--path-format=absolute", "--show-toplevel", "--git-dir", "--git-common-dir"], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!result.Success)
            throw new GitException(result.Problem);
        string[] lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        return lines.Length == 3 ? new GitRepository(git, Path.GetFullPath(lines[0]), Path.GetFullPath(lines[1]), Path.GetFullPath(lines[2])) : null;
    }

    /// <summary>The folder with .git: this one or the next above it that has it, or null.</summary>
    internal static string? FindRoot(string folder)
    {
        for (var parent = new DirectoryInfo(folder); parent != null; parent = parent.Parent)
            if (Path.Exists(Path.Combine(parent.FullName, ".git")))
                return parent.FullName;
        return null;
    }

    /// <summary>The folders of the submodules that are checked out, at any depth.</summary>
    public async Task<List<string>> GetSubmodulesAsync(CancellationToken cancellationToken = default)
    {
        var found = new List<string>();
        var pending = new Queue<string>([Root]);
        while (pending.TryDequeue(out string? folder)) {
            string modules = Path.Combine(folder, ".gitmodules");
            if (!File.Exists(modules))
                continue;
            var result = await git.RunAsync(folder, ["config", "-z", "-f", modules, "--get-regexp", @"^submodule\..*\.path$"], cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (string entry in GitParser.Entries(result.Output)) {
                string path = Path.GetFullPath(Path.Combine(folder, entry[(entry.IndexOf('\n') + 1)..]));
                // A path that leads out of the repository is not a submodule of it.
                if (path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) && Path.Exists(Path.Combine(path, ".git")) && !found.Contains(path)) {
                    found.Add(path);
                    pending.Enqueue(path);
                }
            }
        }
        return found;
    }

    /// <summary>What git calls a file, like "src/a.cs". The path may lead through links, which git resolves.</summary>
    public async Task<string> GetNameAsync(string path, CancellationToken cancellationToken = default)
    {
        var result = await git.RunAsync(Path.GetDirectoryName(path)!, ["rev-parse", "--show-prefix"], cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Success ? result.Output.TrimEnd('\r', '\n') + Path.GetFileName(path) : throw new GitException(result.Problem);
    }

    // Reading

    public async Task<RepositorySnapshot> LoadAsync(LoadOptions options, CancellationToken cancellationToken = default)
    {
        var statusTask = ReadAsync(["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=all"], cancellationToken);
        var refsTask = ReadAsync(["for-each-ref", GitParser.RefFormat, "refs/heads", "refs/remotes", "refs/tags"], cancellationToken);
        var remotesTask = ReadAsync(["remote"], cancellationToken);
        // Fails in a repository that has never had a stash.
        var stashesTask = git.RunAsync(Root, ["log", "-z", "-g", GitParser.StashFormat, "refs/stash", "--"], cancellationToken: cancellationToken);
        // The status takes the longest in a large repository, so the commits do not wait for it to tell where HEAD is. Fails before the first commit.
        var headTask = git.RunAsync(Root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken: cancellationToken);
        await Task.WhenAll(refsTask, stashesTask, headTask).ConfigureAwait(false);

        var headResult = await headTask.ConfigureAwait(false);
        var refs = GitParser.ParseRefs(await refsTask.ConfigureAwait(false));
        if (!options.ShowRemoteBranches)
            refs.RemoveAll(reference => reference.Kind == RefKind.RemoteBranch);
        var stashResult = await stashesTask.ConfigureAwait(false);
        var stashes = stashResult.Success ? GitParser.ParseStashes(stashResult.Output) : [];

        // The starting points are hashes, in standard input: neither their number nor a strange name of a branch matters.
        var starts = new List<string>();
        if (options.OnlyRef != null)
            starts.AddRange(refs.Where(reference => reference.FullName == options.OnlyRef).Select(reference => reference.Commit));
        if (starts.Count == 0) {
            if (headResult.Success)
                starts.Add(headResult.Output.Trim());
            starts.AddRange(refs.Select(reference => reference.Commit));
            starts.AddRange(stashes.Select(stash => stash.Hash));
        }
        List<Commit> commits = [];
        if (starts.Count > 0) {
            // A tag may lead to a file or a tree, which is no commit: --ignore-missing and --no-walk do not help, so ask which are.
            var types = await ReadAsync(["cat-file", "--batch-check=%(objectname) %(objecttype)"], cancellationToken, string.Join("\n", starts.Distinct()) + "\n").ConfigureAwait(false);
            string input = string.Concat(types.Split('\n').Where(line => line.TrimEnd().EndsWith(" commit", StringComparison.Ordinal)).Select(line => line[..line.IndexOf(' ')] + "\n"));
            // A stash is a merge of the commit it was made on with one or two helper commits, which are of no interest.
            int count = options.MaxCount + 1 + 2 * stashes.Count;
            if (input.Length > 0)
                commits = GitParser.ParseLog(await ReadAsync(["log", "-z", "--date-order", "-n", count.ToString(), GitParser.LogFormat, "--stdin", "--"], cancellationToken, input).ConfigureAwait(false));
            HideStashHelpers(commits, stashes);
        }
        bool hasMore = commits.Count > options.MaxCount;
        if (hasMore)
            commits.RemoveRange(options.MaxCount, commits.Count - options.MaxCount);
        var workingTree = GitParser.ParseStatus(await statusTask.ConfigureAwait(false));
        string[] remotes = (await remotesTask.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToArray();
        return new RepositorySnapshot(workingTree, commits, hasMore, refs, stashes, remotes, GetPendingOperation());
    }

    static void HideStashHelpers(List<Commit> commits, List<Stash> stashes)
    {
        var stashHashes = stashes.Select(stash => stash.Hash).ToHashSet(StringComparer.Ordinal);
        var helpers = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < commits.Count; i++) {
            if (stashHashes.Contains(commits[i].Hash)) {
                helpers.UnionWith(commits[i].Parents.Skip(1));
                commits[i] = commits[i] with { Parents = commits[i].Parents.Take(1).ToArray() };
            }
        }
        commits.RemoveAll(commit => helpers.Contains(commit.Hash));
    }

    PendingOperation GetPendingOperation()
    {
        bool Has(string name) => Path.Exists(Path.Combine(GitDirectory, name));
        return Has("rebase-merge") || Has("rebase-apply") ? PendingOperation.Rebase
            : Has("MERGE_HEAD") ? PendingOperation.Merge
            : Has("CHERRY_PICK_HEAD") ? PendingOperation.CherryPick
            : Has("REVERT_HEAD") ? PendingOperation.Revert
            : PendingOperation.None;
    }

    /// <summary>Before each command that is given paths: they are names of files, never patterns. Not for every command, because
    /// <c>git stash</c> passes the option on to commands of its own that do need a pattern.</summary>
    const string Literal = "--literal-pathspecs";

    static readonly string[] ChangesFormat = ["--no-ext-diff", "--no-textconv", "-r", "-M", "--no-commit-id"];

    /// <summary>With all lines of the file, and in a form that does not depend on the user's configuration.</summary>
    static readonly string[] PatchFormat = ["-p", "--unified=1000000000", "--src-prefix=a/", "--dst-prefix=b/", "--submodule=short", "--no-ext-diff", "--no-textconv"];

    /// <summary>The commit and its files, compared with its first parent.</summary>
    public async Task<CommitDetails> GetDetailsAsync(string hash, CancellationToken cancellationToken = default)
    {
        string text = await ReadAsync(["log", "-z", "-n", "1", GitParser.DetailsFormat, Hash(hash), "--"], cancellationToken).ConfigureAwait(false);
        var details = GitParser.ParseDetails(text, []);
        string changes = await ReadAsync(["diff-tree", .. ChangesFormat, "-z", "--raw", "--numstat", .. Range(details.Commit.Parents.FirstOrDefault(), hash), "--"], cancellationToken).ConfigureAwait(false);
        return details with { Files = GitParser.ParseChanges(changes) };
    }

    /// <summary>The files that differ between two commits.</summary>
    public async Task<List<FileChange>> CompareAsync(string from, string to, CancellationToken cancellationToken = default)
        => GitParser.ParseChanges(await ReadAsync(["diff-tree", .. ChangesFormat, "-z", "--raw", "--numstat", .. Range(from, to), "--"], cancellationToken).ConfigureAwait(false));

    /// <summary>The changes of a file between two commits; <paramref name="from"/> is null for a commit without a parent.</summary>
    public Task<string> GetDiffAsync(string? from, string to, FileChange file, CancellationToken cancellationToken = default)
        => ReadAsync([Literal, "diff-tree", .. ChangesFormat, .. PatchFormat, .. Range(from, to), "--", .. PathsOf(file)], cancellationToken);

    /// <summary>The changes of a file in the index or in the working tree.</summary>
    public async Task<string> GetWorkingDiffAsync(FileChange file, CancellationToken cancellationToken = default)
    {
        if (file.Kind != ChangeKind.Untracked)
            return await ReadAsync([Literal, "diff", .. PatchFormat, "-M", .. file.Area == ChangeArea.Staged ? (string[])["--cached"] : [], "--", .. PathsOf(file)], cancellationToken).ConfigureAwait(false);
        // Exit code 1 says that the two differ.
        var result = await git.RunAsync(Root, ["diff", "--no-index", .. PatchFormat, "--", "/dev/null", file.Path], cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.ExitCode is 0 or 1 ? result.Output : throw new GitException(result.Problem);
    }

    /// <summary>The content of a file in a commit.</summary>
    public Task<string> GetFileAsync(string hash, string path, CancellationToken cancellationToken = default)
        => ReadAsync(["cat-file", "blob", Hash(hash) + ":" + path], cancellationToken);

    /// <summary>The short hash and the subject of the last commit.</summary>
    public Task<string> DescribeHeadAsync(CancellationToken cancellationToken = default) => DescribeAsync("HEAD", cancellationToken);

    public async Task<string> GetLastMessageAsync(CancellationToken cancellationToken = default)
        => (await ReadAsync(["log", "-n", "1", "--format=%B", "HEAD", "--"], cancellationToken).ConfigureAwait(false)).TrimEnd();

    // Conflicts

    /// <summary>The files that wait for the user to merge them.</summary>
    public async Task<List<FileConflict>> GetConflictsAsync(CancellationToken cancellationToken = default)
        => GitParser.ParseConflicts(await ReadAsync(["ls-files", "--unmerged", "-z"], cancellationToken).ConfigureAwait(false));

    /// <summary>The text of one side.</summary>
    public Task<string> GetTextAsync(ConflictSide side, CancellationToken cancellationToken = default)
        => ReadAsync(["cat-file", "blob", Hash(side.Hash)], cancellationToken);

    /// <summary>The two sides of a conflict, compared with each other.</summary>
    public Task<string> GetConflictDiffAsync(ConflictSide left, ConflictSide right, CancellationToken cancellationToken = default)
        => ReadAsync(["diff", .. PatchFormat, Hash(left.Hash), Hash(right.Hash)], cancellationToken);

    /// <summary>What the two sides of the conflicts are.</summary>
    public async Task<ConflictNames> GetConflictNamesAsync(PendingOperation operation, string? branch, CancellationToken cancellationToken = default)
    {
        string head = branch ?? await DescribeAsync("HEAD", cancellationToken).ConfigureAwait(false);
        switch (operation) {
            case PendingOperation.Merge:
                string other = (await git.RunAsync(Root, ["for-each-ref", "--points-at=MERGE_HEAD", "--format=%(refname:short)", "refs/heads", "refs/remotes", "refs/tags"], cancellationToken: cancellationToken).ConfigureAwait(false))
                    .Output.Split('\n')[0].Trim();
                return new(head, other.Length > 0 ? other : await DescribeAsync("MERGE_HEAD", cancellationToken).ConfigureAwait(false));
            case PendingOperation.Rebase:
                return new(await DescribeAsync("HEAD", cancellationToken).ConfigureAwait(false), await DescribeAsync("REBASE_HEAD", cancellationToken).ConfigureAwait(false));
            case PendingOperation.CherryPick:
                return new(head, await DescribeAsync("CHERRY_PICK_HEAD", cancellationToken).ConfigureAwait(false));
            case PendingOperation.Revert:
                return new(head, await DescribeAsync("REVERT_HEAD", cancellationToken).ConfigureAwait(false));
            default:
                // git keeps no record of what it is.
                return new(head, "");
        }
    }

    async Task<string> DescribeAsync(string revision, CancellationToken cancellationToken)
    {
        var result = await git.RunAsync(Root, ["log", "-n", "1", "--format=%h %s", revision, "--"], cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Success ? result.Output.Trim() : revision;
    }

    static string[] Range(string? from, string to) => from == null ? ["--root", Hash(to)] : [Hash(from), Hash(to)];

    static string[] PathsOf(FileChange file) => file.OldPath == null ? [file.Path] : [file.OldPath, file.Path];

    async Task<string> ReadAsync(IEnumerable<string> arguments, CancellationToken cancellationToken, string? input = null)
    {
        var result = await git.RunAsync(Root, arguments, input: input, cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Success ? result.Output : throw new GitException(result.Problem);
    }

    /// <summary>The tags on a remote, each with the commit it leads to. Asks the remote, but never the user.</summary>
    public async Task<Dictionary<string, string>> GetRemoteTagsAsync(string remote, CancellationToken cancellationToken = default)
    {
        var result = await git.RunAsync(Root, ["ls-remote", "--tags", Checked(remote)], mayAsk: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.Success ? GitParser.ParseRemoteTags(result.Output) : throw new GitException(result.Problem);
    }

    /// <summary>The names of the tags on the commits of a branch.</summary>
    public async Task<List<string>> GetTagsOfBranchAsync(string branch, CancellationToken cancellationToken = default)
        => (await ReadAsync(["for-each-ref", "--merged", "refs/heads/" + Checked(branch), "--format=%(refname:lstrip=2)", "refs/tags"], cancellationToken).ConfigureAwait(false))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).ToList();

    // Changing. Each throws GitException with git's own words when git refuses; one runs at a time.

    public Task CheckoutBranchAsync(string branch, CancellationToken cancellationToken = default)
        => ChangeAsync(["checkout", Checked(branch), "--"], cancellationToken);

    /// <summary>Makes a local branch that follows the remote one, and checks it out.</summary>
    public Task CheckoutRemoteBranchAsync(string remoteBranch, string localBranch, CancellationToken cancellationToken = default)
        => ChangeAsync(["checkout", "-b", Checked(localBranch), "--track", "refs/remotes/" + Checked(remoteBranch), "--"], cancellationToken);

    public Task CheckoutCommitAsync(string hash, CancellationToken cancellationToken = default)
        => ChangeAsync(["checkout", "--detach", Hash(hash), "--"], cancellationToken);

    public Task CreateBranchAsync(string name, string hash, bool checkout, CancellationToken cancellationToken = default)
        => ChangeAsync(checkout ? ["checkout", "-b", Checked(name), Hash(hash), "--"] : ["branch", "--no-track", Checked(name), Hash(hash)], cancellationToken);

    public Task RenameBranchAsync(string oldName, string newName, CancellationToken cancellationToken = default)
        => ChangeAsync(["branch", "-m", Checked(oldName), Checked(newName)], cancellationToken);

    public Task DeleteBranchAsync(string name, bool force, CancellationToken cancellationToken = default)
        => ChangeAsync(["branch", force ? "-D" : "-d", Checked(name)], cancellationToken);

    public Task DeleteRemoteBranchAsync(string remote, string branch, CancellationToken cancellationToken = default)
        => ChangeAsync(["push", Checked(remote), "--delete", "refs/heads/" + Checked(branch)], cancellationToken);

    public Task CreateTagAsync(string name, string hash, string? message, CancellationToken cancellationToken = default)
        => string.IsNullOrWhiteSpace(message)
            ? ChangeAsync(["tag", Checked(name), Hash(hash)], cancellationToken)
            : ChangeAsync(["tag", "-a", "-F", "-", Checked(name), Hash(hash)], cancellationToken, message);

    public Task DeleteTagAsync(string name, CancellationToken cancellationToken = default)
        => ChangeAsync(["tag", "-d", Checked(name)], cancellationToken);

    /// <param name="replace">Also if the remote has the tag on another commit.</param>
    public Task PushTagAsync(string remote, string name, bool replace, CancellationToken cancellationToken = default)
        => ChangeAsync(["push", .. replace ? (string[])["--force"] : [], Checked(remote), "refs/tags/" + Checked(name)], cancellationToken);

    public Task DeleteRemoteTagAsync(string remote, string name, CancellationToken cancellationToken = default)
        => ChangeAsync(["push", Checked(remote), "--delete", "refs/tags/" + Checked(name)], cancellationToken);

    /// <param name="revision">The full name of a branch or tag, or a hash.</param>
    public async Task MergeAsync(string revision, bool noFastForward, bool squash, CancellationToken cancellationToken = default)
    {
        // Git writes the name as it is given into the message and the conflict markers. This is the short one, or a longer one
        // where a tag and a branch have the same.
        if (revision.StartsWith("refs/", StringComparison.Ordinal)
            && (await ReadAsync(["rev-parse", "--abbrev-ref=strict", revision], cancellationToken).ConfigureAwait(false)).Trim() is { Length: > 0 } name)
            revision = name;
        await ChangeAsync(["merge", "--no-edit", .. squash ? (string[])["--squash"] : noFastForward ? ["--no-ff"] : [], Checked(revision)], cancellationToken).ConfigureAwait(false);
    }

    public Task RebaseAsync(string onto, bool autoStash, CancellationToken cancellationToken = default)
        => ChangeAsync(["rebase", .. autoStash ? (string[])["--autostash"] : [], Checked(onto)], cancellationToken);

    /// <param name="mainline">For a merge commit the parent whose side is kept, counted from 1.</param>
    public Task CherryPickAsync(string hash, int? mainline, bool recordOrigin, bool noCommit, CancellationToken cancellationToken = default)
        => ChangeAsync(["cherry-pick", .. Mainline(mainline), .. recordOrigin ? (string[])["-x"] : [], .. noCommit ? (string[])["--no-commit"] : [], Hash(hash)], cancellationToken);

    public Task RevertAsync(string hash, int? mainline, CancellationToken cancellationToken = default)
        => ChangeAsync(["revert", "--no-edit", .. Mainline(mainline), Hash(hash)], cancellationToken);

    static string[] Mainline(int? parent) => parent is { } number ? ["-m", number.ToString()] : [];

    public Task ResetAsync(string hash, ResetMode mode, CancellationToken cancellationToken = default)
        => ChangeAsync(["reset", "--" + mode.ToString().ToLowerInvariant(), Hash(hash), "--"], cancellationToken);

    public Task FetchAsync(bool prune, CancellationToken cancellationToken = default)
        => ChangeAsync(["fetch", "--all", .. prune ? (string[])["--prune"] : []], cancellationToken);

    public Task PullAsync(PullMode mode, CancellationToken cancellationToken = default)
        => ChangeAsync(["pull", "--no-edit", .. mode switch { PullMode.FastForwardOnly => (string[])["--ff-only"], PullMode.Rebase => ["--rebase"], _ => [] }], cancellationToken);

    /// <param name="force">Replaces the remote branch, but only if it is still where it was last seen.</param>
    /// <param name="tags">Pushed with it; the remote must not have them on other commits.</param>
    public Task PushAsync(string remote, string branch, string? remoteBranch, bool setUpstream, bool force, IEnumerable<string> tags, CancellationToken cancellationToken = default)
        => ChangeAsync(["push", .. setUpstream ? (string[])["--set-upstream"] : [], .. force ? (string[])["--force-with-lease"] : [],
            Checked(remote), "refs/heads/" + Checked(branch) + ":refs/heads/" + Checked(remoteBranch ?? branch), .. tags.Select(tag => "refs/tags/" + Checked(tag))], cancellationToken);

    public Task StashAsync(string? message, bool includeUntracked, CancellationToken cancellationToken = default)
        => ChangeAsync(["stash", "push", .. includeUntracked ? (string[])["--include-untracked"] : [], .. string.IsNullOrWhiteSpace(message) ? [] : (string[])["-m", message]], cancellationToken);

    public Task ApplyStashAsync(Stash stash, bool drop, CancellationToken cancellationToken = default)
        => ChangeStashAsync(stash, drop ? "pop" : "apply", cancellationToken);

    public Task DropStashAsync(Stash stash, CancellationToken cancellationToken = default) => ChangeStashAsync(stash, "drop", cancellationToken);

    async Task ChangeStashAsync(Stash stash, string verb, CancellationToken cancellationToken)
    {
        // The number may name another entry by now, when the stash changed since the graph was read.
        var result = await git.RunAsync(Root, ["rev-parse", "--verify", "--quiet", stash.Selector], cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Output.Trim() != stash.Hash)
            throw new GitException(Texts.L("StashMoved"));
        await ChangeAsync(["stash", verb, stash.Selector], cancellationToken).ConfigureAwait(false);
    }

    public Task StageAsync(IEnumerable<FileChange> files, CancellationToken cancellationToken = default)
        => ChangeAsync([Literal, "add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, Paths(files));

    public async Task UnstageAsync(IEnumerable<FileChange> files, CancellationToken cancellationToken = default)
    {
        // Before the first commit there is nothing to reset to.
        bool hasHead = (await git.RunAsync(Root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken: cancellationToken).ConfigureAwait(false)).Success;
        await ChangeAsync([Literal, .. hasHead ? (string[])["reset", "--quiet"] : ["rm", "--cached", "--quiet", "--force"], "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, Paths(files)).ConfigureAwait(false);
    }

    /// <summary>Takes one side of whole files, and stages that: also that a file is gone.</summary>
    public async Task ResolveAsync(IEnumerable<FileChange> files, bool left, CancellationToken cancellationToken = default)
    {
        var paths = files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var conflicts = (await GetConflictsAsync(cancellationToken).ConfigureAwait(false)).Where(conflict => paths.Contains(conflict.Path)).ToList();
        ConflictSide? Side(FileConflict conflict) => left ? conflict.Left : conflict.Right;
        if (conflicts.FirstOrDefault(conflict => Side(conflict) is { IsSubmodule: true }) is { } submodule)
            throw new GitException(Texts.L("SubmoduleConflict", submodule.Path));
        string kept = string.Join('\0', conflicts.Where(conflict => Side(conflict) != null).Select(conflict => conflict.Path));
        string gone = string.Join('\0', conflicts.Where(conflict => Side(conflict) == null).Select(conflict => conflict.Path));
        string[] fromInput = ["--pathspec-from-file=-", "--pathspec-file-nul"];
        if (kept.Length > 0) {
            await ChangeAsync([Literal, "checkout", left ? "--ours" : "--theirs", .. fromInput], cancellationToken, kept).ConfigureAwait(false);
            await ChangeAsync([Literal, "add", .. fromInput], cancellationToken, kept).ConfigureAwait(false);
        }
        if (gone.Length > 0)
            await ChangeAsync([Literal, "rm", "--quiet", "--force", .. fromInput], cancellationToken, gone).ConfigureAwait(false);
    }

    /// <summary>Stages, unstages or discards a part of a file's changes.</summary>
    /// <param name="patch">From <see cref="FileDiff.MakePatch"/> for the same <paramref name="change"/>. git refuses it when the
    /// file is no longer as it was.</param>
    public Task ApplyAsync(string patch, PartialChange change, CancellationToken cancellationToken = default)
        // The user's configuration may have git change the patch.
        => ChangeAsync(["-c", "apply.whitespace=nowarn", "-c", "apply.ignoreWhitespace=no", "apply", .. change == PartialChange.Discard ? (string[])[] : ["--cached"], "-"], cancellationToken, patch);

    /// <summary>Throws away changes of the working tree: what the index has is restored, and an untracked file is deleted.</summary>
    public async Task DiscardAsync(IEnumerable<FileChange> files, CancellationToken cancellationToken = default)
    {
        var all = files.Where(file => file.Area == ChangeArea.Unstaged && file.Kind != ChangeKind.Conflicted).ToList();
        var tracked = all.Where(file => file.Kind != ChangeKind.Untracked).ToList();
        if (tracked.Count > 0)
            await ChangeAsync([Literal, "checkout", "--pathspec-from-file=-", "--pathspec-file-nul"], cancellationToken, Paths(tracked)).ConfigureAwait(false);
        foreach (var chunk in all.Where(file => file.Kind == ChangeKind.Untracked).Chunk(100))
            await ChangeAsync([Literal, "clean", "--force", "--quiet", "--", .. chunk.Select(file => file.Path)], cancellationToken).ConfigureAwait(false);
    }

    static string Paths(IEnumerable<FileChange> files)
        => string.Join('\0', files.SelectMany(PathsOf).Distinct(StringComparer.Ordinal));

    public Task CommitAsync(string message, bool amend, CancellationToken cancellationToken = default)
        => ChangeAsync(["commit", "--quiet", "-F", "-", .. amend ? (string[])["--amend"] : []], cancellationToken, message);

    public Task ContinueAsync(PendingOperation operation, CancellationToken cancellationToken = default)
        // A merge is ended by its commit; --continue is the same but insists on an editor.
        => ChangeAsync(operation == PendingOperation.Merge ? ["-c", "commit.cleanup=strip", "commit", "--no-edit"] : [Verb(operation), "--continue"], cancellationToken);

    public Task AbortAsync(PendingOperation operation, CancellationToken cancellationToken = default)
        => ChangeAsync([Verb(operation), "--abort"], cancellationToken);

    static string Verb(PendingOperation operation) => operation switch {
        PendingOperation.Merge => "merge",
        PendingOperation.Rebase => "rebase",
        PendingOperation.CherryPick => "cherry-pick",
        PendingOperation.Revert => "revert",
        _ => throw new ArgumentOutOfRangeException(nameof(operation)),
    };

    async Task ChangeAsync(IEnumerable<string> arguments, CancellationToken cancellationToken, string? input = null)
    {
        await changing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            var result = await git.RunAsync(Root, arguments, readOnly: false, input, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!result.Success)
                throw new GitException(result.Problem);
        } finally {
            changing.Release();
        }
    }

    /// <summary>The remote and the branch of <c>origin/feature/x</c>; the name of a remote may have a slash too.</summary>
    public static (string Remote, string Branch)? SplitRemoteBranch(string name, IEnumerable<string> remotes)
        => remotes.Where(remote => name.StartsWith(remote + "/", StringComparison.Ordinal)).OrderByDescending(remote => remote.Length)
            .Select(remote => ((string, string)?)(remote, name[(remote.Length + 1)..])).FirstOrDefault();

    /// <summary>A name that git would take for an option must never reach its command line.</summary>
    static string Checked(string name)
        => name.Length > 0 && name[0] != '-' ? name : throw new GitException(Texts.L("InvalidName", name));

    static string Hash(string hash)
        => hash.Length >= 4 && hash.All(char.IsAsciiHexDigit) ? hash : throw new GitException("'" + hash + "' is not a commit.");
}
