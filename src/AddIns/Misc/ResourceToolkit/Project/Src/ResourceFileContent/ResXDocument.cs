using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Hornung.ResourceToolkit.ResourceFileContent
{
	/// <summary>
	/// The text of a .resx file. Only what changes is written: every other entry, the metadata of a form, comments, the
	/// order and the format of the file stay as they are, also for kinds of entries that the editor does not know.
	/// </summary>
	internal sealed class ResXDocument
	{
		const string newFile = """
			<?xml version="1.0" encoding="utf-8"?>
			<root>
			  <resheader name="resmimetype">
			    <value>text/microsoft-resx</value>
			  </resheader>
			  <resheader name="version">
			    <value>2.0</value>
			  </resheader>
			  <resheader name="reader">
			    <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
			  </resheader>
			  <resheader name="writer">
			    <value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
			  </resheader>
			</root>
			""";

		readonly XDocument document;
		readonly List<Entry> entries;
		readonly Encoding encoding = new UTF8Encoding(false);
		readonly string newLine = "\n";

		public ResXDocument(Stream stream)
		{
			var copy = new MemoryStream();
			stream.CopyTo(copy);
			byte[] bytes = copy.ToArray();
			if (bytes.Length > 0)
				encoding = DeclaredEncoding(bytes);
			using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
			string text = reader.ReadToEnd();
			encoding = reader.CurrentEncoding;
			if (text.Length == 0)
				text = newFile;
			if (text.Contains("\r\n"))
				newLine = "\r\n";
			document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
			if (document.Root == null || document.Root.Name != "root")
				throw new InvalidDataException("The file is not a .resx file.");
			entries = document.Root.Elements("data").Select(element => new Entry(element)).ToList();
		}

		/// <summary>The encoding of a file without a mark. A file that is not written in it cannot be read, and so not be damaged.</summary>
		static Encoding DeclaredEncoding(byte[] bytes)
		{
			using var reader = new XmlTextReader(new MemoryStream(bytes)) { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
			reader.Read();
			return reader.Encoding is null or UTF8Encoding ? new UTF8Encoding(false, throwOnInvalidBytes: true) : reader.Encoding;
		}

		/// <summary>The resources. The metadata that a form designer keeps for itself is not among them.</summary>
		public IReadOnlyCollection<Entry> Entries => entries;

		public Entry Add(string name)
		{
			var element = new XElement("data", new XAttribute("name", name), new XAttribute(XNamespace.Xml + "space", "preserve"),
				"\n    ", new XElement("value"), "\n  ");
			if (document.Root.LastNode is XText last && string.IsNullOrWhiteSpace(last.Value))
				last.Remove();
			document.Root.Add("\n  ", element, "\n");
			var entry = new Entry(element);
			entries.Add(entry);
			return entry;
		}

		public void Remove(Entry entry)
		{
			entries.Remove(entry);
			entry.Remove();
		}

		public void Save(Stream stream)
		{
			// The writer adds the encoding mark and writes what the encoding does not have as a character reference.
			var written = new MemoryStream();
			using (var xml = XmlWriter.Create(written, new XmlWriterSettings { Encoding = encoding, OmitXmlDeclaration = document.Declaration == null, NewLineHandling = NewLineHandling.Entitize }))
				document.Save(xml);
			// The document has \n for every line end. A \r that is part of a value is written as a character reference too.
			byte[] bytes = encoding.GetBytes(encoding.GetString(written.ToArray()).Replace("\n", newLine));
			stream.SetLength(0);
			stream.Write(bytes);
		}

		/// <summary>One resource of the file.</summary>
		public sealed class Entry
		{
			readonly XElement element;

			internal Entry(XElement element) => this.element = element;

			public string Name {
				get => (string)element.Attribute("name") ?? "";
				set {
					if (value != Name) element.SetAttributeValue("name", value);
				}
			}

			/// <summary>Null for a text.</summary>
			public string Type => (string)element.Attribute("type");

			/// <summary>Tells how a value is encoded that is not a text its type can read.</summary>
			public string MimeType => (string)element.Attribute("mimetype");

			public string Value => element.Element("value")?.Value ?? (element.HasElements ? "" : element.Value);

			public string Comment {
				get => element.Element("comment")?.Value;
				set {
					value = Normalize(value);
					if (value == (Comment ?? "")) return;
					var comment = element.Element("comment");
					if (value.Length == 0) {
						if (comment.PreviousNode is XText indent && string.IsNullOrWhiteSpace(indent.Value)) indent.Remove();
						comment.Remove();
					} else if (comment != null) {
						comment.Value = value;
					} else if (element.Element("value") is { } first) {
						first.AddAfterSelf(first.PreviousNode is XText ? "\n    " : null, new XElement("comment", value));
					} else {
						element.Add(new XElement("comment", value));
					}
				}
			}

			/// <summary>Changes the text of the value and leaves its type.</summary>
			public void SetText(string text)
			{
				text = Normalize(text);
				if (text == Value) return;
				if (element.Element("value") is { } value)
					value.Value = text;
				else if (element.HasElements)
					element.AddFirst(new XElement("value", text));
				else
					element.Value = text;
			}

			internal void Remove()
			{
				if (element.PreviousNode is XText indent && string.IsNullOrWhiteSpace(indent.Value)) indent.Remove();
				element.Remove();
			}

			static string Normalize(string text) => (text ?? "").Replace("\r\n", "\n");
		}
	}
}
