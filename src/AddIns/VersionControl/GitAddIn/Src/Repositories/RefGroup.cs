#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.GitAddIn.Repositories;

/// <param name="Tags">The commit of each tag; null when the remote has not told.</param>
public sealed record RemoteTags(string Remote, IReadOnlyDictionary<string, string>? Tags);

/// <param name="Text">What is shown.</param>
/// <param name="Ref">What it stands for: a remote branch, or the tag itself.</param>
public sealed record RefPart(string Text, GitRef Ref);

/// <param name="Key">Of a text in <see cref="Texts"/>.</param>
public sealed record RefNote(string Key, IReadOnlyList<string> Remotes);

/// <summary>
/// What is shown as one badge: a branch or tag, and the remotes that have it too. "main" and "origin/main" say little more than
/// "main" when they are on the same commit, so the badge is "main | origin". For a tag it is the same, and "v1.0 | ↑" is a tag
/// that no remote has. A tag without a part is one of which that is not known.
/// </summary>
/// <param name="Notes">Of a tag: on which remotes it is and is not. Empty in a repository without remotes.</param>
public sealed record RefGroup(GitRef Ref, IReadOnlyList<RefPart> Parts, IReadOnlyList<RefNote> Notes)
{
    public const string NotPushed = "↑";

    /// <param name="refs">Those on one commit.</param>
    /// <param name="remotes">What the remotes told of their tags.</param>
    public static List<RefGroup> Of(IReadOnlyList<GitRef> refs, IReadOnlyList<RemoteTags> remotes)
    {
        var locals = refs.Where(reference => reference.Kind == RefKind.LocalBranch).ToList();
        // The branch that follows it comes before one that only has its name.
        var owners = refs.Where(reference => reference.Kind == RefKind.RemoteBranch).ToLookup(remote =>
            locals.Find(local => local.Upstream == remote.Name && HasNameOf(remote, local)) ?? locals.Find(local => local.Upstream == remote.Name)
            ?? locals.Find(local => HasNameOf(remote, local)));
        return refs.Where(reference => reference.Kind != RefKind.RemoteBranch || owners[null].Contains(reference))
            .OrderByDescending(reference => reference.IsCurrent).ThenBy(reference => reference.Kind)
            .Select(reference => reference.Kind switch {
                RefKind.LocalBranch => new RefGroup(reference, owners[reference].Select(remote => new RefPart(LabelOf(remote, reference), remote)).ToList(), []),
                RefKind.Tag => OfTag(reference, remotes),
                _ => new RefGroup(reference, [], []),
            }).ToList();
    }

    static RefGroup OfTag(GitRef tag, IReadOnlyList<RemoteTags> remotes)
    {
        var parts = new List<RefPart>();
        List<string> same = [], other = [], missing = [], unknown = [];
        foreach (var (remote, tags) in remotes) {
            if (tags == null) {
                unknown.Add(remote);
            } else if (!tags.TryGetValue(tag.Name, out string? commit)) {
                missing.Add(remote);
            } else if (commit == tag.Commit) {
                same.Add(remote);
                parts.Add(new RefPart(remote, tag));
            } else {
                other.Add(remote);
                parts.Add(new RefPart(remote + " ≠", tag));
            }
        }
        if (parts.Count == 0 && missing.Count > 0 && unknown.Count == 0)
            parts.Add(new RefPart(NotPushed, tag));
        var notes = new RefNote[] { new("TagPushed", same), new("TagElsewhere", other), new("TagNotPushed", missing), new("TagUnknown", unknown) };
        return new RefGroup(tag, parts, notes.Where(note => note.Remotes.Count > 0).ToList());
    }

    /// <summary>The remote alone when the branch has the same name there, or else the whole name.</summary>
    static string LabelOf(GitRef remote, GitRef local) => HasNameOf(remote, local) ? remote.Name[..remote.Name.IndexOf('/')] : remote.Name;

    static bool HasNameOf(GitRef remote, GitRef local)
        => remote.Name.IndexOf('/') is > 0 and var slash && remote.Name.AsSpan(slash + 1).SequenceEqual(local.Name);
}
