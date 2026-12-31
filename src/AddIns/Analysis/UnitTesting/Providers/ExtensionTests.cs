#pragma warning disable ODEXT003 // The extension test API is OpenDevelop's own.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.TypeSystem;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Testing;

namespace ICSharpCode.UnitTesting.Providers
{
	/// <summary>The test framework of the projects an extension's <see cref="TestProvider"/> serves.</summary>
	public sealed class ExtensionTestFramework : ITestFramework
	{
		public bool IsTestProject(IProject project)
			=> project?.FileName != null && ExtensionTestProvider.Find(project.FileName) != null;

		public ITestProject CreateTestProject(ITestSolution parentSolution, IProject project)
			=> new ExtensionTestProject(project, ExtensionTestProvider.Find(project.FileName)
				?? throw new InvalidOperationException("No extension test provider serves " + project.FileName));
	}

	/// <summary>
	/// A project, or a folder workspace, whose tests an extension discovers and runs: the tree is what the provider last
	/// discovered.
	/// </summary>
	public sealed class ExtensionTestProject : TestBase, ITestProject, IDisposable
	{
		readonly IProject project;
		readonly string path;
		CancellationTokenSource discovery;
		Task discoveryTask = Task.CompletedTask;
		bool disposed;

		public ExtensionTestProject(IProject project, ExtensionTestProvider provider)
		{
			this.project = project ?? throw new ArgumentNullException(nameof(project));
			path = project.FileName;
			Provider = provider ?? throw new ArgumentNullException(nameof(provider));
			BindResultToCompositeResultOfNestedTests();
			ExtensionTestProvider.TestsInvalidated += OnTestsInvalidated;
		}

		/// <summary>The tests of the folder workspace <paramref name="folder"/>, which has no project.</summary>
		public ExtensionTestProject(string folder, ExtensionTestProvider provider)
		{
			ArgumentException.ThrowIfNullOrEmpty(folder);
			path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder));
			Provider = provider ?? throw new ArgumentNullException(nameof(provider));
			BindResultToCompositeResultOfNestedTests();
			ExtensionTestProvider.TestsInvalidated += OnTestsInvalidated;
		}

		public ExtensionTestProvider Provider { get; }

		/// <summary>The project; null for a folder workspace.</summary>
		public IProject Project => project;

		/// <summary>What the provider is given: the project file's full path, or the folder workspace's.</summary>
		public string Path => path;

		public override string DisplayName => project?.Name ?? System.IO.Path.GetFileName(path);

		public override ITestProject ParentProject => this;

		public bool IsBuildNeededBeforeTestRun => false;

		/// <summary>Completes when the discovery running now (or the last one) has ended.</summary>
		public Task DiscoveryCompletion => discoveryTask;

		/// <summary>The provider's error of the last discovery, or null.</summary>
		public string DiscoveryError { get; private set; }

		protected override TestCollection InitializeNestedTests()
		{
			// The first look at the project's tests starts the first discovery.
			SD.MainThread.InvokeAsyncAndForget(() => RefreshAsync(CancellationToken.None));
			return new TestCollection();
		}

		/// <summary>Asks the provider for the project's tests again and puts them in the tree; a newer refresh cancels this one.</summary>
		public Task RefreshAsync(CancellationToken cancellationToken)
		{
			if (!SD.MainThread.CheckAccess())
				return SD.MainThread.InvokeAsync(() => RefreshAsync(cancellationToken)).Unwrap();
			discovery?.Cancel();
			var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			discovery = source;
			discoveryTask = DiscoverAsync(source);
			return discoveryTask;
		}

		async Task DiscoverAsync(CancellationTokenSource source)
		{
			IReadOnlyList<TestItem> items;
			try {
				items = await Provider.DiscoverAsync(path, source.Token);
			} catch (OperationCanceledException) when (source.IsCancellationRequested) {
				return;
			} catch (Exception ex) {
				// The tree keeps what it had: an import error in one file should not empty the pad.
				LoggingService.Warn($"{Provider.DisplayName} could not discover the tests of {path}", ex);
				DiscoveryError = ex.Message;
				return;
			}
			if (disposed || source.IsCancellationRequested)
				return;
			DiscoveryError = null;
			ExtensionTestNode.Merge(this, NestedTestCollection, items ?? Array.Empty<TestItem>());
		}

		void OnTestsInvalidated(object sender, string projectPath)
		{
			if (projectPath != null && FileUtility.IsEqualFileName(System.IO.Path.TrimEndingDirectorySeparator(projectPath), path))
				SD.MainThread.InvokeAsyncAndForget(() => { if (!disposed) RefreshAsync(CancellationToken.None); });
		}

		public IEnumerable<ITest> GetTestsForEntity(IEntity entity) => Enumerable.Empty<ITest>();

		public void NotifyParseInformationChanged(IUnresolvedFile oldUnresolvedFile, IUnresolvedFile newUnresolvedFile)
		{
		}

		public ITestRunner CreateTestRunner(TestExecutionOptions options) => new ExtensionTestRunner(this, options.UseDebugger);

		public void UpdateTestResult(TestResult result)
		{
			if (result is not ExtensionTestResult extensionResult)
				return;
			var node = Find(extensionResult.TestId) ?? AddReportedCase(extensionResult.TestId);
			node?.SetResult(result.ResultType, result.Duration);
		}

		/// <summary>The node of a test id, or null.</summary>
		public ExtensionTestNode Find(string testId)
			=> NestedTestsInitialized ? Descendants(NestedTestCollection).FirstOrDefault(n => n.Id == testId) : null;

		/// <summary>The leaves under <paramref name="tests"/>: each a test that gets a result of its own.</summary>
		internal IEnumerable<ExtensionTestNode> Leaves(IEnumerable<ITest> tests)
			=> tests.SelectMany(t => t == this ? Descendants(NestedTestCollection) : t is ExtensionTestNode n ? Descendants(new[] { n }) : Enumerable.Empty<ExtensionTestNode>())
				.Where(n => n.NestedTests.Count == 0 && n is ExtensionTestMethod)
				.Distinct();

		static IEnumerable<ExtensionTestNode> Descendants(IEnumerable<ITest> tests)
		{
			foreach (var node in tests.OfType<ExtensionTestNode>()) {
				yield return node;
				foreach (var nested in Descendants(node.NestedTests))
					yield return nested;
			}
		}

		/// <summary>
		/// A test the tree lacks, such as a case of a parameterized test made while running: put under the node whose id is the
		/// longest start of its id.
		/// </summary>
		ExtensionTestNode AddReportedCase(string testId)
		{
			if (!NestedTestsInitialized)
				return null;
			var parent = Descendants(NestedTestCollection)
				.Where(n => testId.StartsWith(n.Id, StringComparison.Ordinal))
				.OrderByDescending(n => n.Id.Length)
				.FirstOrDefault();
			if (parent == null)
				return null;
			string label = testId.Substring(parent.Id.Length).TrimStart(':', '.', '/', '\\');
			var node = ExtensionTestNode.Create(this, new TestItem(testId, label.Length > 0 ? label : testId, TestItemKind.Case));
			parent.AddReportedChild(node);
			return node;
		}

		public void Dispose()
		{
			disposed = true;
			ExtensionTestProvider.TestsInvalidated -= OnTestsInvalidated;
			discovery?.Cancel();
		}
	}

	/// <summary>One item of a provider's tree; the class name says what the Unit Tests pad and DevFlow make of it.</summary>
	public abstract class ExtensionTestNode : TestBase
	{
		readonly ExtensionTestProject project;

		protected ExtensionTestNode(ExtensionTestProject project, TestItem item)
		{
			this.project = project;
			Item = item;
		}

		public TestItem Item { get; private set; }

		public string Id => Item.Id;

		public override string DisplayName => Item.Label;

		public override ITestProject ParentProject => project;

		public TimeSpan? Duration { get; private set; }

		public new TestCollection NestedTests => NestedTestCollection;

		public override ICommand GoToDefinition => string.IsNullOrEmpty(Item.FilePath) ? base.GoToDefinition : new GoToItemCommand(Item);

		internal static ExtensionTestNode Create(ExtensionTestProject project, TestItem item) => item.Kind switch {
			TestItemKind.Folder or TestItemKind.File => new ExtensionTestNamespace(project, item),
			TestItemKind.Class => new ExtensionTestClass(project, item),
			_ => new ExtensionTestMethod(project, item),
		};

		internal void SetResult(TestResultType result, TimeSpan? duration)
		{
			if (NestedTests.Count > 0)
				return; // a group shows the result of its tests
			Result = result;
			Duration = duration;
		}

		internal void AddReportedChild(ExtensionTestNode child)
		{
			if (NestedTests.Count == 0)
				BindResultToCompositeResultOfNestedTests();
			NestedTests.Add(child);
		}

		/// <summary>
		/// Makes <paramref name="collection"/> show <paramref name="items"/>: a node whose id is still there keeps its result and
		/// takes the new label and place, new items are added and gone ones removed, in the provider's order.
		/// </summary>
		internal static void Merge(ExtensionTestProject project, TestCollection collection, IReadOnlyList<TestItem> items)
		{
			var existing = collection.OfType<ExtensionTestNode>().GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
			var wanted = new List<ExtensionTestNode>();
			foreach (var item in items) {
				if (item == null || string.IsNullOrEmpty(item.Id))
					continue;
				if (existing.TryGetValue(item.Id, out var node) && node.Item.Kind == item.Kind) {
					existing.Remove(item.Id);
					node.Item = item;
				} else {
					node = Create(project, item);
				}
				if (item.Children.Count > 0) {
					node.BindResultToCompositeResultOfNestedTests();
					Merge(project, node.NestedTests, item.Children);
				} else if (node.NestedTests.Count > 0 && node is ExtensionTestMethod) {
					// The run made cases under it; they stay until a discovery lists the test's own cases.
				} else if (node.NestedTests.Count > 0) {
					node.NestedTests.Clear();
				}
				wanted.Add(node);
			}
			using (collection.BatchUpdate()) {
				collection.RemoveAll(t => !wanted.Contains(t));
				for (int i = 0; i < wanted.Count; i++) {
					var current = collection.ToList();
					if (i < current.Count && current[i] == wanted[i])
						continue;
					collection.Remove(wanted[i]);
					collection.Insert(i, wanted[i]);
				}
			}
		}

		sealed class GoToItemCommand(TestItem item) : ICommand
		{
			public event EventHandler CanExecuteChanged { add { } remove { } }

			public bool CanExecute(object parameter) => File.Exists(item.FilePath);

			public void Execute(object parameter)
			{
				if (File.Exists(item.FilePath))
					SD.FileService.PreviewFilePosition(FileName.Create(item.FilePath), Math.Max(1, item.Line), 1);
			}
		}
	}

	/// <summary>A folder or file of tests.</summary>
	public sealed class ExtensionTestNamespace(ExtensionTestProject project, TestItem item) : ExtensionTestNode(project, item);

	/// <summary>A class of tests.</summary>
	public sealed class ExtensionTestClass(ExtensionTestProject project, TestItem item) : ExtensionTestNode(project, item);

	/// <summary>A test, or a case of a parameterized test.</summary>
	public sealed class ExtensionTestMethod(ExtensionTestProject project, TestItem item) : ExtensionTestNode(project, item);

	/// <summary>A result of an extension's test, with the id that finds its node.</summary>
	public sealed class ExtensionTestResult : TestResult
	{
		public ExtensionTestResult(string testId, string name) : base(name)
		{
			TestId = testId;
		}

		public string TestId { get; }
	}

	/// <summary>Runs an extension's tests through its provider and turns the provider's reports into pad results.</summary>
	public sealed class ExtensionTestRunner : ITestRunner
	{
		readonly ExtensionTestProject project;
		readonly bool debug;

		public ExtensionTestRunner(ExtensionTestProject project, bool debug)
		{
			this.project = project;
			this.debug = debug;
		}

		public event EventHandler<TestFinishedEventArgs> TestFinished;

		public async Task RunAsync(IEnumerable<ITest> selectedTests, IProgress<double> progress, TextWriter output, CancellationToken cancellationToken)
		{
			var selected = selectedTests.ToList();
			// Selecting the project runs all of it; otherwise the outermost selected items.
			var ids = selected.Contains(project) ? new List<string>()
				: selected.OfType<ExtensionTestNode>().Select(n => n.Id).Distinct().ToList();
			ids = ids.Where(id => !ids.Any(other => other != id && IsInside(id, other, selected))).ToList();
			var expected = project.Leaves(selected).Select(n => n.Id).ToHashSet();
			var reported = new HashSet<string>();
			var gate = new object();
			void Report(TestRunEventInfo e)
			{
				lock (gate) {
					switch (e.Kind) {
						case TestRunEventKind.Output:
							output.Write(e.Text);
							break;
						case TestRunEventKind.Result:
							reported.Add(e.TestId);
							if (expected.Count > 0)
								progress?.Report(Math.Min(1.0, (double)reported.Count(expected.Contains) / expected.Count));
							TestFinished?.Invoke(this, new TestFinishedEventArgs(ToResult(e)));
							break;
					}
				}
			}
			try {
				await project.Provider.RunAsync(project.Path, ids, debug, Report, cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
				throw;
			} catch (Exception ex) {
				lock (gate)
					output.WriteLine($"{project.Provider.DisplayName}: {ex.Message}");
			}
			if (cancellationToken.IsCancellationRequested)
				return;
			lock (gate) {
				foreach (var id in expected.Where(id => !reported.Contains(id))) {
					var missing = new ExtensionTestResult(id, project.Find(id)?.DisplayName ?? id) {
						ResultType = TestResultType.Failure,
						Message = StringParser.Format("${res:ICSharpCode.UnitTesting.NoResult}", project.Provider.DisplayName),
					};
					TestFinished?.Invoke(this, new TestFinishedEventArgs(missing));
				}
			}
		}

		/// <summary>Whether the selected node <paramref name="id"/> is inside another selected node <paramref name="other"/>.</summary>
		static bool IsInside(string id, string other, List<ITest> selected)
		{
			var outer = selected.OfType<ExtensionTestNode>().FirstOrDefault(n => n.Id == other);
			return outer != null && Contains(outer, id);
		}

		static bool Contains(ExtensionTestNode node, string id)
			=> node.NestedTests.OfType<ExtensionTestNode>().Any(n => n.Id == id || Contains(n, id));

		ExtensionTestResult ToResult(TestRunEventInfo e)
		{
			var result = new ExtensionTestResult(e.TestId, project.Find(e.TestId)?.DisplayName ?? e.TestId) {
				ResultType = e.Outcome switch {
					TestOutcome.Passed => TestResultType.Success,
					TestOutcome.Skipped => TestResultType.Ignored,
					_ => TestResultType.Failure,
				},
				Message = e.Message ?? string.Empty,
				StackTrace = e.StackTrace ?? string.Empty,
				Duration = e.DurationMilliseconds is double ms ? TimeSpan.FromMilliseconds(ms) : null,
			};
			string file = e.FilePath ?? project.Find(e.TestId)?.Item.FilePath;
			int line = e.FilePath != null ? e.Line : project.Find(e.TestId)?.Item.Line ?? 0;
			if (!string.IsNullOrEmpty(file))
				result.StackTraceFilePosition = new DomRegion(file, Math.Max(1, line), 1);
			return result;
		}

		public void Dispose()
		{
		}
	}
}
