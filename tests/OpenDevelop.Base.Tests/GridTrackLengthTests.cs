using System.Linq;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class GridTrackLengthTests
{
	[Theory]
	[InlineData("40, *, Auto", "40|*|Auto")]
	[InlineData("40px 2.5* auto", "40|2.5*|Auto")]
	[InlineData("1*,0", "*|0")]
	[InlineData("", "")]
	public void ReadsLengthsAndWritesThemAsXaml(string text, string expected)
		=> Assert.Equal(expected, string.Join("|", GridTrackLength.ParseList(text)!.Select(length => length.ToString())));

	[Theory]
	[InlineData("40, wide")]
	[InlineData("-1")]
	[InlineData("-2*")]
	[InlineData("NaN")]
	[InlineData("**")]
	public void OtherTextIsNoList(string text) => Assert.Null(GridTrackLength.ParseList(text));
}
