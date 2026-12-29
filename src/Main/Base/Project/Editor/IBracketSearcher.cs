// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using ICSharpCode.TypeSystem;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.SharpDevelop.Editor
{
	/// <summary>
	/// Allows language specific search for matching brackets.
	/// </summary>
	public interface IBracketSearcher
	{
		/// <summary>
		/// Searches for a matching bracket from the given offset to the start of the document.
		/// </summary>
		/// <returns>A BracketSearchResult that contains the positions and lengths of the brackets. Return null if there is nothing to highlight.</returns>
		BracketSearchResult SearchBracket(IDocument document, int offset);
	}
	
	/// <summary>
	/// Matches (), [] and {} in every language. Where the grammar that colours the file tells comments and strings apart
	/// (<see cref="ITextKindService"/>), code matches only code; a bracket in a comment or a string is matched within its line.
	/// </summary>
	public class DefaultBracketSearcher : IBracketSearcher
	{
		const string OpeningBrackets = "([{";
		const string ClosingBrackets = ")]}";
		// The grammar is asked only this near to the caret: it keeps the colours of a limited number of lines.
		const int MaximumGrammarLines = 800;
		// The search runs with every move of the caret behind a bracket.
		const int MaximumSearchedLength = 1000000;

		public static readonly DefaultBracketSearcher DefaultInstance = new DefaultBracketSearcher();

		public BracketSearchResult SearchBracket(IDocument document, int offset)
		{
			if (offset <= 0 || offset > document.TextLength)
				return null;
			int bracket = offset - 1;
			char c = document.GetCharAt(bracket);
			int opening = OpeningBrackets.IndexOf(c), closing = ClosingBrackets.IndexOf(c);
			if (opening < 0 && closing < 0)
				return null;
			int other = FindOther(document, bracket, c, opening >= 0 ? ClosingBrackets[opening] : OpeningBrackets[closing], opening >= 0);
			if (other < 0)
				return null;
			var result = new BracketSearchResult(Math.Min(bracket, other), 1, Math.Max(bracket, other), 1);
			SearchDefinition(document, result);
			return result;
		}

		static int FindOther(IDocument document, int bracket, char same, char wanted, bool forward)
		{
			var kinds = document.GetService(typeof(ITextKindService)) as ITextKindService;
			var firstLine = document.GetLineByOffset(bracket);
			bool? isText = null;
			int depth = 0, step = forward ? 1 : -1;
			for (var line = firstLine; line != null; line = forward ? line.NextLine : line.PreviousLine) {
				if (Math.Abs(line.Offset - bracket) > MaximumSearchedLength)
					return -1;
				string text = document.GetText(line);
				bool askGrammar = kinds != null && Math.Abs(line.LineNumber - firstLine.LineNumber) <= MaximumGrammarLines;
				for (int i = isText == null ? bracket - line.Offset : forward ? 0 : text.Length - 1; i >= 0 && i < text.Length; i += step) {
					if (text[i] != same && text[i] != wanted)
						continue;
					bool isHereText = (askGrammar ? kinds.IsStringOrComment(line.Offset + i) : null) ?? IsQuoted(text, i);
					isText ??= isHereText;
					if (isHereText != isText)
						continue;
					depth += text[i] == same ? 1 : -1;
					if (depth == 0)
						return line.Offset + i;
				}
				if (isText == true)
					return -1;
			}
			return -1;
		}

		/// <summary>Where no grammar tells: a character between quotes that open and close on the line.</summary>
		static bool IsQuoted(string line, int index)
		{
			if (index > 0 && index + 1 < line.Length && line[index - 1] == '\'' && line[index + 1] == '\'')
				return true;
			bool isQuoted = false;
			for (int i = 0; i < line.Length; i++) {
				if (i == index && !isQuoted)
					return false;
				if (line[i] == '"') {
					if (isQuoted && i > index)
						return true;
					isQuoted = !isQuoted;
				} else if (line[i] == '\\' && isQuoted) {
					i++;
				}
			}
			return false;
		}

		static void SearchDefinition(IDocument document, BracketSearchResult result)
		{
			if (document.GetCharAt(result.OpeningBracketOffset) != '{')
				return;
			var line = document.GetLineByOffset(result.OpeningBracketOffset);
			while (line != null && IsBracketOnly(document.GetText(line).Trim()))
				line = line.PreviousLine;
			if (line != null) {
				result.DefinitionHeaderOffset = line.Offset;
				result.DefinitionHeaderLength = line.Length;
			}
		}

		static bool IsBracketOnly(string line)
			=> line.Length == 0 || line == "{" || line.StartsWith("//", StringComparison.Ordinal)
				|| line.StartsWith("/*", StringComparison.Ordinal) || line.StartsWith('*');
	}
	
	/// <summary>
	/// Describes a pair of matching brackets found by IBracketSearcher.
	/// </summary>
	public class BracketSearchResult
	{
		public int OpeningBracketOffset { get; private set; }
		
		public int OpeningBracketLength { get; private set; }
		
		public int ClosingBracketOffset { get; private set; }

		public int ClosingBracketLength { get; private set; }
		
		/// <summary>
		/// Gets/Sets the offset of the definition belonging to the brackets.
		/// The definition header gets shown by the <see cref="HiddenDefinitionRenderer"/>.
		/// </summary>
		public int DefinitionHeaderOffset { get; set; }
		
		/// <summary>
		/// Gets/Sets the length of the definition header belonging to the brackets.
		/// The definition header gets shown by the <see cref="HiddenDefinitionRenderer"/>.
		/// </summary>
		public int DefinitionHeaderLength { get; set; }
		
		public BracketSearchResult(int openingBracketOffset, int openingBracketLength,
		                           int closingBracketOffset, int closingBracketLength)
		{
			this.OpeningBracketOffset = openingBracketOffset;
			this.OpeningBracketLength = openingBracketLength;
			this.ClosingBracketOffset = closingBracketOffset;
			this.ClosingBracketLength = closingBracketLength;
		}
	}
}
