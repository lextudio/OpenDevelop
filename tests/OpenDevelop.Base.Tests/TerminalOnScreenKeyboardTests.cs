using System.Windows.Automation.Text;
using System.Windows.Input;
using OpenDevelop.Terminal;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the terminal adds for on-screen keyboards: the waiting Ctrl and Alt of its key row, and its text for UI Automation.</summary>
public sealed class TerminalOnScreenKeyboardTests
{
	[Theory]
	[InlineData(ModifierKeys.None, "c", "c")]
	[InlineData(ModifierKeys.Control, "c", "\u0003")]
	[InlineData(ModifierKeys.Control, "C", "\u0003")] // keyboards capitalize the first letter
	[InlineData(ModifierKeys.Control, "[", "\u001b")]
	[InlineData(ModifierKeys.Control, " ", "\0")]
	[InlineData(ModifierKeys.Control, "?", "\u007f")]
	[InlineData(ModifierKeys.Control, "1", "1")]
	[InlineData(ModifierKeys.Control, "\u4e2d", "\u4e2d")]
	[InlineData(ModifierKeys.Control, "cd", "\u0003d")] // only the next key
	[InlineData(ModifierKeys.Alt, "b", "\u001bb")]
	[InlineData(ModifierKeys.Alt | ModifierKeys.Control, "b", "\u001b\u0002")]
	[InlineData(ModifierKeys.Control, "", "")]
	public void WaitingModifiersApplyToTheNextCharacter(ModifierKeys modifiers, string typed, string sent)
		=> Assert.Equal(sent, TerminalKeyBar.Apply(modifiers, typed));

	static TerminalTextRange Range(string text, int start, int end) => new(null!, text, start, end);

	[Theory]
	[InlineData(TextUnit.Character, "o")]
	[InlineData(TextUnit.Word, "two ")]
	[InlineData(TextUnit.Line, "one two three\n")]
	[InlineData(TextUnit.Page, "one two three\nfour\n\nfive")]
	[InlineData(TextUnit.Document, "one two three\nfour\n\nfive")]
	public void RangeGrowsToTheUnitAroundIt(TextUnit unit, string expected)
	{
		var range = Range("one two three\nfour\n\nfive", 6, 6);
		range.ExpandToEnclosingUnit(unit);
		Assert.Equal(expected, range.GetText(-1));
	}

	[Fact]
	public void RangeMovesByLinesAndStopsAtTheEnds()
	{
		var range = Range("one\ntwo\n\nfive", 0, 0);
		range.ExpandToEnclosingUnit(TextUnit.Line);
		Assert.Equal((1, "two\n"), (range.Move(TextUnit.Line, 1), range.GetText(-1)));
		Assert.Equal((1, "\n"), (range.Move(TextUnit.Line, 1), range.GetText(-1)));
		Assert.Equal((1, "five"), (range.Move(TextUnit.Line, 5), range.GetText(-1)));
		Assert.Equal((-3, "one\n"), (range.Move(TextUnit.Line, -9), range.GetText(-1)));
	}

	[Fact]
	public void RangeEndpointsStayInOrderAndTextIsFound()
	{
		var range = Range("one two one", 4, 7);
		Assert.Equal("two", range.GetText(-1));
		Assert.Equal("tw", range.GetText(2));
		Assert.Equal(1, range.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Word, 1));
		Assert.Equal("", range.GetText(-1));
		var all = Range("one two one", 0, 11);
		Assert.Equal(0, all.FindText("ONE", false, true)!.CompareEndpoints(TextPatternRangeEndpoint.Start, all, TextPatternRangeEndpoint.Start));
		Assert.Equal(0, all.FindText("one", true, false)!.CompareEndpoints(TextPatternRangeEndpoint.End, all, TextPatternRangeEndpoint.End));
		Assert.Null(all.FindText("ONE", false, false));
	}
}
