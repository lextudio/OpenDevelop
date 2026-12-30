using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.UnitTesting.Mtp
{
	/// <summary>
	/// What a test program writes to its console about the tests that did not pass, for a debugged run, which has no other report:
	/// "failed Name (1ms)" of Microsoft.Testing.Platform, or "Name [FAIL]" of xunit.v3's own runner. In another language nothing is found.
	/// </summary>
	static class TestHostOutput
	{
		/// <param name="Name">As the test framework writes it, with the arguments of a row.</param>
		/// <param name="StackTrace">One "at Method() in File:line 1" for each frame, as .NET writes it.</param>
		public sealed record Entry(string Name, TestResultType ResultType, string Message, string StackTrace);

		static readonly Regex platformHeader = new(@"^(?<result>failed|skipped|passed) (?<name>.+) \((?:\d+(?:d|h|m|s|ms) ?)+\)$", RegexOptions.CultureInvariant);
		static readonly Regex xunitHeader = new(@"^    (?<name>\S.*) \[(?<result>FAIL|SKIP)\]$", RegexOptions.CultureInvariant);
		static readonly Regex end = new(@"^(?:  Finished:|=== TEST EXECUTION SUMMARY|Test run summary:)", RegexOptions.CultureInvariant);
		static readonly Regex platformFrame = new(@"^    at (?<method>.+?)(?: in (?<file>.+):(?<line>\d+))?$", RegexOptions.CultureInvariant);
		static readonly Regex xunitFrame = new(@"^\s+(?:(?<file>\S.*)\((?<line>\d+),\d+\): )?at (?<method>.+)$", RegexOptions.CultureInvariant);

		public static IReadOnlyList<Entry> Read(string text)
		{
			var entries = new List<Entry>();
			string name = null;
			var result = TestResultType.None;
			bool isXunit = false, inStack = false;
			StringBuilder message = new(), stack = new();

			void Finish()
			{
				if (name != null)
					entries.Add(new Entry(name, result, message.ToString().Trim(), stack.ToString().TrimEnd()));
				name = null;
				inStack = false;
				message.Clear();
				stack.Clear();
			}

			foreach (string line in (text ?? "").Split('\n').Select(l => l.TrimEnd('\r'))) {
				var platform = platformHeader.Match(line);
				var xunit = platform.Success ? platform : xunitHeader.Match(line);
				if (xunit.Success) {
					Finish();
					isXunit = !platform.Success;
					name = xunit.Groups["name"].Value;
					result = xunit.Groups["result"].Value switch {
						"failed" or "FAIL" => TestResultType.Failure,
						"skipped" or "SKIP" => TestResultType.Ignored,
						_ => TestResultType.Success
					};
				} else if (end.IsMatch(line)) {
					Finish();
				} else if (name == null) {
					continue;
				} else if (isXunit && line.Trim() == "Stack Trace:") {
					inStack = true;
				} else if ((isXunit ? inStack ? xunitFrame.Match(line) : Match.Empty : platformFrame.Match(line)) is { Success: true } frame) {
					inStack = true;
					stack.Append("   at ").Append(frame.Groups["method"].Value);
					if (frame.Groups["file"].Success)
						stack.Append(" in ").Append(frame.Groups["file"].Value).Append(":line ").Append(frame.Groups["line"].Value);
					stack.AppendLine();
				} else if (!inStack) {
					message.AppendLine(line.StartsWith(isXunit ? "      " : "  ", StringComparison.Ordinal) ? line.Substring(isXunit ? 6 : 2) : line);
				}
			}
			Finish();
			return entries;
		}

		/// <summary>
		/// The entry of a test method: of its rows the first that failed, else the first. Frameworks write the full name, or the method's name
		/// alone, or a name the test was given, which only its stack trace tells the method of.
		/// </summary>
		public static Entry Find(IEnumerable<Entry> entries, string fullyQualifiedName)
		{
			string shortName = fullyQualifiedName.Substring(fullyQualifiedName.LastIndexOf('.') + 1);
			return entries.Where(e => IsNameOf(e.Name, fullyQualifiedName) || e.StackTrace.Contains("at " + fullyQualifiedName + "(", StringComparison.Ordinal)
					|| IsNameOf(e.Name, shortName) && !e.StackTrace.Contains("." + shortName + "(", StringComparison.Ordinal))
				.OrderBy(e => e.ResultType != TestResultType.Failure).FirstOrDefault();
		}

		static bool IsNameOf(string name, string method)
			=> name.StartsWith(method, StringComparison.Ordinal) && (name.Length == method.Length || name[method.Length] is '(' or ' ');
	}
}
