using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.UnitTesting.Mtp;

namespace ICSharpCode.UnitTesting
{
	public class MtpTestRunner : ITestRunner
	{
		readonly MtpTestProject testProject;

		public event EventHandler<TestFinishedEventArgs> TestFinished;

		/// <summary>Raised with the number of tests of the whole run, all target frameworks together, as soon as the MTP host
		/// has reported its complete discovered test set for
		/// a target framework - the earliest point at which the true test count (including every
		/// parameterized Theory data row, which a lazy UI tree snapshot can miss) is known. The
		/// status bar consumes this so Total matches the results that follow instead of a stale
		/// discovery-time tree count.</summary>
		public event EventHandler<int> TestCountDiscovered;

		public MtpTestRunner(MtpTestProject project, TestExecutionOptions options)
		{
			this.testProject = project;
		}

		public async Task RunAsync(
			IEnumerable<ITest> selectedTests,
			IProgress<double> progress,
			TextWriter output,
			CancellationToken cancellationToken)
		{
			// Asked again, not testProject.UsesVsTest: the build before this run may have changed it.
			if (MtpTestFramework.UsesVsTest(testProject.Project)) {
				output.WriteLine(VsTestNotice.GetText(new[] { testProject.Project.Name }));
				output.WriteLine(VsTestNotice.HelpUrl);
				return;
			}
			var testMethods = await testProject.FindTestMethodsAsync(selectedTests.ToList(), cancellationToken);
			if (testMethods.Count == 0) {
				output.WriteLine("No tests to run.");
				OnTestCountDiscovered(0);
				return;
			}

			// The same test counts once for each target framework, as in the tree. Until a framework's host has told its
			// number, that of the tree stands for it.
			var groups = testMethods.GroupBy(method => method.TargetFramework, StringComparer.OrdinalIgnoreCase).ToList();
			var counts = groups.Select(group => group.Count()).ToArray();
			for (int i = 0; i < counts.Length; i++) {
				int current = i;
				await RunTargetFrameworkAsync(groups[i].Key, groups[i].ToList(), count => {
					counts[current] = count;
					OnTestCountDiscovered(counts.Sum());
				}, output, cancellationToken);
			}
		}

		/// <summary>How many of a host's tests a run reports: those with <paramref name="selectedUids"/>, or all for null.</summary>
		internal static int CountTests(IEnumerable<MtpTestNode> discovered, IReadOnlySet<string> selectedUids)
			=> discovered.Count(node => node.NodeType == "action" && (selectedUids == null || selectedUids.Contains(node.Uid)));

		async Task RunTargetFrameworkAsync(string targetFramework, IReadOnlyList<MtpTestMethod> testMethods, Action<int> countDiscovered, TextWriter output, CancellationToken cancellationToken)
		{
			var testNodes = testMethods.Select(method => method.Node).ToList();
			var assemblyPath = MtpTestProject.ResolveAssemblyDll(testProject.Project, targetFramework);
			if (assemblyPath == null || !File.Exists(assemblyPath)) {
				output.WriteLine("Test assembly not found: " + assemblyPath);
				return;
			}
			output.WriteLine("Target framework: " + targetFramework);

			// A fresh MtpServerProcess per run (rather than a long-lived, IDE-session singleton
			// like the old VsTestRunAdapter.Instance) - this test host process is started, run to
			// completion, and torn down within this one RunAsync call, matching how a one-shot
			// `dotnet exec`/`dotnet run` invocation behaves. See doc/technotes/altcover.md for why
			// a persistent host was the leading suspect behind the AltCover zero-visits bug.
			IReadOnlyList<MtpTestNode> results, discovered;
			var reported = new Dictionary<(string Uid, string DisplayName), MtpTestNode>();
			try {
				await using var server = await MtpServerProcess.StartAsync(assemblyPath, Path.GetDirectoryName(assemblyPath), cancellationToken);
				await server.InitializeAsync(cancellationToken);

				// A test still showing its Roslyn-approximate (pre-MTP-confirmation) node has an empty
				// Uid (see MtpTestProject.BuildApproxNode) - it can never appear in a real discovered
				// set, so filtering by it would silently run nothing instead of the test the user
				// actually asked for. Fall back to running everything in this target framework instead
				// of skipping it: a safe over-approximation, matching Simple.TestService's same
				// fallback for its own unconfirmed entries.
				var hasUnconfirmedSelection = testNodes.Any(n => string.IsNullOrEmpty(n.Uid));
				var allTestsSelected = hasUnconfirmedSelection
					|| testNodes.Count == CountAllMethodsForTargetFramework(testProject.NestedTests, targetFramework);
				HashSet<string> selectedUids = allTestsSelected
					? null
					: new HashSet<string>(testNodes.Select(n => n.Uid), StringComparer.Ordinal);
				server.TestNodeUpdated += node => {
					if (!IsFinalTestResultNode(node))
						return;
					if (selectedUids != null && !selectedUids.Contains(node.Uid))
						return;
					ReportOnce(reported, targetFramework, node, output);
				};
				// Discover the complete set on this same live host before running - the earliest
				// point at which the authoritative test count (including every parameterized Theory
				// data row) is known. Report it immediately so the status bar's Total matches the
				// results that will follow, instead of a possibly-stale lazy UI tree snapshot.
				discovered = await server.DiscoverTestsAsync(cancellationToken);
				countDiscovered(CountTests(discovered, selectedUids));
				if (allTestsSelected) {
					results = await server.RunTestsAsync(cancellationToken);
				} else {
					var uidSet = new HashSet<string>(testNodes.Select(n => n.Uid), StringComparer.Ordinal);
					var filter = discovered.Where(n => uidSet.Contains(n.Uid)).ToList();
					results = filter.Count > 0
						? await server.RunTestsAsync(filter, cancellationToken)
						: Array.Empty<MtpTestNode>();
				}
			} catch (OperationCanceledException) {
				throw;
			} catch (Exception ex) {
				output.WriteLine(ex.Message);
				foreach (var method in testMethods) {
					OnTestFinished(new TestFinishedEventArgs(new MtpTestResult(targetFramework + "\0" + method.DisplayName) {
						Node = method.Node,
						Message = ex.Message,
						ResultType = TestResultType.Failure
					}));
				}
				return;
			}

			foreach (var node in results.Where(n => n.NodeType == "action"))
				ReportOnce(reported, targetFramework, node, output);

			var reportedUids = reported.Keys.Select(key => key.Uid).ToHashSet(StringComparer.Ordinal);
			foreach (var method in testMethods.Where(method => !(method.Uid.Length > 0 && reportedUids.Contains(method.Uid))
				&& !reported.Values.Any(method.Node.IsSameTest) && !HasReportedCase(method.Node, results))) {
				if (!IsKnown(method.Node, discovered)) {
					// Removed from the code since the tree was filled; the discovery after the build takes it out.
					output.WriteLine("{0} is no longer in the project.", method.DisplayName);
					continue;
				}
				string message = ICSharpCode.Core.StringParser.Format("${res:ICSharpCode.UnitTesting.NoResult}", "Microsoft.Testing.Platform");
				output.WriteLine("{0} {1}", method.DisplayName, TestResultType.Failure);
				output.WriteLine(message);
				OnTestFinished(new TestFinishedEventArgs(new MtpTestResult(targetFramework + "\0" + method.DisplayName) {
					Node = method.Node,
					Message = message,
					ResultType = TestResultType.Failure
				}));
			}
		}

		/// <summary>Whether a test that was selected before the discovery had finished has results. It is known by its method in the
		/// source only, and the host reports each row of a [Theory], or a name of its own, instead of the method.</summary>
		internal static bool HasReportedCase(MtpTestNode selected, IEnumerable<MtpTestNode> results)
		{
			if (!string.IsNullOrEmpty(selected.Uid) || selected.LocationMethodName is not string method)
				return false;
			return results.Where(IsFinalTestResultNode).Any(node => IsCaseOf(node, selected, method));
		}

		static bool IsCaseOf(MtpTestNode node, MtpTestNode selected, string method) => node.LocationType != null
			? node.LocationMethodName == method && node.LocationType.Replace('+', '.') == selected.LocationType?.Replace('+', '.')
			: node.DisplayName.Split('(')[0].Split('.')[^1] == method && node.MayBelongTo(selected.LocationType); // NUnit before version 6 reports no location

		/// <summary>Whether the test host still has a test of the tree.</summary>
		internal static bool IsKnown(MtpTestNode selected, IEnumerable<MtpTestNode> discovered)
			=> !string.IsNullOrEmpty(selected.Uid) || selected.LocationMethodName is not string method
				? discovered.Any(node => node.Uid == selected.Uid)
				: discovered.Any(node => IsCaseOf(node, selected, method));

		static int CountAllMethodsForTargetFramework(IEnumerable<ITest> tests, string targetFramework)
		{
			return tests.SelectMany(test => EnumerateMethods(new[] { test }))
				.Count(method => string.Equals(method.TargetFramework, targetFramework, StringComparison.OrdinalIgnoreCase));
		}

		static IEnumerable<MtpTestMethod> EnumerateMethods(IEnumerable<ITest> tests)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method)
					yield return method;
				else if (test.NestedTests != null)
					foreach (var nested in EnumerateMethods(test.NestedTests))
						yield return nested;
			}
		}

		static int CountAllMethods(IEnumerable<ITest> tests)
		{
			int count = 0;
			foreach (var test in tests) {
				if (test is MtpTestMethod)
					count++;
				else if (test.NestedTests != null)
					count += CountAllMethods(test.NestedTests);
			}
			return count;
		}

		static TestResultType ToResultType(string executionState)
		{
			switch (executionState) {
				case "passed":
					return TestResultType.Success;
				case "failed":
				case "timed-out":
				case "error":
				case "canceled":
					return TestResultType.Failure;
				case "skipped":
					return TestResultType.Ignored;
				default:
					return TestResultType.None;
			}
		}
		
		static bool IsFinalTestResultNode(MtpTestNode node)
		{
			if (node.NodeType != "action")
				return false;
			switch (node.ExecutionState) {
				case "passed":
				case "failed":
				case "timed-out":
				case "error":
				case "canceled":
				case "skipped":
					return true;
				default:
					return false;
			}
		}
		
		/// <summary>Reports a result while the tests run or after them, but not twice. The rows of a test may share its uid.</summary>
		internal void ReportOnce(Dictionary<(string Uid, string DisplayName), MtpTestNode> reported, string targetFramework, MtpTestNode node, TextWriter output)
		{
			if (reported.TryAdd((node.Uid, node.DisplayName), node))
				ReportTestNodeResult(targetFramework, node, output);
		}

		void ReportTestNodeResult(string targetFramework, MtpTestNode node, TextWriter output)
		{
			var converted = MtpTestResult.Create(targetFramework + "\0" + node.DisplayName, node, ToResultType(node.ExecutionState));
			converted.Duration = node.DurationMs.HasValue ? TimeSpan.FromMilliseconds(node.DurationMs.Value) : null;
			
			// Echo each result to the run's output writer (the UnitTesting output pad) - without
			// this the pad stayed completely empty after a run, with no textual record of what
			// ran or how it went.
			converted.WriteTo(output, node.DisplayName);

			OnTestFinished(new TestFinishedEventArgs(converted));
		}

		public void Dispose()
		{
		}

		void OnTestCountDiscovered(int count)
		{
			TestCountDiscovered?.Invoke(this, count);
		}

		void OnTestFinished(TestFinishedEventArgs e)
		{
			TestFinished?.Invoke(this, e);
		}
	}
}
