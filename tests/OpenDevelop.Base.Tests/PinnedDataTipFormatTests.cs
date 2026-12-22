using Debugger.AddIn.Tooltips;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>How a pinned data tip is kept in the solution's preferences: one entry each, with its comment.</summary>
public class PinnedDataTipFormatTests
{
	[Fact]
	public void ATipWithoutAComment_KeepsTheThreePartEntry()
	{
		var tip = PinnedDataTips.Parse("12|" + System.Uri.EscapeDataString("/src/a|b.cs") + "|answer");
		Assert.NotNull(tip);
		Assert.Equal("", tip.Comment);
		Assert.Equal("12|%2Fsrc%2Fa%7Cb.cs|answer", PinnedDataTips.Format(tip));
	}

	[Fact]
	public void AComment_IsTheFourthPart_AndKeepsItsBars()
	{
		var tip = PinnedDataTips.Parse("7|file.cs|x%20%2B%201|" + System.Uri.EscapeDataString("check | this"));
		Assert.NotNull(tip);
		Assert.Equal(("file.cs", 7, "x + 1", "check | this"), (tip.FileName, tip.Line, tip.Expression, tip.Comment));
		var again = PinnedDataTips.Parse(PinnedDataTips.Format(tip));
		Assert.Equal(("file.cs", 7, "x + 1", "check | this"), (again.FileName, again.Line, again.Expression, again.Comment));
	}

	[Theory]
	[InlineData("")]
	[InlineData("0|file.cs|x")]
	[InlineData("3||x")]
	[InlineData("3|file.cs|")]
	[InlineData("3|file.cs|x|c|extra")]
	public void ABrokenEntry_IsSkipped(string entry) => Assert.Null(PinnedDataTips.Parse(entry));
}
