using System.Linq;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class StackTraceParserTests
{
    [Fact]
    public void Parse_ReadsTheFramesOfAnExceptionAndKeepsTheOtherLines()
    {
        var lines = StackTraceParser.Parse(
            "System.InvalidOperationException: Sequence contains no elements\r\n" +
            "   at System.Linq.ThrowHelper.ThrowNoElementsException()\r\n" +
            "   at App.Orders.Total(IEnumerable`1 items) in C:\\src\\App\\Orders.cs:line 42\r\n" +
            "--- End of stack trace from previous location ---\r\n" +
            "   at App.Program.Main(String[] args) in /home/runner/work/app/src/Program.cs:line 7\r\n");

        Assert.Equal(5, lines.Count);
        Assert.False(lines[0].IsFrame);
        Assert.Equal("System.InvalidOperationException: Sequence contains no elements", lines[0].Text);

        Assert.True(lines[1].IsFrame);
        Assert.Equal(("System.Linq.ThrowHelper", "ThrowNoElementsException"), (lines[1].TypeName, lines[1].MethodName));
        Assert.Null(lines[1].File);

        Assert.Equal(("App.Orders", "Total"), (lines[2].TypeName, lines[2].MethodName));
        Assert.Equal(@"C:\src\App\Orders.cs", lines[2].File);
        Assert.Equal(42, lines[2].Line);

        Assert.False(lines[3].IsFrame);
        Assert.Equal("/home/runner/work/app/src/Program.cs", lines[4].File);
        Assert.Equal(7, lines[4].Line);
    }

    [Fact]
    public void Parse_ReadsATranslatedStackTrace()
    {
        var line = StackTraceParser.Parse("   在 App.Program.Main(String[] args) 位置 D:\\App\\Program.cs:行号 12").Single();
        Assert.Equal(("App.Program", "Main"), (line.TypeName, line.MethodName));
        Assert.Equal(@"D:\App\Program.cs", line.File);
        Assert.Equal(12, line.Line);
    }

    [Theory]
    [InlineData("App.Program.<Main>d__0.MoveNext", "App.Program", "Main")]
    [InlineData("App.Program.<>c.<Main>b__0_0", "App.Program", "Main")]
    [InlineData("App.Program.<>c__DisplayClass0_0.<Run>b__1", "App.Program", "Run")]
    [InlineData("App.Program.<Main>g__Local|0_0", "App.Program", "Local")]
    [InlineData("App.Cache`1.Get[TKey]", "App.Cache`1", "Get")]
    [InlineData("App.Outer+Inner.Work", "App.Outer.Inner", "Work")]
    public void SplitMethod_MapsTheCompilersNamesBackToTheMethod(string method, string type, string name)
        => Assert.Equal((type, name), StackTraceParser.SplitMethod(method));
}
