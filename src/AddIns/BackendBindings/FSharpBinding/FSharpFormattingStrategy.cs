// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;

namespace FSharpBinding
{
	/// <summary>Indents the line after one that opens a block: in F# the indentation is what makes the block.</summary>
	public class FSharpFormattingStrategy : DefaultFormattingStrategy
	{
		static readonly string[] blockWords = { "then", "else", "do", "try", "finally", "begin", "struct", "class", "interface", "lazy", "yield", "return" };

		public override void IndentLine(ITextEditor editor, IDocumentLine line)
		{
			base.IndentLine(editor, line);
			if (line.LineNumber > 1 && OpensBlock(editor.Document.GetText(editor.Document.GetLineByNumber(line.LineNumber - 1)))) {
				int indentation = DocumentUtilities.GetWhitespaceAfter(editor.Document, line.Offset).Length;
				editor.Document.Insert(line.Offset + indentation, editor.Options.IndentationString);
			}
		}

		/// <summary>Whether the code goes on one step further right in the line after <paramref name="line"/>.</summary>
		public static bool OpensBlock(string line)
		{
			string code = WithoutComment(line).TrimEnd();
			if (code.Length == 0)
				return false;
			// "->" and "<-" end a line only before their expression; ">=" and "<>" are no openings.
			if (code.EndsWith("->", StringComparison.Ordinal) || code.EndsWith("<-", StringComparison.Ordinal))
				return true;
			char last = code[code.Length - 1];
			if (last is '(' or '[' or '{')
				return true;
			if (last == '|')
				return code.EndsWith("[|", StringComparison.Ordinal) || code.EndsWith("{|", StringComparison.Ordinal);
			if (last == '=')
				return code.Length == 1 || code[code.Length - 2] is not ('<' or '>' or '=' or '!' or ':');
			foreach (string word in blockWords) {
				if (code.EndsWith(word, StringComparison.Ordinal)
					&& (code.Length == word.Length || !(char.IsLetterOrDigit(code[code.Length - word.Length - 1]) || code[code.Length - word.Length - 1] is '_' or '\'' or '.')))
					return true;
			}
			return false;
		}

		static string WithoutComment(string line)
		{
			bool inString = false;
			for (int i = 0; i < line.Length; i++) {
				if (line[i] == '\\' && inString)
					i++;
				else if (line[i] == '"')
					inString = !inString;
				else if (!inString && line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
					return line.Substring(0, i);
			}
			return line;
		}
	}
}
