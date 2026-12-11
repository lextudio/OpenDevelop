using System;
using System.Collections.Generic;
using System.IO;

using ICSharpCode.Core;
using ICSharpCode.TypeSystem;

namespace ICSharpCode.SharpDevelop.Parser;

/// <summary>
/// Finds the Task List comments (TODO, FIXME, ...) of a source text: one at most per line, whose token is the first word after
/// the marker of a line comment. The marker is <c>'</c> or <c>REM</c> in Visual Basic and <c>//</c> in every other language.
/// A marker inside a string literal starts no comment. This is a light scanner, not a lexer: it runs after every pause in typing.
/// </summary>
public static class CommentTagScanner
{
	static readonly HashSet<string> singleQuoteStringExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
		".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".mts", ".cts", ".dart", ".php", ".scss", ".less", ".groovy", ".gradle"
	};

	/// <summary>The literal or comment that is still open where a line ends.</summary>
	enum OpenConstruct { None, BlockComment, VerbatimString, RawString, BasicString }

	public static List<TagComment> Scan(FileName fileName, string text, IReadOnlyCollection<string> tokens)
	{
		var result = new List<TagComment>();
		if (text == null || tokens == null || tokens.Count == 0)
			return result;

		string extension = Path.GetExtension(fileName);
		bool isBasic = string.Equals(extension, ".vb", StringComparison.OrdinalIgnoreCase);
		bool isCSharp = string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);
		bool hasSingleQuoteStrings = singleQuoteStringExtensions.Contains(extension);
		var open = OpenConstruct.None;
		int rawQuotes = 0;

		using var reader = new StringReader(text);
		string line;
		for (int lineNumber = 1; (line = reader.ReadLine()) != null; lineNumber++) {
			int markerLength = 2;
			int start = isBasic
				? FindBasicComment(line, ref open, out markerLength)
				: FindLineComment(line, isCSharp, hasSingleQuoteStrings, tokens, ref open, ref rawQuotes);
			if (start < 0)
				continue;
			string body = line.Substring(start + markerLength).TrimStart();
			string token = FindToken(body, tokens);
			if (token != null)
				result.Add(new TagComment(token, new DomRegion(fileName, lineNumber, start + 1), body.Substring(token.Length)));
		}
		return result;
	}

	static string FindToken(string body, IReadOnlyCollection<string> tokens)
	{
		foreach (string token in tokens) {
			if (body.StartsWith(token, StringComparison.Ordinal))
				return token;
		}
		return null;
	}

	static int FindBasicComment(string line, ref OpenConstruct open, out int markerLength)
	{
		markerLength = 1;
		for (int i = 0; i < line.Length; i++) {
			char c = line[i];
			// A doubled quote inside a string closes and opens it again. A string can span lines.
			if (c == '"') {
				open = open == OpenConstruct.BasicString ? OpenConstruct.None : OpenConstruct.BasicString;
			} else if (open == OpenConstruct.BasicString) {
				continue;
			} else if (c == '\'' || c == '\u2018' || c == '\u2019') {
				return i;
			} else if ((c == 'R' || c == 'r') && string.Compare(line, i, "REM", 0, 3, StringComparison.OrdinalIgnoreCase) == 0
			           && (i == 0 || !IsBasicNamePart(line[i - 1])) && (i + 3 == line.Length || char.IsWhiteSpace(line[i + 3]))) {
				markerLength = 3;
				return i;
			}
		}
		return -1;
	}

	// "x.Rem" and "[Rem]" are names, not comments.
	static bool IsBasicNamePart(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '.' || c == '[';

	static int FindLineComment(string line, bool isCSharp, bool hasSingleQuoteStrings, IReadOnlyCollection<string> tokens,
	                           ref OpenConstruct open, ref int rawQuotes)
	{
		int i = 0;
		while (i < line.Length) {
			char c = line[i];
			char next = i + 1 < line.Length ? line[i + 1] : '\0';
			switch (open) {
				case OpenConstruct.BlockComment:
					if (c == '*' && next == '/') {
						open = OpenConstruct.None;
						i += 2;
						continue;
					}
					// Commented-out code keeps its tasks.
					if (c == '/' && next == '/' && FindToken(line.Substring(i + 2).TrimStart(), tokens) != null)
						return i;
					i++;
					continue;
				case OpenConstruct.VerbatimString:
					if (c == '"' && next == '"') {
						i += 2;
						continue;
					}
					if (c == '"')
						open = OpenConstruct.None;
					i++;
					continue;
				case OpenConstruct.RawString:
					int closing = c == '"' ? CountQuotes(line, i) : 0;
					if (closing >= rawQuotes)
						open = OpenConstruct.None;
					i += Math.Max(1, closing);
					continue;
			}

			if (c == '/' && next == '/')
				return i;
			if (c == '/' && next == '*') {
				open = OpenConstruct.BlockComment;
				i += 2;
			} else if (c == '"') {
				int quotes = isCSharp ? CountQuotes(line, i) : 1;
				if (quotes >= 3) {
					open = OpenConstruct.RawString;
					rawQuotes = quotes;
					i += quotes;
				} else if (isCSharp && (i > 0 && line[i - 1] == '@' || i > 1 && line[i - 1] == '$' && line[i - 2] == '@')) {
					open = OpenConstruct.VerbatimString;
					i++;
				} else {
					i = SkipString(line, i);
				}
			} else if (c == '`' || c == '\'' && hasSingleQuoteStrings) {
				i = SkipString(line, i);
			} else if (c == '\'') {
				// A character literal, if it is one: an apostrophe can also be part of a name or of a number.
				if (next == '\\') {
					int end = line.IndexOf('\'', Math.Min(i + 3, line.Length));
					i = end >= 0 ? end + 1 : i + 1;
				} else {
					i += i + 2 < line.Length && line[i + 2] == '\'' ? 3 : 1;
				}
			} else {
				i++;
			}
		}
		return -1;
	}

	static int CountQuotes(string line, int start)
	{
		int end = start;
		while (end < line.Length && line[end] == '"')
			end++;
		return end - start;
	}

	/// <summary>The position after the string that starts at <paramref name="start"/>, or after its quote if the line does not close it.</summary>
	static int SkipString(string line, int start)
	{
		for (int i = start + 1; i < line.Length; i++) {
			if (line[i] == '\\')
				i++;
			else if (line[i] == line[start])
				return i + 1;
		}
		return start + 1;
	}
}
