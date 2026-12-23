using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class VariableSearchTests
{
    sealed record Row(string Name, params Row[] Children);

    static readonly Row[] Rows = [
        new("greeting"),
        new("numbers", new Row("[0]"), new Row("[1]", new Row("deep"))),
        new("answer"),
    ];

    static async Task<List<string>> Find(string text, int depth)
        => (await VariableSearch.FindAllAsync(Rows, row => Task.FromResult<IEnumerable<Row>>(row.Children), row => VariableSearch.Matches(text, row.Name), depth)).Select(row => row.Name).ToList();

    [Fact]
    public async Task FindAll_ReadsTheRowsUnderARow_OnlyAboveTheSearchDepth()
    {
        Assert.Empty(await Find("[1]", 1));
        Assert.Equal(["[1]"], await Find("[1]", 2));
        Assert.Empty(await Find("deep", 2));
        Assert.Equal(["deep"], await Find("deep", 3));
    }

    [Fact]
    public async Task FindAll_GivesTheMatchesInTheOrderTheWindowShowsThem()
    {
        var all = (await VariableSearch.FindAllAsync(Rows, row => Task.FromResult<IEnumerable<Row>>(row.Children), row => true, 3)).Select(row => row.Name);
        Assert.Equal(["greeting", "numbers", "[0]", "[1]", "deep", "answer"], all);
    }

    [Fact]
    public async Task FindAll_StopsAfterTheMostRowsOneSearchReads()
    {
        var many = Enumerable.Range(0, VariableSearch.MaxRows + 10).Select(i => new Row("row" + i)).ToArray();
        var found = await VariableSearch.FindAllAsync(many, row => Task.FromResult<IEnumerable<Row>>(row.Children), row => true, 1);
        Assert.Equal(VariableSearch.MaxRows, found.Count);
    }

    [Theory]
    [InlineData("HELLO", true)]
    [InlineData("string", true)]
    [InlineData("missing", false)]
    [InlineData("", false)]
    public void Matches_LooksAtTheNameValueAndTypeIgnoringCase(string text, bool expected)
        => Assert.Equal(expected, VariableSearch.Matches(text, "greeting", "\"Hello, Debugger!\"", "string"));

    [Theory]
    [InlineData(0, -1, true, -1)]
    [InlineData(3, -1, true, 0)]
    [InlineData(3, -1, false, 2)]
    [InlineData(3, 2, true, 0)]
    [InlineData(3, 0, false, 2)]
    [InlineData(3, 1, true, 2)]
    public void Next_GoesRoundAtEitherEnd(int count, int current, bool forward, int expected)
        => Assert.Equal(expected, VariableSearch.Next(count, current, forward));
}
