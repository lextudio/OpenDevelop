#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// The event handlers of a page in an F# project. F# has no partial classes, so the methods live in a class that inherits the
	/// class of the page: <c>type Main() = inherit MainWindow()</c>. There is no F# parser in the IDE's process; the few lines that
	/// matter are found by their indentation, which F# prescribes, outside of comments and strings.
	/// </summary>
	public static class FSharpCodeBehind
	{
		/// <summary>
		/// Adds the member at the end of the first class that inherits <paramref name="pageClass"/> (the x:Class name with its
		/// namespace), unless one of that name is there. Returns the new source (null when nothing was added) and the 1-based line of
		/// the member; line is 0 when no class inherits the page's.
		/// </summary>
		public static string? AddHandler(string source, string pageClass, string handlerName, string argsType, out int line)
		{
			line = 0;
			var lines = source.Split('\n').ToList();
			var code = CodeOnly(source, out var insideText).Split('\n');
			var inherits = new Regex(@"^(?<before>.*?)\binherit\s+(?<qualifier>(\w+\.)*)" + Regex.Escape(pageClass.Split('.').Last()) + @"\s*(\(|$)");
			for (int i = 0; i < code.Length; i++) {
				var match = inherits.Match(code[i].TrimEnd());
				if (!match.Success || !("." + pageClass).EndsWith("." + match.Groups["qualifier"].Value + pageClass.Split('.').Last(), StringComparison.Ordinal))
					continue;
				var before = match.Groups["before"].Value;
				var oneLine = before.TrimEnd().EndsWith('=');
				if (!oneLine && !string.IsNullOrWhiteSpace(before))
					continue;
				var newLine = i < lines.Count - 1 ? (lines[i].EndsWith('\r') ? "\r\n" : "\n") : WpfCodeBehindHandlers.NewLineBefore(source, source.Length);
				var indent = oneLine ? before[..(before.Length - before.TrimStart().Length)] + "    " : before;
				int end = i;
				for (int next = i + 1; next < code.Length; next++) {
					if (insideText[next])
						end = next;
					else if (!string.IsNullOrWhiteSpace(code[next])) {
						if (code[next].Length - code[next].TrimStart().Length < indent.Length)
							break;
						end = next;
					}
				}
				var existing = new Regex(@"^\s*(member|override)\s+(\w+\s+)*\w+\." + Regex.Escape(handlerName) + @"\b");
				for (int member = i; member <= end; member++) {
					if (existing.IsMatch(code[member])) {
						line = member + 1;
						return null;
					}
				}
				if (oneLine) {
					// Members need the indentation of "inherit", so that gets a line of its own.
					var at = match.Groups["before"].Length;
					lines.Insert(i + 1, indent + lines[i][at..]);
					lines[i] = lines[i][..at].TrimEnd() + (newLine == "\r\n" ? "\r" : "");
					end++;
				}
				// "()" is the empty body; what is written on the line above it comes before it.
				var added = string.Join(newLine, indent + MemberText(handlerName, argsType), indent + "    ", indent + "    ()");
				if (end == lines.Count - 1)
					lines[end] = lines[end].TrimEnd('\r') + (newLine == "\r\n" ? "\r" : "");
				else if (newLine == "\r\n")
					added += "\r";
				lines.Insert(end + 1, added);
				line = end + 2;
				return string.Join("\n", lines);
			}
			return null;
		}

		/// <summary>Removes the member while it is as <see cref="AddHandler"/> wrote it; null when it is missing or has been changed.</summary>
		public static string? RemoveEmptyHandler(string source, string handlerName, string argsType)
		{
			var lines = source.Split('\n').ToList();
			var index = lines.FindIndex(text => text.Trim() == MemberText(handlerName, argsType));
			if (index < 0 || index + 2 >= lines.Count || !string.IsNullOrWhiteSpace(lines[index + 1]) || lines[index + 2].Trim() != "()")
				return null;
			// A line below that is not further left still belongs to the body.
			var next = lines.Skip(index + 3).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
			if (next != null && Indentation(next) >= Indentation(lines[index + 2]))
				return null;
			lines.RemoveRange(index, 3);
			return string.Join("\n", lines);
		}

		static int Indentation(string line) => line.Length - line.TrimStart().Length;

		/// <summary>Where the user goes on to write in the member that begins on the 1-based <paramref name="line"/>: its first expression,
		/// or the empty line above the "()" of an empty one. Line and column begin with 1; both are 0 when it has no body.</summary>
		public static (int Line, int Column) FindPlace(string source, int line)
		{
			var lines = source.Split('\n');
			var code = CodeOnly(source, out _).Split('\n');
			int depth = 0;
			int body = -1; // the line with the "=" in front of the body
			for (int i = Math.Max(0, line - 1); i < code.Length; i++) {
				for (int column = 0; column < code[i].Length; column++) {
					var character = code[i][column];
					if (body >= 0) {
						if (char.IsWhiteSpace(character))
							continue;
						return i > body + 1 && code[i].Trim() == "()" && string.IsNullOrWhiteSpace(lines[i - 1])
							? (i, lines[i - 1].TrimEnd('\r').Length + 1)
							: (i + 1, column + 1);
					}
					if (character is '(' or '[' or '{')
						depth++;
					else if (character is ')' or ']' or '}')
						depth--;
					else if (character == '=' && depth == 0)
						body = i;
				}
			}
			return (0, 0);
		}

		static string MemberText(string handlerName, string argsType)
			=> "member this." + handlerName + "(sender: obj, e: " + argsType.Replace("global::", "", StringComparison.Ordinal) + ") =";

		/// <summary>The source with blanks for its comments and the texts of its strings (their first quote stays), at the same places, and for every line whether
		/// it starts in one of them.</summary>
		static string CodeOnly(string source, out IReadOnlyList<bool> insideText)
		{
			var code = source.ToCharArray();
			var starts = new List<bool> { false };
			insideText = starts;
			int at = 0;

			bool Is(string text) => string.CompareOrdinal(source, at, text, 0, text.Length) == 0;
			void Skip(int count)
			{
				for (; count > 0 && at < source.Length; count--, at++) {
					if (source[at] == '\n')
						starts.Add(true);
					else if (source[at] != '\r')
						code[at] = ' ';
				}
			}

			while (at < source.Length) {
				if (Is("//")) {
					var end = source.IndexOf('\n', at);
					Skip((end < 0 ? source.Length : end) - at);
				} else if (Is("(*") && !Is("(*)")) {
					int depth = 0;
					do {
						if (Is("(*")) { depth++; Skip(2); }
						else if (Is("*)")) { depth--; Skip(2); }
						else Skip(1);
					} while (depth > 0 && at < source.Length);
				} else if (Is("\"\"\"")) {
					var end = source.IndexOf("\"\"\"", at + 3, StringComparison.Ordinal);
					at++;
					Skip((end < 0 ? source.Length : end + 3) - at);
				} else if (source[at] == '"') {
					bool verbatim = at > 0 && (source[at - 1] == '@' || (source[at - 1] == '$' && at > 1 && source[at - 2] == '@'));
					at++;
					while (at < source.Length) {
						if (verbatim ? Is("\"\"") : source[at] == '\\') { Skip(2); continue; }
						bool closes = source[at] == '"';
						Skip(1);
						if (closes)
							break;
					}
				} else if (Is("'\"'")) {
					Skip(3);
				} else {
					if (source[at] == '\n')
						starts.Add(false);
					at++;
				}
			}
			return new string(code);
		}
	}
}
