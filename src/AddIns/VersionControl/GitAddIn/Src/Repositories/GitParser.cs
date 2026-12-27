#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>Reads the machine formats of git's commands: NUL between entries, so that any file name and any subject is safe.</summary>
public static class GitParser
{
    const char Field = '\x1f';

    /// <summary>The subject is last: it is the only field that may hold anything.</summary>
    public const string LogFormat = "--format=%H%x1f%P%x1f%at%x1f%an%x1f%ae%x1f%s";

    public static List<Commit> ParseLog(string output)
    {
        var commits = new List<Commit>();
        foreach (string entry in Entries(output)) {
            string[] fields = entry.TrimStart('\n').Split(Field, 6);
            if (fields.Length == 6)
                commits.Add(new Commit(fields[0], Words(fields[1]), fields[3], fields[4], Time(fields[2]), fields[5]));
        }
        return commits;
    }

    public const string DetailsFormat = "--format=%H%x1f%P%x1f%at%x1f%an%x1f%ae%x1f%s%x1f%ct%x1f%cn%x1f%ce%x1f%B";

    public static CommitDetails ParseDetails(string output, IReadOnlyList<FileChange> files)
    {
        string[] fields = output.TrimEnd('\0', '\n').Split(Field, 10);
        if (fields.Length != 10)
            throw new GitException("git gave no details of the commit.");
        var commit = new Commit(fields[0], Words(fields[1]), fields[3], fields[4], Time(fields[2]), fields[5]);
        return new CommitDetails(commit, fields[7], fields[8], Time(fields[6]), fields[9].TrimEnd(), files);
    }

    public const string RefFormat = "--format=%(objectname)%1f%(*objectname)%1f%(refname)%1f%(HEAD)%1f%(upstream:short)%1f%(upstream:track,nobracket)%1f%(symref)";

    /// <summary>The output of <c>ls-remote --tags</c>. An annotated tag has two lines: the tag object, then with <c>^{}</c> its commit.</summary>
    public static Dictionary<string, string> ParseRemoteTags(string output)
    {
        const string prefix = "refs/tags/", peeled = "^{}";
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            string[] fields = line.TrimEnd('\r').Split('\t');
            if (fields.Length != 2 || !fields[1].StartsWith(prefix, StringComparison.Ordinal))
                continue;
            string name = fields[1][prefix.Length..];
            if (name.EndsWith(peeled, StringComparison.Ordinal))
                tags[name[..^peeled.Length]] = fields[0];
            else
                tags.TryAdd(name, fields[0]);
        }
        return tags;
    }

    public static List<GitRef> ParseRefs(string output)
    {
        var refs = new List<GitRef>();
        foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
            string[] fields = line.TrimEnd('\r').Split(Field);
            // origin/HEAD only repeats another branch.
            if (fields.Length != 7 || fields[6].Length > 0)
                continue;
            string full = fields[2];
            RefKind kind;
            string name;
            if (full.StartsWith("refs/heads/", StringComparison.Ordinal))
                (kind, name) = (RefKind.LocalBranch, full["refs/heads/".Length..]);
            else if (full.StartsWith("refs/remotes/", StringComparison.Ordinal))
                (kind, name) = (RefKind.RemoteBranch, full["refs/remotes/".Length..]);
            else if (full.StartsWith("refs/tags/", StringComparison.Ordinal))
                (kind, name) = (RefKind.Tag, full["refs/tags/".Length..]);
            else
                continue;
            refs.Add(new GitRef(kind, name, full, fields[1].Length > 0 ? fields[1] : fields[0], fields[3] == "*",
                fields[4].Length > 0 ? fields[4] : null, fields[5].Length > 0 ? fields[5] : null));
        }
        return refs;
    }

    /// <summary>The output of <c>ls-files --unmerged</c>: a line for each version, of which 1 is the common ancestor.</summary>
    public static List<FileConflict> ParseConflicts(string output)
        => output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t', 2)).GroupBy(parts => parts[1], parts => parts[0].Split(' '))
            .Select(file => new FileConflict(file.Key, SideOf(file, "2"), SideOf(file, "3"))).ToList();

    static ConflictSide? SideOf(IEnumerable<string[]> versions, string stage)
        => versions.Where(fields => fields[2] == stage).Select(fields => new ConflictSide(fields[0], fields[1])).FirstOrDefault();

    public const string StashFormat = "--format=%gd%x1f%H%x1f%gs";

    public static List<Stash> ParseStashes(string output)
        => Entries(output).Select(entry => entry.Split(Field, 3)).Where(fields => fields.Length == 3)
            .Select(fields => new Stash(fields[0], fields[1], fields[2])).ToList();

    /// <summary><c>git status --porcelain=v2 --branch -z</c>. A file changed in the index and again in the working tree is listed twice.</summary>
    public static WorkingTree ParseStatus(string output)
    {
        string? head = null, branch = null, upstream = null;
        int ahead = 0, behind = 0;
        var changes = new List<FileChange>();
        string[] entries = output.Split('\0');
        for (int i = 0; i < entries.Length; i++) {
            string entry = entries[i];
            if (entry.StartsWith("# branch.oid ", StringComparison.Ordinal))
                head = entry[13..] is var oid && oid != "(initial)" ? oid : null;
            else if (entry.StartsWith("# branch.head ", StringComparison.Ordinal))
                branch = entry[14..] is var name && name != "(detached)" ? name : null;
            else if (entry.StartsWith("# branch.upstream ", StringComparison.Ordinal))
                upstream = entry[18..];
            else if (entry.StartsWith("# branch.ab ", StringComparison.Ordinal)) {
                string[] counts = entry[12..].Split(' ');
                ahead = int.Parse(counts[0], CultureInfo.InvariantCulture);
                behind = -int.Parse(counts[1], CultureInfo.InvariantCulture);
            } else if (entry.StartsWith("1 ", StringComparison.Ordinal)) {
                // 1 XY sub mH mI mW hH hI path
                string[] fields = entry.Split(' ', 9);
                AddTracked(changes, fields[1], fields[8], null);
            } else if (entry.StartsWith("2 ", StringComparison.Ordinal)) {
                // 2 XY sub mH mI mW hH hI Xscore path NUL origPath
                string[] fields = entry.Split(' ', 10);
                AddTracked(changes, fields[1], fields[9], ++i < entries.Length ? entries[i] : null);
            } else if (entry.StartsWith("u ", StringComparison.Ordinal))
                // u XY sub m1 m2 m3 mW h1 h2 h3 path
                changes.Add(new FileChange(ChangeKind.Conflicted, ChangeArea.Unstaged, entry.Split(' ', 11)[10]));
            else if (entry.StartsWith("? ", StringComparison.Ordinal))
                changes.Add(new FileChange(ChangeKind.Untracked, ChangeArea.Unstaged, entry[2..]));
        }
        return new WorkingTree(head, branch, upstream, ahead, behind, changes);
    }

    static void AddTracked(List<FileChange> changes, string states, string path, string? oldPath)
    {
        if (states[0] != '.')
            changes.Add(Change(states[0], ChangeArea.Staged));
        if (states[1] != '.')
            changes.Add(Change(states[1], ChangeArea.Unstaged));

        FileChange Change(char state, ChangeArea area)
        {
            var kind = Kind(state);
            return new FileChange(kind, area, path, kind is ChangeKind.Renamed or ChangeKind.Copied ? oldPath : null);
        }
    }

    /// <summary>The output of a diff with <c>--raw --numstat -z</c>: first the kinds of all files, then their line counts.</summary>
    public static List<FileChange> ParseChanges(string output)
    {
        var changes = new List<FileChange>();
        var byPath = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] entries = output.Split('\0');
        for (int i = 0; i < entries.Length; i++) {
            string entry = entries[i];
            if (entry.StartsWith(':')) {
                char state = entry[(entry.LastIndexOf(' ') + 1)..][0];
                string? oldPath = state is 'R' or 'C' ? entries[++i] : null;
                string path = entries[++i];
                byPath[path] = changes.Count;
                changes.Add(new FileChange(Kind(state), ChangeArea.Committed, path, oldPath));
            } else if (entry.Split('\t', 3) is { Length: 3 } counts) {
                string path = counts[2];
                if (path.Length == 0) {
                    path = entries[i + 2];
                    i += 2;
                }
                if (byPath.TryGetValue(path, out int index))
                    changes[index] = changes[index] with { Added = Count(counts[0]), Removed = Count(counts[1]) };
            }
        }
        return changes;

        static int? Count(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : null;
    }

    static ChangeKind Kind(char state) => state switch {
        'A' => ChangeKind.Added,
        'D' => ChangeKind.Deleted,
        'R' => ChangeKind.Renamed,
        'C' => ChangeKind.Copied,
        'T' => ChangeKind.TypeChanged,
        'U' => ChangeKind.Conflicted,
        _ => ChangeKind.Modified,
    };

    public static IEnumerable<string> Entries(string output) => output.Split('\0', StringSplitOptions.RemoveEmptyEntries);

    static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    static DateTimeOffset Time(string seconds)
        => long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value) && value is > -62135596800 and < 253402300800
            ? DateTimeOffset.FromUnixTimeSeconds(value) : DateTimeOffset.UnixEpoch;
}
