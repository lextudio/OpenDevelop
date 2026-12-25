using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FontValueTests
{
	[Theory]
	[InlineData("Arial, 12, Regular", "Arial", 12, "pt", FontValueStyles.Regular, "Arial, 12, Regular")]
	[InlineData("Microsoft Sans Serif, 8.25pt", "Microsoft Sans Serif", 8.25, "pt", FontValueStyles.Regular, "Microsoft Sans Serif, 8.25, Regular")]
	[InlineData("Arial, 12px, Bold, Italic", "Arial", 12, "px", FontValueStyles.Bold | FontValueStyles.Italic, "Arial, 12px, Bold, Italic")]
	[InlineData("Arial,3mm,underline, STRIKEOUT", "Arial", 3, "mm", FontValueStyles.Underline | FontValueStyles.Strikeout, "Arial, 3mm, Underline, Strikeout")]
	public void ReadsAndWritesTheDesignersText(string text, string family, double size, string unit, FontValueStyles styles, string written)
	{
		var font = FontValue.Parse(text);
		Assert.Equal(new FontValue(family, size, unit, styles), font);
		Assert.Equal(written, font!.ToString());
		Assert.Equal(font, FontValue.Parse(written));
	}

	[Theory]
	[InlineData(null)]
	[InlineData("")]
	[InlineData("Arial")]
	[InlineData("Arial, big")]
	[InlineData("Arial, 0")]
	[InlineData("Arial, -3")]
	[InlineData(", 12")]
	[InlineData("Arial, 12, Heavy")]
	[InlineData("Arial, 12, 3")]
	public void RefusesOtherText(string? text) => Assert.Null(FontValue.Parse(text));

	[Theory]
	[InlineData("14.5", "px", "14.5px")]
	[InlineData("14.5", null, "14.5")]
	[InlineData("12pt", "px", "12")]
	[InlineData("5 mm", "px", "5mm")]
	public void ATypedSizeKeepsOrChangesTheUnit(string typed, string? unit, string shown)
		=> Assert.Equal(shown, FontValue.Create("Arial", typed, FontValueStyles.Regular, unit)!.SizeText);
}
