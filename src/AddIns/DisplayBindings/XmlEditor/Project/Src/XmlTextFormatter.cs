using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace ICSharpCode.XmlEditor
{
	/// <summary>A replacement in a text.</summary>
	public readonly record struct XmlFormatEdit(int Offset, int Length, string NewText);

	/// <summary>
	/// Puts each element on a line of its own, indented by its depth. Only white space between markup is changed: tags, attributes,
	/// comments and all content of an element with text (or with xml:space="preserve") stay as they are written.
	/// </summary>
	public static class XmlTextFormatter
	{
		enum Kind { Open, Close, Empty, Comment, Other, Text }

		readonly record struct Token(Kind Kind, int Start, int End);

		static readonly Regex preserveSpace = new(@"\sxml:space\s*=\s*([""'])preserve\1", RegexOptions.CultureInvariant);

		/// <summary>The xml formatted, or as it is when it is not well-formed.</summary>
		public static string Format(string xml, string indentation)
		{
			var result = new StringBuilder(xml);
			foreach (XmlFormatEdit edit in GetEdits(xml, indentation).Reverse())
				result.Remove(edit.Offset, edit.Length).Insert(edit.Offset, edit.NewText);
			return result.ToString();
		}

		/// <summary>The changes that format the xml, in the order of the text. None when it is not well-formed.</summary>
		public static IReadOnlyList<XmlFormatEdit> GetEdits(string xml, string indentation)
		{
			var edits = new List<XmlFormatEdit>();
			if (!IsWellFormed(xml) || Tokenize(xml) is not { } tokens)
				return edits;
			bool[] keepsContent = FindElementsToKeep(xml, tokens);
			string newLine = xml.Contains("\r\n") ? "\r\n" : xml.Contains('\n') ? "\n" : Environment.NewLine;
			var open = new Stack<int>();
			int previous = -1;
			for (int i = 0; i < tokens.Count; i++) {
				Token token = tokens[i];
				if (token.Kind == Kind.Text)
					continue;
				bool isContentKept = open.Count > 0 && keepsContent[open.Peek()];
				bool isEnclosedByNothing = token.Kind == Kind.Close && previous == open.Peek(); // <a></a>
				if (token.Kind == Kind.Close)
					open.Pop();
				if (previous >= 0 && !isContentKept && !isEnclosedByNothing) {
					int start = tokens[previous].End;
					string gap = xml.Substring(start, token.Start - start);
					int lines = gap.Count(c => c == '\n');
					// A comment behind an element stays there. One empty line between elements is kept.
					if (token.Kind != Kind.Comment || lines > 0 || gap.Length == 0) {
						string text = string.Concat(Enumerable.Repeat(newLine, Math.Clamp(lines, 1, 2))) + string.Concat(Enumerable.Repeat(indentation, open.Count));
						if (text != gap)
							edits.Add(new XmlFormatEdit(start, gap.Length, text));
					}
				}
				if (token.Kind == Kind.Open)
					open.Push(i);
				previous = i;
			}
			return edits;
		}

		static bool IsWellFormed(string xml)
		{
			try {
				using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
				while (reader.Read()) { }
				return true;
			} catch (XmlException) {
				return false;
			}
		}

		static bool[] FindElementsToKeep(string xml, List<Token> tokens)
		{
			var keeps = new bool[tokens.Count];
			var open = new Stack<int>();
			for (int i = 0; i < tokens.Count; i++) {
				switch (tokens[i].Kind) {
					case Kind.Open:
						keeps[i] = preserveSpace.IsMatch(xml.Substring(tokens[i].Start, tokens[i].End - tokens[i].Start));
						open.Push(i);
						break;
					case Kind.Close:
						open.Pop();
						break;
					case Kind.Text when open.Count > 0:
						keeps[open.Peek()] = true;
						break;
				}
			}
			// What contains it decides for an element, too.
			open.Clear();
			for (int i = 0; i < tokens.Count; i++) {
				if (tokens[i].Kind == Kind.Open) {
					keeps[i] |= open.Count > 0 && keeps[open.Peek()];
					open.Push(i);
				} else if (tokens[i].Kind == Kind.Close) {
					open.Pop();
				}
			}
			return keeps;
		}

		/// <summary>The markup and the text of the xml, without white space between them. Null when it cannot be told apart.</summary>
		static List<Token> Tokenize(string xml)
		{
			var tokens = new List<Token>();
			int offset = 0;
			while (offset < xml.Length) {
				int start = offset;
				if (xml[offset] != '<') {
					offset = xml.IndexOf('<', offset);
					if (offset < 0)
						offset = xml.Length;
					if (!string.IsNullOrWhiteSpace(xml.Substring(start, offset - start)))
						tokens.Add(new Token(Kind.Text, start, offset));
					continue;
				}
				Kind kind;
				if (StartsWith("<!--")) {
					kind = Kind.Comment;
					offset = EndOf("-->", start + 4);
				} else if (StartsWith("<![CDATA[")) {
					kind = Kind.Text;
					offset = EndOf("]]>", start);
				} else if (StartsWith("<?")) {
					kind = Kind.Other;
					offset = EndOf("?>", start);
				} else {
					offset = EndOfTag(xml, start);
					kind = StartsWith("<!") ? Kind.Other : StartsWith("</") ? Kind.Close : offset > 1 && xml[offset - 2] == '/' ? Kind.Empty : Kind.Open;
				}
				if (offset < 0)
					return null;
				tokens.Add(new Token(kind, start, offset));

				bool StartsWith(string value) => string.CompareOrdinal(xml, start, value, 0, value.Length) == 0;
				int EndOf(string value, int from)
				{
					int index = xml.IndexOf(value, from, StringComparison.Ordinal);
					return index < 0 ? -1 : index + value.Length;
				}
			}
			return tokens;
		}

		static int EndOfTag(string xml, int offset)
		{
			char quote = '\0';
			int brackets = 0; // the declarations inside a DOCTYPE
			for (; offset < xml.Length; offset++) {
				char c = xml[offset];
				if (quote != '\0') {
					if (c == quote)
						quote = '\0';
				} else if (c is '"' or '\'') {
					quote = c;
				} else if (c == '[') {
					brackets++;
				} else if (c == ']') {
					brackets--;
				} else if (c == '>' && brackets == 0) {
					return offset + 1;
				}
			}
			return -1;
		}
	}
}
