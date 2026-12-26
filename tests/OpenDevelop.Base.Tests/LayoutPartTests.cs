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

	[Theory]
	[InlineData("20, 30", LayoutPart.Location, new[] { 20.0, 30 })]
	[InlineData("-5, 0", LayoutPart.Location, new[] { -5.0, 0 })]
	[InlineData("-5, 10", LayoutPart.Size, null)]
	[InlineData("5", LayoutPart.Size, null)]
	[InlineData("1, 2, 3, 4", LayoutPart.Size, null)]
	[InlineData("3", LayoutPart.Padding, new[] { 3.0, 3, 3, 3 })]
	[InlineData(null, LayoutPart.Margin, null)]
	public void ReadsTheNumbersOfAValue(string? text, LayoutPart part, double[]? expected) => Assert.Equal(expected, LayoutNumbers.Parse(text, part));

	[Fact]
	public void AWholeNumberHasNoFraction()
	{
		Assert.Null(LayoutNumbers.Read(new[] { "1", "2.5" }, LayoutPart.Location, wholeNumbers: true));
		Assert.Equal(new[] { 1, 2.5 }, LayoutNumbers.Read(new[] { "1", "2.5" }, LayoutPart.Location, wholeNumbers: false));
		Assert.Null(LayoutNumbers.Read(new[] { "1", "" }, LayoutPart.Location, wholeNumbers: true));
		// The Windows Forms host reads one number or all four.
		Assert.Equal(("8, 4, 8, 4", "8,4"), (LayoutNumbers.Format(new[] { 8.0, 4, 8, 4 }, wholeNumbers: true), LayoutNumbers.Format(new[] { 8.0, 4, 8, 4 }, wholeNumbers: false)));
	}

	[Fact]
	public void AnAlignmentNamesFourValues()
	{
		Assert.Equal("fill", new LayoutPartAttribute(LayoutPart.HorizontalAlignment, "start", "center", "end", "fill").Choices[3]);
		Assert.Throws<ArgumentException>(() => new LayoutPartAttribute(LayoutPart.VerticalAlignment));
		Assert.Throws<ArgumentException>(() => new LayoutPartAttribute(LayoutPart.Width, "a", "b", "c", "d"));
	}
}
