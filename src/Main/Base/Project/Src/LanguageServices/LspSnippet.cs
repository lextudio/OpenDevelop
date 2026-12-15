#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using ICSharpCode.AvalonEdit.Snippets;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// A completion item's snippet in the language server protocol's syntax: tab stops (<c>$1</c>), placeholders
	/// (<c>${1:name}</c>), choices (<c>${1|a,b|}</c>, of which the first is used), variables (<c>${NAME:default}</c>, which show
	/// their default) and the final caret (<c>$0</c>). A placeholder inside another one is kept as text.
	/// </summary>
	public static class LspSnippet
	{
		public readonly record struct Part(string Text, int TabStop);

		const int PlainText = -1;

		/// <summary>The snippet's parts in order; <see cref="Part.TabStop"/> is negative for plain text.</summary>
		public static IReadOnlyList<Part> Parse(string snippet)
		{
			var parts = new List<Part>();
			int position = 0;
			ParseUntil('\0', parts);
			return parts;

			void ParseUntil(char end, List<Part> into)
			{
				var text = new StringBuilder();
				while (position < snippet.Length && snippet[position] != end)
				{
					char c = snippet[position];
					if (c == '\\' && position + 1 < snippet.Length && snippet[position + 1] is '$' or '}' or '\\')
					{
						text.Append(snippet[position + 1]);
						position += 2;
					}
					else if (c == '$' && TryParseVariable() is { } part)
					{
						Flush();
						into.Add(part);
					}
					else
					{
						text.Append(c);
						position++;
					}
				}
				Flush();

				void Flush()
				{
					if (text.Length > 0)
						into.Add(new Part(text.ToString(), PlainText));
					text.Clear();
				}
			}

			Part? TryParseVariable()
			{
				int start = position++;
				bool braced = position < snippet.Length && snippet[position] == '{';
				if (braced)
					position++;
				int nameStart = position;
				while (position < snippet.Length && (char.IsAsciiLetterOrDigit(snippet[position]) || snippet[position] == '_'))
					position++;
				var name = snippet.Substring(nameStart, position - nameStart);
				if (name.Length == 0)
				{
					position = start;
					return null;
				}
				int tabStop = int.TryParse(name, out var number) ? number : PlainText;
				if (!braced)
					return new Part(string.Empty, tabStop);

				string content = string.Empty;
				if (position < snippet.Length && snippet[position] == ':')
				{
					position++;
					var inner = new List<Part>();
					ParseUntil('}', inner);
					content = string.Concat(System.Linq.Enumerable.Select(inner, p => p.Text));
				}
				else if (position < snippet.Length && snippet[position] == '|')
				{
					int close = snippet.IndexOf("|}", position + 1, StringComparison.Ordinal);
					if (close > 0)
					{
						content = snippet.Substring(position + 1, close - position - 1).Split(',')[0];
						position = close + 1;
					}
				}
				else
				{
					// A transformation, ${NAME/regex/format/}: not supported, so it adds nothing.
					int close = snippet.IndexOf('}', position);
					position = close < 0 ? snippet.Length : close;
				}
				if (position < snippet.Length)
					position++; // }
				return new Part(content, tabStop);
			}
		}

		/// <summary>The editor's snippet: Tab goes from one tab stop to the next, and a repeated one follows the first.</summary>
		public static Snippet Create(string text)
		{
			var snippet = new Snippet();
			var stops = new Dictionary<int, SnippetReplaceableTextElement>();
			bool hasCaret = false;
			foreach (var part in Parse(text))
			{
				if (part.TabStop < 0)
					snippet.Elements.Add(new SnippetTextElement { Text = part.Text });
				else if (part.TabStop == 0)
				{
					if (part.Text.Length > 0)
						snippet.Elements.Add(new SnippetTextElement { Text = part.Text });
					if (!hasCaret)
						snippet.Elements.Add(new SnippetCaretElement());
					hasCaret = true;
				}
				else if (stops.TryGetValue(part.TabStop, out var first))
					snippet.Elements.Add(new SnippetBoundElement { TargetElement = first });
				else
				{
					var element = new SnippetReplaceableTextElement { Text = part.Text };
					stops[part.TabStop] = element;
					snippet.Elements.Add(element);
				}
			}
			return snippet;
		}
	}
}
