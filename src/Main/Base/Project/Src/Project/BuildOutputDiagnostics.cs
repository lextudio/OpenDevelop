using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>The errors and warnings in the console output of <c>dotnet build</c>.</summary>
	public static class BuildOutputDiagnostics
	{
		/// <summary>The project MSBuild appends to a diagnostic: "... [/path/x.csproj::TargetFramework=net10.0]".</summary>
		static readonly Regex DiagnosticProject = new Regex(@"\[(?<project>[^\[\]]+?)(::[^\]]*)?\]$", RegexOptions.Compiled);

		/// <summary>The project file named at the end of a trimmed output line, or an empty string.</summary>
		public static string ProjectOf(string line) => DiagnosticProject.Match(line).Groups["project"].Value;

		// Standard MSBuild diagnostic line shape:
		//   /path/File.cs(12,34): error CS1002: ; expected [/path/Project.csproj]
		//   /path/File.cs(12,34): warning CS0168: The variable 'x' is declared but never used [/path/Project.csproj]
		// Roslyn also emits a 4-number span variant for multi-position diagnostics -
		// (startLine,startColumn,endLine,endColumn) - e.g.:
		//   /path/File.cs(3,50,3,56): error CS1002: ; expected [/path/Project.csproj]
		// The trailing ",endLine,endColumn)" group is optional so both shapes match; only the
		// start position is reported (matching the plain 2-number shape's granularity).
		// An Error task gives no code ("error : text"), and a position can be the line alone.
		static readonly Regex DiagnosticLine = new Regex(
			@"^(?<file>.*?)\((?<line>\d+)(?:,(?<column>\d+)(?:,\d+,\d+)?)?\):\s*(?<severity>error|warning)\s+(?<code>[A-Za-z0-9]+)?\s*:\s*(?<text>.*?)(\s*\[.*\])?$",
			RegexOptions.Compiled);

		// No position: about a whole file, as NuGet's are, or only with the name of the tool, which stands for the project:
		//   /path/Project.csproj : error NU1101: Unable to find package X. No packages exist with this id in source(s): nuget.org
		//   CSC : error CS5001: Program does not contain a static 'Main' method suitable for an entry point [/path/Project.csproj]
		static readonly Regex DiagnosticLineWithoutPosition = new Regex(
			@"^(?:(?<file>\S.*?[./\\].*?)|[A-Za-z]+)\s+:\s+(?<severity>error|warning)\s+(?<code>[A-Za-z0-9]+)?\s*:\s*(?<text>.*?)(\s*\[.*\])?$",
			RegexOptions.Compiled);

		// A source generator reports a diagnostic on a file that is not part of the compilation (the LibreWPF XAML generator reads
		// MainWindow.xaml as an additional file) without a source location, so MSBuild prints the tool first and the generator
		// puts the XAML position into the message:
		//   CSC : error LWXSG0011: /path/MainWindow.xaml(9,31): '{async ...}' is an async lambda; ... [/path/Project.csproj]
		// The same group names as DiagnosticLine, so the Error List names the XAML file and line the author wrote.
		static readonly Regex GeneratorDiagnosticLine = new Regex(
			@"^[A-Za-z]+\s*:\s*(?<severity>error|warning)\s+(?<code>[A-Za-z0-9]+)\s*:\s*(?<file>.*?)\((?<line>\d+),(?<column>\d+)(?:,\d+,\d+)?\):\s*(?<text>.*?)(\s*\[.*\])?$",
			RegexOptions.Compiled);

		// MSBuild prints file and code before each line of a message, so the stack trace in that of MSB3103 (an invalid .resx file) looks like more errors:
		//   /path/Bad.resx : error MSB3103:    at System.Xml.XmlTextReaderImpl.Throw(Exception e) [/path/Project.csproj]
		static readonly Regex StackFrameLine = new Regex(@"^.*?\s:\s+(?:error|warning)\s+MSB\d+\s*:\s*at\s\S+\(", RegexOptions.Compiled);

		// MSB3103 has the position only at the end of its message:
		//   /path/Bad.resx : error MSB3103: Invalid Resx file. System.Xml.XmlException: 'B' is an unexpected token. Line 7, position 14. [/path/Project.csproj]
		static readonly Regex InvalidResxPosition = new Regex(@"\bLine (?<line>\d+), position (?<column>\d+)\.$", RegexOptions.Compiled);

		/// <summary>Reads one trimmed output line as a diagnostic.</summary>
		public static Match Match(string line)
		{
			var match = DiagnosticLine.Match(line);
			if (!match.Success)
				match = GeneratorDiagnosticLine.Match(line);
			return match.Success ? match : StackFrameLine.IsMatch(line) ? System.Text.RegularExpressions.Match.Empty : DiagnosticLineWithoutPosition.Match(line);
		}

		/// <summary>The file a diagnostic is about: the project when the line names only a tool.</summary>
		public static string FileOf(string line, Match match)
			=> match.Groups["file"].Value is { Length: > 0 } file ? file : ProjectOf(line);

		public static BuildError CreateError(string fileName, Match match)
		{
			string code = match.Groups["code"].Value, text = match.Groups["text"].Value.Trim();
			var position = !match.Groups["line"].Success && code == "MSB3103" ? InvalidResxPosition.Match(text) : match;
			int line = position.Groups["line"].Success ? int.Parse(position.Groups["line"].Value) : -1;
			int column = position.Groups["column"].Success
				? VisualBasicErrorColumn.FromBuildOutput(fileName, line, int.Parse(position.Groups["column"].Value)) : -1;
			return new BuildError(fileName, line, column, code, text) {
				IsWarning = match.Groups["severity"].Value == "warning"
			};
		}

		/// <summary>
		/// What makes two output lines the same diagnostic: MSBuild repeats every one in its closing summary, and a
		/// multi-targeted project reports it once per TFM. The text belongs to it, because one position can hold several
		/// diagnostics with the same code (CS0535 for each interface member a class does not implement).
		/// </summary>
		public static string Key(string line, Match match)
			=> string.Join("|", ProjectOf(line), match.Groups["file"].Value,
				match.Groups["line"].Value, match.Groups["column"].Value, match.Groups["code"].Value, match.Groups["text"].Value);

		/// <summary>The diagnostics in the output of a build, each of them once.</summary>
		public static IReadOnlyList<BuildError> Read(IEnumerable<string> outputLines)
		{
			var seen = new HashSet<string>(StringComparer.Ordinal);
			var diagnostics = new List<BuildError>();
			foreach (string outputLine in outputLines) {
				string line = outputLine.Trim();
				var match = Match(line);
				if (match.Success && seen.Add(Key(line, match)))
					diagnostics.Add(CreateError(FileOf(line, match), match));
			}
			return diagnostics;
		}
	}
}
