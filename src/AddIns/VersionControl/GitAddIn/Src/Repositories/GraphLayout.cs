#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace ICSharpCode.GitAddIn.Repositories;

/// <summary>A line in one half of a row: from its top edge to the middle, or from the middle to its bottom edge.</summary>
/// <param name="Color">A running number; the view takes it modulo its palette.</param>
/// <param name="Dashed">Leads to the uncommitted changes, which are no commit yet.</param>
public readonly record struct GraphSegment(int From, int To, int Color, bool Upper, bool Dashed);

/// <param name="Column">The column of the commit's dot.</param>
/// <param name="Width">The number of columns the row uses.</param>
public sealed record GraphRow(int Column, int Color, IReadOnlyList<GraphSegment> Segments, int Width);

/// <summary>
/// Gives each commit a column and draws the lines between them, going down once from the newest. A lane is a column that is
/// waiting for a commit: the parent of one above. A commit sits in the leftmost lane that waits for it and all the others that
/// do end there; its first parent takes over its lane, so a branch stays straight and keeps its color, and each other
/// parent joins the lane that already waits for it or opens one in the first free column. Children must come before parents.
/// </summary>
public static class GraphLayout
{
    /// <summary>The uncommitted changes, as the hash of a commit.</summary>
    public const string Uncommitted = "";

    sealed record Lane(string Awaited, int Color, bool Dashed);

    public static List<GraphRow> Compute(IEnumerable<Commit> commits)
    {
        var rows = new List<GraphRow>();
        var lanes = new List<Lane?>();
        int nextColor = 0;
        foreach (var commit in commits) {
            var segments = new List<GraphSegment>();
            int column = lanes.FindIndex(lane => lane?.Awaited == commit.Hash);
            int color = column >= 0 ? lanes[column]!.Color : nextColor++;
            if (column < 0)
                column = FirstFree(lanes);
            int width = Math.Max(lanes.Count, column + 1);

            for (int i = 0; i < lanes.Count; i++) {
                if (lanes[i] is not { } lane)
                    continue;
                bool endsHere = lane.Awaited == commit.Hash;
                segments.Add(new GraphSegment(i, endsHere ? column : i, lane.Color, true, lane.Dashed));
                if (endsHere)
                    lanes[i] = null;
                else
                    segments.Add(new GraphSegment(i, i, lane.Color, false, lane.Dashed));
            }

            bool first = true;
            foreach (string parent in commit.Parents.Distinct()) {
                int target;
                if (first) {
                    target = column;
                    Put(lanes, column, new Lane(parent, color, commit.Hash == Uncommitted));
                } else {
                    target = lanes.FindIndex(lane => lane?.Awaited == parent);
                    if (target < 0) {
                        target = FirstFree(lanes);
                        Put(lanes, target, new Lane(parent, nextColor++, false));
                    }
                }
                segments.Add(new GraphSegment(column, target, lanes[target]!.Color, false, first && commit.Hash == Uncommitted));
                width = Math.Max(width, target + 1);
                first = false;
            }
            while (lanes.Count > 0 && lanes[^1] == null)
                lanes.RemoveAt(lanes.Count - 1);
            rows.Add(new GraphRow(column, color, segments, width));
        }
        return rows;
    }

    static int FirstFree(List<Lane?> lanes) => lanes.IndexOf(null) is >= 0 and var free ? free : lanes.Count;

    static void Put(List<Lane?> lanes, int index, Lane lane)
    {
        while (lanes.Count <= index)
            lanes.Add(null);
        lanes[index] = lane;
    }
}
