using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ICSharpCode.ILSpy.Controls.TreeView;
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

    [Fact]
    public void The_search_bar_is_there_only_while_it_is_used()
        => WpfTestChild.Run("-method", "*VariableSearchChildTests.The_search_bar_is_there_only_while_it_is_used");
}

public sealed class VariableSearchChildTests
{
    [UIFact]
    public void The_search_bar_is_there_only_while_it_is_used()
    {
        if (Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
            Assert.Skip("Run only by VariableSearchTests in a fresh process.");
        var tree = new SharpTreeView();
        var panel = VariableSearchBar.Wrap(tree, out var bar);
        void Layout()
        {
            panel.Measure(new Size(300, 200));
            panel.Arrange(new Rect(0, 0, 300, 200));
            panel.UpdateLayout();
        }

        Layout();
        Assert.Equal(200, tree.ActualHeight);

        Assert.IsType<MenuItem>(Assert.Single(panel.ContextMenu.Items)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Layout();
        Assert.InRange(tree.ActualHeight, 100, 190);
        bar.Children.OfType<TextBox>().Single().Text = "name";

        bar.Children.OfType<Button>().First().RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout();
        Assert.Equal(200, tree.ActualHeight);
        Assert.Equal("", bar.Children.OfType<TextBox>().Single().Text);
    }
}
