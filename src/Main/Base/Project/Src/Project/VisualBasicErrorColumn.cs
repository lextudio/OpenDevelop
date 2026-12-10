using System;
using System.IO;
using System.Linq;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// The Visual Basic compiler prints columns that count every tab as four characters, while the C# compiler and the
	/// editor count it as one, so on a line indented with tabs the Error List would point too far to the right.
	/// </summary>
	public static class VisualBasicErrorColumn
	{
		const int TabWidth = 4;

		/// <summary>The editor's column for a position in a build's output; the same column for any file but Visual Basic source.</summary>
		public static int FromBuildOutput(string fileName, int line, int column)
		{
			if (line < 1 || !fileName.EndsWith(".vb", StringComparison.OrdinalIgnoreCase))
				return column;
			try {
				return FromLine(File.ReadLines(fileName).ElementAtOrDefault(line - 1), column);
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) {
				return column;
			}
		}

		public static int FromLine(string text, int column)
		{
			if (text == null)
				return column;
			int printed = 1;
			int index = 0;
			while (index < text.Length && printed < column)
				printed += text[index++] == '\t' ? TabWidth : 1;
			// Past the end of the line, what is left is counted as it was printed.
			return index + 1 + Math.Max(0, column - printed);
		}
	}
}
