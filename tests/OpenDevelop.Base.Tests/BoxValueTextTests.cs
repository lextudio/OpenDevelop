using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class BoxValueTextTests
{
	[Theory]
	[InlineData("8", false, "8", 8, 8, 8, 8)]
	[InlineData("8,4", false, "8,4", 8, 4, 8, 4)]
	[InlineData("8 4 8 4", false, "8,4", 8, 4, 8, 4)]
	[InlineData("-1.5, 2, 3, 4", false, "-1.5,2,3,4", -1.5, 2, 3, 4)]
	[InlineData("6,6,0,0", true, "6,6,0,0", 6, 6, 0, 0)]
	// A corner radius has no two-number form.
	[InlineData("6,2,6,2", true, "6,2,6,2", 6, 2, 6, 2)]
	public void ReadsEveryFormAndWritesTheShortest(string text, bool corners, string shortest, double a, double b, double c, double d)
	{
		var values = BoxValueText.Parse(text, corners);
		Assert.Equal(new[] { a, b, c, d }, values);
		Assert.Equal(shortest, BoxValueText.Format(values!, corners));
	}

	[Theory]
	[InlineData(null, false)]
	[InlineData("", false)]
	[InlineData("Auto", false)]
	[InlineData("NaN", false)]
	[InlineData("1,2,3", false)]
	[InlineData("1,2", true)]
	[InlineData("-1", true)]
	public void OtherTextIsLeftToTheTextBox(string? text, bool corners) => Assert.Null(BoxValueText.Parse(text, corners));
}
