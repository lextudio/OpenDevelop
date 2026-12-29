using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class CodeActionEditTests
{
	/// <summary>The caret, the breakpoints and the marks of changed lines are in the text around a change.</summary>
	[Theory]
	// The whole text for one word in it
	[InlineData("a\nforeach\nb\n", "a\nfor\nb\n", 5, "each", "")]
	[InlineData("a\nx\nb\n", "a\ny\nb\n", 2, "x", "y")]
	// The line before is there twice afterwards: no overlap of the two ends
	[InlineData("a\na\n", "a\na\na\n", 4, "", "a\n")]
	[InlineData("a\na\na\n", "a\na\n", 4, "a\n", "")]
	[InlineData("same", "same", 4, "", "")]
	[InlineData("", "new", 0, "", "new")]
	// A line end stays whole
	[InlineData("a\r\nb", "a\rb", 1, "\r\n", "\r")]
	[InlineData("a\nb", "a\r\nb", 1, "\n", "\r\n")]
	public void OnlyWhatChangesIsReplaced(string before, string after, int start, string removed, string inserted)
	{
		var (changed, length, text) = LanguageServiceContextAction.ChangedPart(before, 0, before.Length, after);

		Assert.Equal(after, before.Remove(changed, length).Insert(changed, text));
		Assert.Equal((start, removed, inserted), (changed, before.Substring(changed, length), text));
	}

	[Fact]
	public void AnEditInsideTheText_KeepsItsPlace()
		=> Assert.Equal((5, 1, "y"), LanguageServiceContextAction.ChangedPart("one (x) two", 4, 7, "(y)"));
}
