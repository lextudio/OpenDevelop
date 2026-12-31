using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Search;
using SearchAndReplace;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Replace button replaces and where it goes then.</summary>
public sealed class EditorMatchesTests
{
	static ISearchStrategy Strategy(string pattern, SearchMode mode = SearchMode.Normal, bool wholeWord = false)
		=> SearchStrategyFactory.Create(pattern, true, wholeWord, mode);

	[Theory]
	[InlineData("a foo b", "foo", 2, 3, true)]
	[InlineData("a FOO b", "foo", 2, 3, true)]
	[InlineData("a foo b", "foo", 2, 5, false)]
	[InlineData("a foo b", "foo", 2, 2, false)]
	[InlineData("a foo b", "foo", 0, 5, false)]
	[InlineData("foobar", "foo", 0, 3, true)]
	public void Selected_IsTheMatchThatIsExactlyTheSelection(string text, string pattern, int start, int length, bool found)
	{
		var match = EditorMatches.Selected(Strategy(pattern), new StringTextSource(text), start, length);
		Assert.Equal(found, match != null);
		if (found) Assert.Equal((start, length), (match!.Offset, match.Length));
	}

	[Fact]
	public void Selected_FollowsTheOptions()
	{
		Assert.Null(EditorMatches.Selected(Strategy("foo", wholeWord: true), new StringTextSource("foobar"), 0, 3));
		var number = EditorMatches.Selected(Strategy(@"x(\d+)", SearchMode.RegEx), new StringTextSource("a x12 b"), 2, 3);
		Assert.Equal("y12", number!.ReplaceWith("y$1"));
	}

	[Theory]
	// The match at the caret is the first one, and one that follows at once is the next one.
	[InlineData("foofoo", "foo", 0, 0)]
	[InlineData("foofoo", "foo", 3, 3)]
	[InlineData("foo foo", "foo", 1, 4)]
	[InlineData("foo", "foo", 3, -1)]
	// An empty match does not hold the search where it is.
	[InlineData("ab\ncd\nef", "(?m)^", 0, 3)]
	[InlineData("ab\ncd\nef", "(?m)^", 3, 6)]
	[InlineData("ab\ncd\nef", "(?m)^", 1, 3)]
	[InlineData("ab\ncd", "(?m)$", 2, 5)]
	public void Next_StartsAtTheCaret(string text, string pattern, int caret, int expected)
		=> Assert.Equal(expected, EditorMatches.Next(Strategy(pattern, SearchMode.RegEx), new StringTextSource(text), caret, text.Length)?.Offset ?? -1);

	[Theory]
	[InlineData(1, new[] { false, false, false }, null, "201")] // none can be read
	[InlineData(-1, new[] { false, false }, null, "01")]
	[InlineData(1, new[] { false, false, false, true }, "3", "23")]
	[InlineData(1, new[] { true, false, false }, "0", "20")]
	[InlineData(0, new bool[0], null, "")]
	public void AFileThatCannotBeReadIsLookedAtOnce(int start, bool[] hasMatch, string? expected, string expectedVisits)
	{
		string visits = "";
		var found = EditorMatches.FirstInFiles(start, hasMatch.Length, i => {
			visits += i;
			Assert.True(visits.Length <= hasMatch.Length, visits);
			return hasMatch[i] ? i.ToString() : null;
		});
		Assert.Equal((expected, expectedVisits), (found, visits));
	}

	[Theory]
	// In one document the first look goes to its end, so whatever is found after it comes from the beginning.
	[InlineData(0, 0, true)]
	// Several files: the ones after the first look are not passed the end yet, the ones before it are.
	[InlineData(1, 2, false)]
	[InlineData(1, 0, true)]
	[InlineData(1, 1, true)]
	// The active editor is none of the files: the search begins with the first one.
	[InlineData(-1, 0, false)]
	public void TheSearchContinuesFromTheBeginningAfterTheLastFile(int startFile, int matchFile, bool expected)
		=> Assert.Equal(expected, EditorMatches.ContinuedFromBeginning(startFile, matchFile, null, 5, 3));

	[Theory]
	[InlineData(10, 20, false)] // all of it is selected: the first search
	[InlineData(25, 3, true)]
	[InlineData(10, 3, true)]
	[InlineData(27, 3, true)]
	public void TheFirstSearchInASelectionHasNotReachedItsEnd(int selectionStart, int selectionLength, bool expected)
		=> Assert.Equal(expected, EditorMatches.ContinuedFromBeginning(0, 0, new TextSegment { StartOffset = 10, Length = 20 }, selectionStart, selectionLength));
}