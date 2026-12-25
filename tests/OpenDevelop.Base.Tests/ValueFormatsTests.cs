using System.Globalization;
using ICSharpCode.FormsDesigner.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the dialogs for a FormatString and a Mask in the forms designer read from a text and show for it.</summary>
public sealed class ValueFormatsTests
{
	static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

	[Theory]
	[InlineData("", FormatKind.None, 2)]
	[InlineData("N2", FormatKind.Number, 2)]
	[InlineData("c0", FormatKind.Currency, 0)]
	[InlineData("E10", FormatKind.Scientific, 10)]
	[InlineData("D", FormatKind.DateTime, 2)]
	[InlineData("N", FormatKind.Custom, 2)]
	[InlineData("yyyy-MM-dd", FormatKind.Custom, 2)]
	[InlineData("#,##0", FormatKind.Custom, 2)]
	public void AFormatIsReadAsTheDialogShowsIt(string format, object kind, int decimals)
	{
		Assert.Equal(((FormatKind)kind, decimals), ValueFormats.Read(format));
		Assert.Equal(format, ValueFormats.Write((FormatKind)kind, decimals, format, format), ignoreCase: true);
	}

	[Theory]
	[InlineData("", "-1234.5")]
	[InlineData("N2", "-1,234.50")]
	[InlineData("E1", "-1.2E+003")]
	[InlineData("#,##0", "-1,235")]
	[InlineData("t", "14:05")]
	[InlineData("yyyy-MM-dd", "2026-03-09")]
	[InlineData("Q7", null)]
	public void TheSampleIsANumberOrADate(string format, string? sample) => Assert.Equal(sample, ValueFormats.Sample(format, Culture));

	[Theory]
	[InlineData("(999) 000-0000", "5551234567", "(555) 123-4567")]
	[InlineData("00/00/0000", "12a3", "12/3_/____")]
	[InlineData("", "abc", "abc")]
	[InlineData("00\n", "1", null)]
	public void TheMaskLetsInWhatFits(string mask, string typed, string? shown) => Assert.Equal(shown, ValueFormats.Masked(mask, typed, Culture));
}
