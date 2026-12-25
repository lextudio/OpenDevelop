using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class TextCategoryEditorTests
{
	[Theory]
	[InlineData("12", 12.0)]
	[InlineData("12 px", 12.0)]
	[InlineData("14.5px", 14.5)]
	[InlineData("9pt", 12.0)]
	[InlineData("0", null)]
	[InlineData("-3", null)]
	[InlineData("Auto", null)]
	[InlineData("big", null)]
	[InlineData("", null)]
	public void ReadsASizeWithAnyUnitOfXaml(string typed, double? size)
	{
		var read = TextCategoryEditor.ParseSize(typed);
		Assert.Equal(size.HasValue, read.HasValue);
		if (size is { } expected) Assert.Equal(expected, read!.Value, 6);
	}
}
