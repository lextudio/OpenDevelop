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

		/// <summary>A result with the message and place that the test host reports.</summary>
		public static MtpTestResult Create(string name, MtpTestNode node, TestResultType resultType)
		{
			var result = new MtpTestResult(name) {
				Message = node.ErrorMessage ?? string.Empty,
				ResultType = resultType,
				StackTrace = node.ErrorStackTrace ?? string.Empty,
			};
			// Without a line of the user's code, that of the test.
			if (result.StackTraceFilePosition.IsEmpty && node.LocationFile is { Length: > 0 } file)
				result.StackTraceFilePosition = new DomRegion(file, node.LocationLineStart ?? 1, 1);
			return result;
		}
	}
}
