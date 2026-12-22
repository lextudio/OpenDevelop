using System.Collections.Generic;
using System.Linq;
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

    static List<string> Find(string text, int depth)
        => VariableSearch.FindAll(Rows, row => row.Children, row => VariableSearch.Matches(text, row.Name), depth).Select(row => row.Name).ToList();

    [Fact]
    public void FindAll_ReadsTheRowsUnderARow_OnlyAboveTheSearchDepth()
    {
        Assert.Empty(Find("[1]", 1));
        Assert.Equal(["[1]"], Find("[1]", 2));
        Assert.Empty(Find("deep", 2));
        Assert.Equal(["deep"], Find("deep", 3));
    }

    [Fact]
    public void FindAll_GivesTheMatchesInTheOrderTheWindowShowsThem()
    {
        var all = VariableSearch.FindAll(Rows, row => row.Children, row => true, 3).Select(row => row.Name);
        Assert.Equal(["greeting", "numbers", "[0]", "[1]", "deep", "answer"], all);
    }

    [Fact]
    public void FindAll_StopsAfterTheMostRowsOneSearchReads()
    {
        var many = Enumerable.Range(0, VariableSearch.MaxRows + 10).Select(i => new Row("row" + i)).ToArray();
        var found = VariableSearch.FindAll(many, row => row.Children, row => true, 1);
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
