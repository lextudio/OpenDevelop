using System;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class LayoutPartTests
{
	[Theory]
	[InlineData("120", 120.0)]
	[InlineData(" 0 ", 0.0)]
	[InlineData("1in", 96.0)]
	[InlineData("12.5px", 12.5)]
	[InlineData("", double.NaN)]
	[InlineData("auto", double.NaN)]
	[InlineData("NaN", double.NaN)]
	[InlineData("-1", null)]
	[InlineData("wide", null)]
	public void ReadsAWidth(string typed, double? expected) => Assert.Equal(expected, LayoutLength.Parse(typed));

	[Fact]
	public void NoSizeIsAnEmptyBox() => Assert.Equal(("", "12.5"), (LayoutLength.Format(double.NaN), LayoutLength.Format(12.5)));

	[Fact]
	public void AnAlignmentNamesFourValues()
	{
		Assert.Equal("fill", new LayoutPartAttribute(LayoutPart.HorizontalAlignment, "start", "center", "end", "fill").Choices[3]);
		Assert.Throws<ArgumentException>(() => new LayoutPartAttribute(LayoutPart.VerticalAlignment));
		Assert.Throws<ArgumentException>(() => new LayoutPartAttribute(LayoutPart.Width, "a", "b", "c", "d"));
	}
}
