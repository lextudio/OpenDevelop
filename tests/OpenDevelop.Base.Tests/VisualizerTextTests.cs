using Debugger.AddIn.Visualizers;
using Debugger.AddIn.Visualizers.JsonVisualizer;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Visualizers read string values from the quoted C# literals the debugger lists.
public sealed class VisualizerTextTests
{
	[Theory]
	[InlineData("\"plain\"", "plain")]
	[InlineData("\"say \\\"hi\\\"\"", "say \"hi\"")]
	[InlineData("\"a\\\\b\\nc\\td\"", "a\\b\nc\td")]
	[InlineData("\"\\u00e9\\U0001F600\"", "é😀")]
	[InlineData("\"\"", "")]
	[InlineData("42", "42")]
	[InlineData("null", "null")]
	[InlineData("\"", "\"")]
	public void Unquote_DecodesTheLiteral_AndLeavesOtherValues(string value, string expected)
		=> Assert.Equal(expected, CSharpLiteral.Unquote(value));

	[Theory]
	[InlineData("{\"a\":1}", true)]
	[InlineData(" [1, 2] ", true)]
	[InlineData("{\"a\":1,}", true)]
	[InlineData("{not json}", false)]
	[InlineData("42", false)]
	[InlineData("\"text\"", false)]
	[InlineData("", false)]
	public void IsJson_TakesObjectsAndArraysThatParse(string text, bool expected)
		=> Assert.Equal(expected, JsonVisualizerWindow.IsJson(text));

	[Theory]
	[InlineData("<!DOCTYPE html><html></html>", true)]
	[InlineData("\n<!-- page --> <DIV class='a'>x</DIV>", true)]
	[InlineData("<br/>", true)]
	[InlineData("<p>x</p>", true)]
	[InlineData("<root><p>x</p></root>", false)]
	[InlineData("<person>x</person>", false)]
	[InlineData("<?xml version=\"1.0\"?><a/>", false)]
	[InlineData("a <b>c</b>", false)]
	[InlineData("", false)]
	public void IsHtml_TakesTextThatStartsAsHtmlDoes(string text, bool expected)
		=> Assert.Equal(expected, HtmlVisualizerDescriptor.IsHtml(text));

	[Fact(Timeout = 10_000)]
	public async System.Threading.Tasks.Task IsHtml_IsQuickAfterManyComments()
		=> Assert.False(await System.Threading.Tasks.Task.Run(() => HtmlVisualizerDescriptor.IsHtml(string.Concat(System.Linq.Enumerable.Repeat("<!-- note -->\n", 500)) + "<root/>")));
}
