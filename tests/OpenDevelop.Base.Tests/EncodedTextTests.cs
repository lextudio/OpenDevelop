using System.IO;
using System.Text;
using ICSharpCode.WpfDesign.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A page that went through the WPF designer has the encoding it had.</summary>
public class EncodedTextTests
{
	static readonly Encoding utf8 = new UTF8Encoding(false);

	static byte[] Bytes(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

	static byte[] Edit(byte[] file, Encoding unknown, string from, string to)
	{
		var read = EncodedText.Read(new MemoryStream(file), unknown);
		var stream = new MemoryStream();
		(read with { Text = read.Text.Replace(from, to) }).Write(stream);
		return stream.ToArray();
	}

	[Fact]
	public void AnEditKeepsTheEncodingAndTheByteOrderMark()
	{
		foreach (var encoding in new[] { utf8, new UTF8Encoding(true), new UnicodeEncoding(false, true), new UnicodeEncoding(true, true) })
			Assert.Equal(Bytes(encoding, "<Page Title=\"新\" />"), Edit(Bytes(encoding, "<Page Title=\"é\" />"), Encoding.UTF8, "é", "新"));
		// Nothing in it shows that this is UTF-8, and it gets no mark.
		Assert.Equal(Bytes(utf8, "<Grid />"), Edit(Bytes(utf8, "<Page />"), Encoding.UTF8, "Page", "Grid"));
	}

	[Fact]
	public void ACodePageIsKeptAsLongAsItHasTheCharacters()
	{
		var file = Bytes(Encoding.Latin1, "<Page Title=\"é\" />");
		Assert.Equal(Bytes(Encoding.Latin1, "<Grid Title=\"é\" />"), Edit(file, Encoding.Latin1, "Page", "Grid"));
		Assert.Equal(Bytes(new UTF8Encoding(true), "<Page Title=\"é新\" />"), Edit(file, Encoding.Latin1, "é", "é新"));
	}
}
