using System.Reflection;
using Debugger.AddIn.Tooltips;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Pinned data tips are kept in the solution's preferences as "line|file|expression".
public sealed class PinnedDataTipsTests
{
	static object? Call(string name, params object?[] args)
		=> typeof(PinnedDataTips).GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!.Invoke(null, args);

	[Fact]
	public void Entries_RoundTrip_FilesAndExpressionsWithSeparators()
	{
		var tip = (PinnedDataTip)Call("Parse", "12|" + System.Uri.EscapeDataString("/a b|c/Program.cs") + "|" + System.Uri.EscapeDataString("x | y"))!;
		Assert.Equal(12, tip.Line);
		Assert.Equal("/a b|c/Program.cs", tip.FileName);
		Assert.Equal("x | y", tip.Expression);
		Assert.Equal(tip.Line, ((PinnedDataTip)Call("Parse", (string)Call("Format", tip)!)!).Line);
		Assert.Equal("x | y", ((PinnedDataTip)Call("Parse", (string)Call("Format", tip)!)!).Expression);
	}

	[Theory]
	[InlineData("")]
	[InlineData("0|f|x")]
	[InlineData("abc|f|x")]
	[InlineData("3||x")]
	[InlineData("3|f|")]
	[InlineData("3|f")]
	public void BrokenEntries_AreSkipped(string entry) => Assert.Null(Call("Parse", entry));
}
