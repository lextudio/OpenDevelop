#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ICSharpCode.GitAddIn.Repositories;

/// <param name="Number">Counted from 1.</param>
/// <param name="Text">Without the line feed, but with a carriage return if there is one.</param>
/// <param name="IsOpen">The last line of a file that does not end with a line feed.</param>
public sealed record DiffLine(int Number, string Text, bool IsOpen);

/// <summary>A line of the old file beside one of the new. In an unchanged row they are the same; one of them may be missing.</summary>
/// <param name="Block">The number of the block of changed rows it is in, from 0; -1 when it is not changed.</param>
public sealed record DiffRow(DiffLine? Old, DiffLine? New, int Block)
{
    public bool IsChanged => Block >= 0;
}

/// <summary>What to do with a part of the changes of a file.</summary>
public enum PartialChange { Stage, Unstage, Discard }

/// <summary>
/// The whole of a file before and after, side by side, read from git's diff with all lines as context. It can also write a patch
/// for some of the changed rows, which is how a part of a file is staged.
/// </summary>
public sealed class FileDiff
{
    const int Context = 3;
    /// <summary>The mode of a submodule, whose one line is made up by git.</summary>
    const string Submodule = "160000";

    // The paths as in the lines "---" and "+++", quoted by git if need be; null for a file that does not exist on that side.
    string? oldPath, newPath;
    string mode = "100644";

    FileDiff() { }

    public IReadOnlyList<DiffRow> Rows { get; private set; } = [];

    public int BlockCount { get; private set; }

    /// <summary>It is a file, and all its text could be read as UTF-8, so a patch of it is the same bytes again.</summary>
    public bool CanBeSplit { get; private set; }

    /// <returns>Null when there are no lines to compare: a binary file, or only another name or mode.</returns>
    public static FileDiff? Parse(string text)
    {
        var diff = new FileDiff();
        var rows = new List<DiffRow>();
        List<DiffLine> removed = [], added = [];
        int oldNumber = 0, newNumber = 0, oldLeft = 0, newLeft = 0;
        bool inHunk = false;
        char last = ' ';

        void EndBlock()
        {
            if (removed.Count + added.Count == 0)
                return;
            for (int i = 0; i < Math.Max(removed.Count, added.Count); i++)
                rows.Add(new DiffRow(removed.ElementAtOrDefault(i), added.ElementAtOrDefault(i), diff.BlockCount));
            diff.BlockCount++;
            removed.Clear();
            added.Clear();
        }

        string[] lines = text.Split('\n');
        foreach (string line in lines) {
            // The counts of the hunk tell where it ends; its lines may look like anything.
            if (inHunk && (oldLeft > 0 || newLeft > 0)) {
                // With diff.suppressBlankEmpty an empty line of context has no space.
                char kind = line.Length == 0 ? ' ' : line[0];
                string content = line.Length == 0 ? "" : line[1..];
                if (kind == '\\') {
                    MarkOpen(last);
                    continue;
                }
                last = kind;
                if (kind == '-') {
                    // git gives the removed lines of a block first.
                    if (added.Count > 0)
                        EndBlock();
                    removed.Add(new DiffLine(oldNumber++, content, false));
                    oldLeft--;
                } else if (kind == '+') {
                    added.Add(new DiffLine(newNumber++, content, false));
                    newLeft--;
                } else {
                    EndBlock();
                    rows.Add(new DiffRow(new DiffLine(oldNumber++, content, false), new DiffLine(newNumber++, content, false), -1));
                    oldLeft--;
                    newLeft--;
                }
            } else if (line.StartsWith("@@ -", StringComparison.Ordinal)) {
                EndBlock();
                string[] ranges = line.Split(' ');
                (oldNumber, oldLeft) = Range(ranges[1]);
                (newNumber, newLeft) = Range(ranges[2]);
                inHunk = true;
            } else if (inHunk) {
                if (line.StartsWith('\\'))
                    MarkOpen(last);
            } else if (line.StartsWith("index ", StringComparison.Ordinal)) {
                if (line.TrimEnd('\r').EndsWith(" " + Submodule, StringComparison.Ordinal))
                    diff.mode = Submodule;
            } else if (line.StartsWith("--- ", StringComparison.Ordinal)) {
                diff.oldPath = PathOf(line);
            } else if (line.StartsWith("+++ ", StringComparison.Ordinal)) {
                diff.newPath = PathOf(line);
            } else if (line.StartsWith("new file mode ", StringComparison.Ordinal) || line.StartsWith("deleted file mode ", StringComparison.Ordinal)) {
                diff.mode = line[(line.LastIndexOf(' ') + 1)..].TrimEnd('\r');
            }
        }
        EndBlock();
        diff.Rows = rows;
        diff.CanBeSplit = !text.Contains('\uFFFD') && diff.mode != Submodule;
        return inHunk ? diff : null;

        void MarkOpen(char kind)
        {
            if (kind == '-') {
                removed[^1] = removed[^1] with { IsOpen = true };
            } else if (kind == '+') {
                added[^1] = added[^1] with { IsOpen = true };
            } else {
                rows[^1] = rows[^1] with { Old = rows[^1].Old! with { IsOpen = true }, New = rows[^1].New! with { IsOpen = true } };
            }
        }
    }

    static (int Start, int Count) Range(string text)
    {
        string[] numbers = text[1..].Split(',');
        return (int.Parse(numbers[0]), numbers.Length > 1 ? int.Parse(numbers[1]) : 1);
    }

    /// <summary>Without "a/" or "b/"; git puts a tab after a path with a space.</summary>
    static string? PathOf(string line)
    {
        string path = line[4..].TrimEnd('\t', '\r');
        return path == "/dev/null" ? null : path[0] == '"' ? "\"" + path[3..] : path[2..];
    }

    static string WithPrefix(char prefix, string path) => path[0] == '"' ? "\"" + prefix + "/" + path[1..] : prefix + "/" + path + (path.Contains(' ') ? "\t" : "");

    /// <summary>
    /// A patch that does or undoes only some of the changes. To stage, it starts from the old side, which is the index, and makes
    /// the chosen rows new. To unstage or discard, it starts from the new side, and makes them old.
    /// </summary>
    /// <param name="chosen">Indexes of <see cref="Rows"/>; unchanged rows do not matter.</param>
    /// <returns>Null when no changed row is chosen.</returns>
    public string? MakePatch(IReadOnlySet<int> chosen, PartialChange change)
    {
        bool forward = change == PartialChange.Stage;
        var lines = new List<(char Kind, string Text, bool IsOpen)>();
        bool any = false;
        for (int i = 0; i < Rows.Count; i++) {
            var row = Rows[i];
            var (from, to) = forward ? (row.Old, row.New) : (row.New, row.Old);
            if (!row.IsChanged || !chosen.Contains(i)) {
                if (from != null)
                    lines.Add((' ', from.Text, from.IsOpen));
                continue;
            }
            any = true;
            if (from != null)
                lines.Add(('-', from.Text, from.IsOpen));
            if (to != null)
                lines.Add(('+', to.Text, to.IsOpen));
        }
        if (!any)
            return null;

        // Only the last line of the result may lack its line feed; with a part of the changes another line may now follow it.
        int end = lines.FindLastIndex(line => line.Kind != '-');
        for (int i = 0; i < end; i++) {
            var (kind, text, isOpen) = lines[i];
            if (!isOpen || kind == '-')
                continue;
            if (kind == '+') {
                lines[i] = ('+', text, false);
            } else {
                lines[i] = ('-', text, true);
                lines.Insert(i + 1, ('+', text, false));
                end++;
            }
        }

        string? fromPath = forward ? oldPath : newPath;
        string path = fromPath ?? (forward ? newPath : oldPath)!;
        var patch = new StringBuilder();
        // One that git must not take for a rename: the file has the name of the side it starts from.
        patch.Append("diff --git ").Append(WithPrefix('a', path).TrimEnd('\t')).Append(' ').Append(WithPrefix('b', path).TrimEnd('\t')).Append('\n');
        if (fromPath == null)
            patch.Append("new file mode ").Append(mode).Append('\n');
        patch.Append("--- ").Append(fromPath == null ? "/dev/null" : WithPrefix('a', path)).Append('\n');
        patch.Append("+++ ").Append(WithPrefix('b', path)).Append('\n');
        AppendHunks(patch, lines);
        return patch.ToString();
    }

    static void AppendHunks(StringBuilder patch, List<(char Kind, string Text, bool IsOpen)> lines)
    {
        int oldLine = 1, newLine = 1, position = 0;
        while (true) {
            int first = lines.FindIndex(position, line => line.Kind != ' ');
            if (first < 0)
                return;
            int start = Math.Max(position, first - Context), stop = first + 1;
            // Changes with little between them are in one hunk.
            for (int i = stop; i < lines.Count && i <= stop + 2 * Context; i++)
                if (lines[i].Kind != ' ')
                    stop = i + 1;
            stop = Math.Min(lines.Count, stop + Context);
            oldLine += start - position;
            newLine += start - position;
            var hunk = lines.GetRange(start, stop - start);
            int oldCount = hunk.Count(line => line.Kind != '+'), newCount = hunk.Count(line => line.Kind != '-');
            // An empty side is counted from the line before it.
            patch.Append("@@ -").Append(oldCount == 0 ? oldLine - 1 : oldLine).Append(',').Append(oldCount)
                .Append(" +").Append(newCount == 0 ? newLine - 1 : newLine).Append(',').Append(newCount).Append(" @@\n");
            foreach (var (kind, text, isOpen) in hunk) {
                patch.Append(kind).Append(text).Append('\n');
                if (isOpen)
                    patch.Append("\\ No newline at end of file\n");
            }
            oldLine += oldCount;
            newLine += newCount;
            position = stop;
        }
    }

    /// <summary>The part of a changed row's two texts that differs, without what they have in common at the start and the end.</summary>
    public static (int Start, int OldEnd, int NewEnd) FindDifference(string old, string @new)
    {
        int start = 0, common = Math.Min(old.Length, @new.Length);
        while (start < common && old[start] == @new[start])
            start++;
        int end = 0;
        while (end < common - start && old[^(end + 1)] == @new[^(end + 1)])
            end++;
        return (start, old.Length - end, @new.Length - end);
    }
}
