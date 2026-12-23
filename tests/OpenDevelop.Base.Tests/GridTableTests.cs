using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.Visualizers.GridVisualizer;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class GridTableTests
{
    static DapVariableInfo V(string name, string value, int reference = 0) => new() { Name = name, Value = value, Type = "T", VariablesReference = reference };

    [Fact]
    public async Task Build_GivesARowPerItemAndAColumnPerMember()
    {
        var children = new Dictionary<int, DapVariableInfo[]> {
            [1] = [V("Name", "\"Ada\""), V("Age", "36"), V("Raw View", "", 9)],
            [2] = [V("Name", "\"Linus\""), V("Email", "\"l@x\"")],
        };
        var table = await GridTable.BuildAsync([V("[0]", "{Person}", 1), V("[1]", "{Person}", 2), V("Raw View", "", 9)], r => Task.FromResult<IEnumerable<DapVariableInfo>>(children[r]));

        Assert.True(table.IsCollection);
        Assert.Equal(["Index", "Name", "Age", "Email"], table.Columns.Select(c => c.Key));
        Assert.Equal(["[0]", "\"Ada\"", "36", ""], table.Rows[0]);
        Assert.Equal(["[1]", "\"Linus\"", "", "\"l@x\""], table.Rows[1]);
    }

    [Fact]
    public async Task Build_ReadsRangesAndResultsInPlace_AndStopsAtTheMostRows()
    {
        var children = new Dictionary<int, DapVariableInfo[]> {
            [5] = [V("[0..1]", "", 6), V("[2..2]", "", 7)],
            [6] = [V("[0]", "1"), V("[1]", "3")],
            [7] = [V("[2]", "5")],
        };
        var table = await GridTable.BuildAsync([V("Raw View", "", 9), V("Results", "", 5)], r => Task.FromResult<IEnumerable<DapVariableInfo>>(children[r]));
        Assert.Equal(["Index", "Value"], table.Columns.Select(c => c.Key));
        Assert.Equal(["1", "3", "5"], table.Rows.Select(row => row[1]));
        Assert.False(table.Truncated);

        var cut = await GridTable.BuildAsync([V("Results", "", 5)], r => Task.FromResult<IEnumerable<DapVariableInfo>>(children[r]), maxRows: 2);
        Assert.Equal(2, cut.Rows.Count);
        Assert.True(cut.Truncated);
    }

    [Fact]
    public async Task Build_ListsTheMembersOfAValueThatIsNoCollection()
    {
        var table = await GridTable.BuildAsync([V("Key", "\"a\""), V("Value", "1")], _ => Task.FromResult<IEnumerable<DapVariableInfo>>([]));
        Assert.False(table.IsCollection);
        Assert.Equal(["Name", "Value", "Type"], table.Columns.Select(c => c.Key));
        Assert.Equal(["Key", "\"a\"", "T"], table.Rows[0]);
    }

    [Fact]
    public void ToCsv_QuotesCellsWithCommasQuotesAndLineBreaks()
        => Assert.Equal("Name,Value\r\n[0],\"\"\"a, b\"\"\"\r\n[1],\"x\ny\"\r\n",
            GridTable.ToCsv(["Name", "Value"], [["[0]", "\"a, b\""], ["[1]", "x\ny"]]));

    [Fact]
    public void CompareCells_SortsNumbersAsNumbers()
    {
        Assert.True(GridTable.CompareCells("9", "10") < 0);
        Assert.True(GridTable.CompareCells("b", "A") > 0);
    }

    [Fact]
    public void RowMatches_LooksInEveryCellIgnoringCase()
    {
        Assert.True(GridTable.RowMatches(["[0]", "\"Linus\""], "linus"));
        Assert.False(GridTable.RowMatches(["[0]", "\"Ada\""], "linus"));
        Assert.True(GridTable.RowMatches(["[0]"], " "));
    }
}
