using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>A statement of one line that a breakpoint can be set on. Columns are 1-based.</summary>
	public readonly struct BreakpointStatement
	{
		public BreakpointStatement(int column, int endColumn, bool isFirst)
		{
			Column = column;
			EndColumn = endColumn;
			IsFirst = isFirst;
		}

		public int Column { get; }
		/// <summary>The column after the statement's last character on the same line; 0 when unknown.</summary>
		public int EndColumn { get; }
		/// <summary>The first statement of its line is what a plain line breakpoint binds to.</summary>
		public bool IsFirst { get; }
	}

	/// <summary>
	/// Picks the statement a breakpoint toggled at a caret position is meant for, so that a line holding several
	/// statements can have one breakpoint each. The debug adapter decides where a breakpoint really binds; this only
	/// chooses which column to ask for.
	/// </summary>
	public static class BreakpointStatementLocator
	{
		static readonly HashSet<string> semicolonLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
			".cs", ".csx", ".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".java", ".c", ".cc", ".cpp", ".cxx", ".h", ".hpp"
		};

		/// <summary>
		/// Whether breakpoints on a position within a line are offered for the file. Limited to languages that separate
		/// statements with ';': other documents (XAML, Razor) reach the debugger through line mappings whose columns
		/// are not statements of the document.
		/// </summary>
		public static bool SupportsColumnBreakpoints(string fileName)
		{
			return !string.IsNullOrEmpty(fileName) && semicolonLanguages.Contains(Path.GetExtension(fileName));
		}

		/// <summary>
		/// Whether a line can hold a breakpoint at all. A blank line, or one that is only a line comment, has no
		/// statement to stop on; the debug adapter would silently stop somewhere else.
		/// </summary>
		public static bool CanHoldBreakpoint(string fileName, string lineText)
		{
			if (string.IsNullOrWhiteSpace(lineText))
				return false;
			return !SupportsColumnBreakpoints(fileName) || !lineText.TrimStart().StartsWith("//", StringComparison.Ordinal);
		}

		/// <summary>
		/// Without a debug session: splits the line at each ';' outside string and character literals and before a
		/// line comment. A line without one is a single statement.
		/// </summary>
		public static BreakpointStatement FromLineText(string lineText, int caretColumn)
		{
			var statements = new List<(int Column, int EndColumn)>();
			lineText = lineText ?? string.Empty;
			int segmentStart = 0;
			char quote = '\0';
			int end = lineText.Length;
			for (int i = 0; i < lineText.Length; i++) {
				char c = lineText[i];
				if (quote != '\0') {
					if (c == '\\') i++;
					else if (c == quote) quote = '\0';
				} else if (c == '"' || c == '\'') {
					quote = c;
				} else if (c == '/' && i + 1 < lineText.Length && lineText[i + 1] == '/') {
					end = i;
					break;
				} else if (c == ';') {
					AddSegment(statements, lineText, segmentStart, i + 1);
					segmentStart = i + 1;
				}
			}
			AddSegment(statements, lineText, segmentStart, end);
			return Pick(statements, caretColumn);
		}

		/// <summary>
		/// In a debug session: from the positions the adapter offers on the line. Of those covering the caret the one
		/// starting last wins (a lambda body inside the statement that contains it).
		/// </summary>
		public static BreakpointStatement? FromAdapterLocations(IEnumerable<(int Line, int Column, int EndLine, int EndColumn)> locations, int line, int caretColumn)
		{
			var onLine = locations.Where(l => l.Line == line && l.Column > 0).OrderBy(l => l.Column).ToList();
			if (onLine.Count == 0)
				return null;
			var covering = onLine.Where(l => l.Column <= caretColumn && (l.EndLine > line || l.EndColumn >= caretColumn)).ToList();
			var picked = covering.Count > 0 ? covering[covering.Count - 1]
				: onLine.LastOrDefault(l => l.Column <= caretColumn) is var before && before.Column > 0 ? before
				: onLine[0];
			return new BreakpointStatement(picked.Column, picked.EndLine == line ? picked.EndColumn : 0, picked.Column == onLine[0].Column);
		}

		static void AddSegment(List<(int Column, int EndColumn)> statements, string lineText, int start, int end)
		{
			while (start < end && char.IsWhiteSpace(lineText[start])) start++;
			if (start < end)
				statements.Add((start + 1, end + 1));
		}

		static BreakpointStatement Pick(List<(int Column, int EndColumn)> statements, int caretColumn)
		{
			if (statements.Count == 0)
				return new BreakpointStatement(1, 0, true);
			int index = statements.FindLastIndex(s => s.Column <= caretColumn);
			if (index < 0) index = 0;
			return new BreakpointStatement(statements[index].Column, statements[index].EndColumn, index == 0);
		}
	}
}
