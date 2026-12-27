#nullable enable
using System;
using System.Collections.Generic;

namespace ICSharpCode.GitAddIn.Repositories;

public enum RefKind { LocalBranch, RemoteBranch, Tag }

/// <summary>A branch or tag, and the commit it leads to (for an annotated tag the commit, not the tag object).</summary>
public sealed record GitRef(RefKind Kind, string Name, string FullName, string Commit, bool IsCurrent = false, string? Upstream = null, string? Track = null);

public sealed record Commit(string Hash, IReadOnlyList<string> Parents, string Author, string Email, DateTimeOffset Date, string Subject)
{
    public bool IsMerge => Parents.Count > 1;
}

/// <summary>An entry of the stash. The selector (<c>stash@{0}</c>) moves when entries are added or dropped; the hash does not.</summary>
public sealed record Stash(string Selector, string Hash, string Message);

public enum ChangeKind { Modified, Added, Deleted, Renamed, Copied, TypeChanged, Untracked, Conflicted }

/// <summary>Where a changed file is: between two commits, in the index, or in the working tree.</summary>
public enum ChangeArea { Committed, Staged, Unstaged }

/// <param name="Added">Added lines; null when unknown, and for a binary file.</param>
public sealed record FileChange(ChangeKind Kind, ChangeArea Area, string Path, string? OldPath = null, int? Added = null, int? Removed = null);

/// <summary>An operation that stopped half-way, for conflicts mostly, and waits for the user.</summary>
public enum PendingOperation { None, Merge, Rebase, CherryPick, Revert }

public sealed record WorkingTree(string? Head, string? Branch, string? Upstream, int Ahead, int Behind, IReadOnlyList<FileChange> Changes)
{
    public bool IsDetached => Head != null && Branch == null;
}

public sealed record CommitDetails(Commit Commit, string Committer, string CommitterEmail, DateTimeOffset CommitDate, string Message, IReadOnlyList<FileChange> Files);

public sealed record LoadOptions(int MaxCount = 300, bool ShowRemoteBranches = true, string? OnlyRef = null);

/// <summary>What the graph shows of a repository at one moment.</summary>
public sealed record RepositorySnapshot(
    WorkingTree WorkingTree,
    IReadOnlyList<Commit> Commits,
    bool HasMore,
    IReadOnlyList<GitRef> Refs,
    IReadOnlyList<Stash> Stashes,
    IReadOnlyList<string> Remotes,
    PendingOperation Pending);
