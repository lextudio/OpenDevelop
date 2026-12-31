using System;
using System.IO;
using ICSharpCode.TypeSystem;

namespace ICSharpCode.UnitTesting.Mtp
{
	sealed class MtpTestResult : TestResult
	{
		public MtpTestResult(string name)
			: base(name)
		{
			FullName = name;
		}

		public string FullName { get; }

		/// <summary>The test as the test host or the tree has it: names are not unique.</summary>
		public MtpTestNode Node { get; init; }

		/// <summary>A result with the message and place that the test host reports.</summary>
		public static MtpTestResult Create(string name, MtpTestNode node, TestResultType resultType)
		{
			var result = new MtpTestResult(name) {
				Node = node,
				Message = node.ErrorMessage ?? string.Empty,
				ResultType = resultType,
				StackTrace = node.ErrorStackTrace ?? string.Empty,
			};
			// Without a line of the user's code, that of the test.
			if (result.StackTraceFilePosition.IsEmpty && node.LocationFile is { Length: > 0 } file)
				result.StackTraceFilePosition = new DomRegion(file, node.LocationLineStart ?? 1, 1);
			return result;
		}

		/// <summary>
		/// Writes the result for the Output window: name and outcome, the message, and for a failure the stack. Its lines "in File:line 1"
		/// are links there. A stack without a file of this computer is followed by the place that the Error List shows.
		/// </summary>
		public void WriteTo(TextWriter output, string displayName)
		{
			output.WriteLine("{0} {1}", displayName, ResultType);
			if (!string.IsNullOrEmpty(Message))
				output.WriteLine(Message);
			if (!IsFailure)
				return;
			foreach (string line in (StackTrace ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
				output.WriteLine("   " + line);
			var place = StackTraceFilePosition;
			if (!place.IsEmpty && StackTrace?.Contains(place.FileName + ":line " + place.BeginLine, StringComparison.Ordinal) != true)
				output.WriteLine("   at " + displayName + " in " + place.FileName + ":line " + place.BeginLine);
		}
	}
}
