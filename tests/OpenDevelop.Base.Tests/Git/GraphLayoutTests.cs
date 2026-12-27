using ICSharpCode.GitAddIn.Repositories;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class GraphLayoutTests
{
    static Commit C(string hash, params string[] parents) => new(hash, parents, "A", "a@b", DateTimeOffset.UnixEpoch, hash);

    static string Lines(GraphRow row, bool upper)
        => string.Join(" ", row.Segments.Where(s => s.Upper == upper).Select(s => s.From + ">" + s.To).Order());

    [Fact]
    public void LinearHistory_StaysInOneColumnAndColor()
    {
        var rows = GraphLayout.Compute([C("c", "b"), C("b", "a"), C("a")]);
        Assert.All(rows, row => Assert.Equal((0, 0, 1), (row.Column, row.Color, row.Width)));
        Assert.Equal(("", "0>0"), (Lines(rows[0], true), Lines(rows[0], false)));
        Assert.Equal(("0>0", ""), (Lines(rows[2], true), Lines(rows[2], false)));
    }

    [Fact]
    public void Merge_OpensALaneThatEndsAtTheForkPoint()
    {
        // m merges f into the main line; both start at a.
        var rows = GraphLayout.Compute([C("m", "b", "f"), C("f", "a"), C("b", "a"), C("a")]);
        Assert.Equal([0, 1, 0, 0], rows.Select(row => row.Column));
        Assert.Equal("0>0 0>1", Lines(rows[0], false));
        Assert.Equal("0>0 1>1", Lines(rows[1], true));
        Assert.Equal("0>0 1>0", Lines(rows[3], true));
        Assert.Equal("", Lines(rows[3], false));
        Assert.NotEqual(rows[0].Color, rows[1].Color);
        Assert.Equal(rows[0].Color, rows[3].Color);
    }

    [Fact]
    public void SecondParentThatIsAlreadyAwaited_JoinsItsLane()
    {
        var rows = GraphLayout.Compute([C("x", "a"), C("m", "b", "a"), C("b", "a"), C("a")]);
        Assert.Equal("0>0 1>0 1>1", Lines(rows[1], false));
        Assert.Equal(2, rows.Max(row => row.Width));
    }

    [Fact]
    public void FreedColumn_IsUsedAgain()
    {
        var rows = GraphLayout.Compute([C("a2", "a1"), C("b1"), C("c1"), C("a1")]);
        Assert.Equal([0, 1, 1, 0], rows.Select(row => row.Column));
        Assert.Equal(3, rows.Select(row => row.Color).Distinct().Count());
    }

    [Fact]
    public void UncommittedChanges_LeadToHeadWithADashedLine()
    {
        var rows = GraphLayout.Compute([C(GraphLayout.Uncommitted, "b"), C("x", "b"), C("b")]);
        Assert.True(Assert.Single(rows[0].Segments).Dashed);
        Assert.All(rows[1].Segments.Where(s => s.From == 0), s => Assert.True(s.Dashed));
        Assert.Single(rows[2].Segments, s => s.Dashed);
    }

    [Fact]
    public void EveryLineThatLeavesARow_EntersTheNext()
    {
        var random = new Random(7);
        var commits = Enumerable.Range(0, 400).Select(i => C(i.ToString(),
            Enumerable.Range(0, random.Next(0, 4)).Select(_ => i + random.Next(1, 12)).Where(p => p < 400).Select(p => p.ToString()).ToArray())).ToList();
        var rows = GraphLayout.Compute(commits);
        for (int i = 1; i < rows.Count; i++) {
            Assert.Equal(rows[i - 1].Segments.Where(s => !s.Upper).Select(s => s.To).Distinct().Order(),
                rows[i].Segments.Where(s => s.Upper).Select(s => s.From).Distinct().Order());
            Assert.All(rows[i].Segments, s => Assert.True(s.From < rows[i].Width && s.To < rows[i].Width));
        }
    }
}
