#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.GitAddIn.Repositories;

/// <param name="Mode">As in the index, like 100644.</param>
/// <param name="Hash">Of the content.</param>
public sealed record ConflictSide(string Mode, string Hash)
{
    /// <summary>A submodule has a commit here, not a content.</summary>
    public bool IsSubmodule => Mode == "160000";
    public bool IsText => Mode is "100644" or "100755";
}

/// <summary>
/// The versions of a file that git could not merge. Left is what git calls "ours" and Right "theirs", which in a rebase are the
/// other way round than one expects; so they are shown by their names, from <see cref="ConflictNames"/>. A side is null when it
/// has no such file.
/// </summary>
public sealed record FileConflict(string Path, ConflictSide? Left, ConflictSide? Right);

/// <summary>What the two sides are, like "main" and "feature".</summary>
public sealed record ConflictNames(string Left, string Right);

public enum MergeChoice { Left, Right, Both }

/// <summary>A conflict in the text of a file, from the line with "&lt;" to the end of the line with "&gt;", which git wrote there.</summary>
/// <param name="LeftStart">The offset after the first marker's line; the others likewise.</param>
public sealed record MarkedConflict(int Start, int LeftStart, int LeftEnd, int RightStart, int RightEnd, int End)
{
    const int MarkerLength = 7;

    /// <summary>
    /// All conflicts of a text. Three or four markers of the same length belong together, so a line of "=" in the file is none, and
    /// neither is what a merge of merges leaves in the part of the common ancestor, whose markers are longer.
    /// </summary>
    public static List<MarkedConflict> Find(string text)
    {
        var found = new List<MarkedConflict>();
        int start = -1, length = 0, leftStart = 0, leftEnd = -1, rightStart = -1;
        for (int line = 0; line < text.Length;) {
            int next = text.IndexOf('\n', line) + 1;
            if (next == 0)
                next = text.Length;
            int count = MarkerAt(text, line, next);
            char kind = text[line];
            if (count > 0 && kind == '<' && (start < 0 || count == length)) {
                // Also when one is open: that one has no end.
                (start, length, leftStart, leftEnd, rightStart) = (line, count, next, -1, -1);
            } else if (count > 0 && start >= 0 && count == length) {
                if (kind == '|' && leftEnd < 0) {
                    leftEnd = line;
                } else if (kind == '=' && rightStart < 0) {
                    if (leftEnd < 0)
                        leftEnd = line;
                    rightStart = next;
                } else if (kind == '>' && rightStart >= 0) {
                    found.Add(new MarkedConflict(start, leftStart, leftEnd, rightStart, line, next));
                    start = -1;
                }
            }
            line = next;
        }
        return found;
    }

    /// <summary>The number of characters of the marker that is the line, or 0.</summary>
    static int MarkerAt(string text, int line, int next)
    {
        char kind = text[line];
        if (kind is not ('<' or '|' or '=' or '>'))
            return 0;
        int end = line;
        while (end < next && text[end] == kind)
            end++;
        // A name may follow, but not after "=".
        return end - line >= MarkerLength && (end == next || text[end] is '\r' or '\n' || text[end] == ' ' && kind != '=') ? end - line : 0;
    }

    public string LeftOf(string text) => text[LeftStart..LeftEnd];

    public string RightOf(string text) => text[RightStart..RightEnd];

    /// <summary>What takes the place of the conflict.</summary>
    public string Resolve(string text, MergeChoice choice) => choice switch {
        MergeChoice.Left => LeftOf(text),
        MergeChoice.Right => RightOf(text),
        _ => LeftOf(text) + RightOf(text),
    };

    /// <summary>
    /// The rows of each conflict in the comparison of the two sides; an empty range at -1 for one that is not found, because it was
    /// edited. Both sides must fit at the same place, so a line that is in the file more than once does not mislead.
    /// </summary>
    public static List<(int Row, int Count)> FindRows(string text, IEnumerable<MarkedConflict> conflicts, IReadOnlyList<DiffRow> rows)
    {
        var left = new Side(rows, row => row.Old);
        var right = new Side(rows, row => row.New);
        var found = new List<(int, int)>();
        int from = 0;
        foreach (var conflict in conflicts) {
            string[] leftLines = Lines(conflict.LeftOf(text)), rightLines = Lines(conflict.RightOf(text));
            int row = Enumerable.Range(from, rows.Count - from).FirstOrDefault(i => left.HasAt(i, leftLines) && right.HasAt(i, rightLines), -1);
            if (row < 0) {
                found.Add((-1, 0));
                continue;
            }
            int end = Math.Max(left.RowAfter(row, leftLines.Length), right.RowAfter(row, rightLines.Length));
            found.Add((row, end - row));
            from = end;
        }
        return found;
    }

    static string[] Lines(string text)
        => text.Length == 0 ? [] : (text.EndsWith('\n') ? text[..^1] : text).Split('\n').Select(line => line.TrimEnd('\r')).ToArray();

    sealed class Side
    {
        readonly List<string> lines = [];
        readonly List<int> rowOfLine = [];
        // How many lines are above each row.
        readonly int[] before;

        public Side(IReadOnlyList<DiffRow> rows, Func<DiffRow, DiffLine?> lineOf)
        {
            before = new int[rows.Count];
            for (int i = 0; i < rows.Count; i++) {
                before[i] = lines.Count;
                if (lineOf(rows[i]) is { } line) {
                    lines.Add(line.Text.TrimEnd('\r'));
                    rowOfLine.Add(i);
                }
            }
        }

        public bool HasAt(int row, string[] wanted)
        {
            int start = before[row];
            if (start + wanted.Length > lines.Count)
                return false;
            for (int i = 0; i < wanted.Length; i++) {
                if (lines[start + i] != wanted[i])
                    return false;
            }
            return true;
        }

        public int RowAfter(int row, int count) => count == 0 ? row : rowOfLine[before[row] + count - 1] + 1;
    }
}
