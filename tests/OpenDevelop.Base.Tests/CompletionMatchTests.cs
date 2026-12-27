using System.Linq;

using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

using Xunit;

namespace OpenDevelop.Base.Tests;

public class CompletionMatchTests
{
	[Theory]
	[InlineData("WriteLine", "", "WriteLine")]
	[InlineData("WriteLine", "wri", "[Wri]teLine")]
	[InlineData("WriteLine", "line", "Write[Line]")]
	[InlineData("WriteLine", "wl", "[W]rite[L]ine")] // the words' first letters
	[InlineData("WriteLine", "it", "Wr[it]eLine")]
	[InlineData("CodeQualityAnalysis", "cqa", "[C]ode[Q]uality[A]nalysis")]
	[InlineData("WriteLine", "xyz", "WriteLine")] // found by a filter text of its own
	public void MarksTheTypedLetters(string name, string typed, string expected)
	{
		foreach (var (start, length) in CompletionMatch.Find(name, typed).Reverse())
			name = name.Insert(start + length, "]").Insert(start, "[");
		Assert.Equal(expected, name);
	}
}
