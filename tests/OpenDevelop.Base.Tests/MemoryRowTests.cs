using ICSharpCode.SharpDevelop.Gui.Pads;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class MemoryRowTests
{
	[Fact]
	public void Rows_ShowBytesAndText_AndWhatHasChanged()
	{
		byte[] data = [.. System.Text.Encoding.Latin1.GetBytes("Hello\0\u007F~ World!!"), 0xFF, 1];
		var first = MemoryRow.Create(0x1000, data, []);
		Assert.Equal(["48 65 6C 6C 6F 00 7F 7E  20 57 6F 72 6C 64 21 21", "FF 01"], first.Select(r => r.Hex));
		Assert.Equal(["Hello..~ World!!", ".."], first.Select(r => r.Text));
		Assert.EndsWith("1010", first[1].Address);
		Assert.DoesNotContain(first, r => r.IsChanged);

		data[17] = 2;
		Assert.Equal([false, true], MemoryRow.Create(0x1000, data, first).Select(r => r.IsChanged));
		// A row at another address has nothing to differ from.
		Assert.DoesNotContain(MemoryRow.Create(0x2000, data, first), r => r.IsChanged);
	}

	[Theory]
	[InlineData("01 ff  A0", true)]
	[InlineData("01FFA0", true)]
	[InlineData("01 ff A", false)]
	[InlineData("01 ff A0 00", false)]
	[InlineData("01 ff g0", false)]
	[InlineData(null, false)]
	public void AnEdit_HasToKeepTheNumberOfBytes(string text, bool valid)
		=> Assert.Equal(valid ? new byte[] { 1, 255, 160 } : null, MemoryRow.Parse(text, 3));

	[Theory]
	[InlineData("0x1F", true)]
	[InlineData("0xFFFFFFFFFFFFFFFF", true)]
	[InlineData("0x", false)]
	[InlineData("0x1 + 2", false)]
	[InlineData("abc", false)]
	public void OnlyAHexadecimalNumber_IsAnAddress(string text, bool address) => Assert.Equal(address, MemoryRow.IsAddress(text));
}
