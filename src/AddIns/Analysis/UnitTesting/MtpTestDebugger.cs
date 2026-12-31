using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.UnitTesting.Mtp;

namespace ICSharpCode.UnitTesting
{
	public class MtpTestDebugger : TestDebuggerBase
	{
		readonly MtpTestProject testProject;
		IReadOnlyList<MtpTestMethod> debuggedMethods = new List<MtpTestMethod>();
		StringBuilder debugOutput = new StringBuilder();

		public MtpTestDebugger(MtpTestProject testProject, TestExecutionOptions options)
		{
			this.testProject = testProject;
		}

		/// <summary>Raised with the number of tests once they are known, as by <see cref="MtpTestRunner.TestCountDiscovered"/>.</summary>
		public event EventHandler<int> TestCountDiscovered;

		int expectedResults;

		public override int GetExpectedNumberOfTestResults(IEnumerable<ITest> selectedTests)
		{
			// All target frameworks together, though each is debugged in a run of its own.
			return expectedResults;
		}

		public override async Task RunAsync(
			IEnumerable<ITest> selectedTests,
			IProgress<double> progress,
			TextWriter output,
			CancellationToken cancellationToken)
		{
			var selectedSnapshot = selectedTests.ToList();
			var requested = await testProject.FindTestMethodsAsync(selectedSnapshot, cancellationToken);
			if (requested.Count == 0) {
				output.WriteLine("No tests to run.");
				TestCountDiscovered?.Invoke(this, 0);
				return;
			}
			var confirmed = await testProject.ConfirmTestMethodsAsync(selectedSnapshot, cancellationToken);
			if (confirmed.Count != requested.Count) {
				var names = string.Join(", ", requested.Select(method => method.FullyQualifiedName));
				var message = "The selected test was found in source but is not present in the built test assembly"
					+ (string.IsNullOrEmpty(names) ? "." : ":\n" + names)
					+ "\n\nCheck that the source file is included as a Compile item and rebuild the project.";
				output.WriteLine(message);
				await SD.MainThread.InvokeAsync(() => SD.MessageService.ShowError(message));
				return;
			}

			expectedResults = confirmed.Count;
			TestCountDiscovered?.Invoke(this, confirmed.Count);
			// Each target framework has a test program of its own.
			foreach (var group in confirmed.GroupBy(method => method.TargetFramework, StringComparer.OrdinalIgnoreCase)) {
				cancellationToken.ThrowIfCancellationRequested();
				await base.RunAsync(group.ToList(), progress, output, cancellationToken);
				await Task.Yield(); // out of the debugger's DebugStopped event before it starts the next one
			}
		}

		protected override ProcessStartInfo GetProcessStartInfo(IEnumerable<ITest> selectedTests)
		{
			var startInfo = testProject.CreateTestHostStartInfo(selectedTests);
			startInfo.RedirectStandardOutput = true; // OnDebugStopped finds the result in the debug messages, not in a terminal.
			return startInfo;
		}

		protected override void OnBeforeDebugStart(IEnumerable<ITest> selectedTests)
		{
			debuggedMethods = testProject.GetTestMethodsForSelectedTests(selectedTests);
			debugOutput = new StringBuilder();
			BaseDebuggerService.DebugMessagePrinted += OnDebugMessagePrinted;
		}

		protected override void OnDebugStopped()
		{
			BaseDebuggerService.DebugMessagePrinted -= OnDebugMessagePrinted;
			string output = debugOutput.ToString();
			var resultType = ParseSummaryResult(output, out var message);
			if (resultType == TestResultType.None)
				return;

			var entries = TestHostOutput.Read(output);
			// The host lists the tests that did not pass: the others passed, if the method of every listed failure is known.
			bool othersPassed = resultType == TestResultType.Failure && entries.Any(e => e.ResultType == TestResultType.Failure)
				&& entries.Where(e => e.ResultType == TestResultType.Failure).All(e => debuggedMethods.Any(m => TestHostOutput.Find([e], m.FullyQualifiedName) != null));
			foreach (var method in debuggedMethods) {
				// A single test may have a name of its own that says nothing about its method.
				var entry = TestHostOutput.Find(entries, method.FullyQualifiedName) ?? (debuggedMethods.Count == 1 && entries.Count == 1 ? entries[0] : null);
				OnTestFinished(this, new TestFinishedEventArgs(new MtpTestResult(method.TargetFramework + "\0" + method.DisplayName) {
					Node = method.Node,
					Message = string.IsNullOrEmpty(entry?.Message) ? message : entry.Message,
					ResultType = entry?.ResultType ?? (othersPassed ? TestResultType.Success : resultType),
					StackTrace = entry?.StackTrace ?? string.Empty
				}));
			}
		}

		void OnDebugMessagePrinted(string message)
		{
			debugOutput.Append(message);
		}

		public override void Dispose()
		{
			BaseDebuggerService.DebugMessagePrinted -= OnDebugMessagePrinted;
			base.Dispose();
		}

		static TestResultType ParseSummaryResult(string outputText, out string message)
		{
			message = null;
			if (string.IsNullOrEmpty(outputText))
				return TestResultType.None;

			var lines = outputText.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
			var summary = lines.FirstOrDefault(line => line.TrimStart().StartsWith("Test run summary:", StringComparison.Ordinal));
			if (summary != null) {
				message = summary.Trim();
				if (summary.IndexOf("Passed!", StringComparison.OrdinalIgnoreCase) >= 0)
					return TestResultType.Success;
				if (summary.IndexOf("Skipped!", StringComparison.OrdinalIgnoreCase) >= 0)
					return TestResultType.Ignored;
				if (summary.IndexOf("Failed!", StringComparison.OrdinalIgnoreCase) >= 0)
					return TestResultType.Failure;
			}

			var mtpSummary = lines.LastOrDefault(line => line.Contains("Total:", StringComparison.Ordinal)
				&& line.Contains("Errors:", StringComparison.Ordinal)
				&& line.Contains("Failed:", StringComparison.Ordinal));
			if (mtpSummary != null) {
				message = mtpSummary.Trim();
				if (ReadSummaryCount(mtpSummary, "Failed:") > 0 || ReadSummaryCount(mtpSummary, "Errors:") > 0)
					return TestResultType.Failure;
				if (ReadSummaryCount(mtpSummary, "Skipped:") >= ReadSummaryCount(mtpSummary, "Total:"))
					return TestResultType.Ignored;
				return TestResultType.Success;
			}

			return TestResultType.None;
		}

		static int ReadSummaryCount(string summary, string label)
		{
			int start = summary.IndexOf(label, StringComparison.Ordinal);
			if (start < 0)
				return 0;
			start += label.Length;
			while (start < summary.Length && char.IsWhiteSpace(summary[start]))
				start++;
			int end = start;
			while (end < summary.Length && char.IsDigit(summary[end]))
				end++;
			return int.TryParse(summary.Substring(start, end - start), out var value) ? value : 0;
		}

		static List<string> CollectFullyQualifiedNames(IEnumerable<ITest> tests)
		{
			var names = new List<string>();
			CollectFullyQualifiedNames(tests, names);
			return names;
		}

		static void CollectFullyQualifiedNames(IEnumerable<ITest> tests, List<string> results)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method) {
					results.Add(method.FullyQualifiedName);
				} else if (test.NestedTests != null) {
					CollectFullyQualifiedNames(test.NestedTests, results);
				}
			}
		}
	}
}
