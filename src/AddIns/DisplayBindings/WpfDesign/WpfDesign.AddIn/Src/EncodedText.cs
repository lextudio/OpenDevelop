// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
#nullable enable
using System.IO;
using System.Text;
using ICSharpCode.AvalonEdit.Utils;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>The text of a file with the encoding it came in, byte order mark included, found and kept as the source editor does.</summary>
	public sealed record EncodedText(string Text, Encoding Encoding)
	{
		/// <param name="stream">Is at its beginning, and stays open.</param>
		/// <param name="unknown">For a text that does not show its encoding.</param>
		public static EncodedText Read(Stream stream, Encoding unknown)
		{
			var copy = new MemoryStream();
			stream.CopyTo(copy);
			copy.Position = 0;
			using var reader = FileReader.OpenStream(copy, unknown);
			var text = reader.ReadToEnd();
			return new EncodedText(text, reader.CurrentEncoding);
		}

		/// <summary>Writes the text, as UTF-8 when its encoding does not have all the characters. The stream stays open.</summary>
		public void Write(Stream stream)
		{
			var encoding = FileReader.IsUnicode(Encoding) || Encoding.GetString(Encoding.GetBytes(Text)) == Text ? Encoding : Encoding.UTF8;
			using var writer = new StreamWriter(stream, encoding, leaveOpen: true);
			writer.Write(Text);
		}
	}
}
