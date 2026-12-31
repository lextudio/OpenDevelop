#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.TypeSystem;
using ICSharpCode.UnitTesting.Mtp;
using ICSharpCode.UnitTesting.Simple;
using OpenDevelop.Extensibility;

namespace ICSharpCode.UnitTesting
{
	public class MtpTestProject : TestProjectBase, IDisposable
	{
		IReadOnlyDictionary<string, IReadOnlyList<MtpTestNode>> discoveredNodesByTargetFramework
			= new Dictionary<string, IReadOnlyList<MtpTestNode>>(StringComparer.OrdinalIgnoreCase);
		DateTime? lastBuildTime;
		bool discoveryInProgress;
		/// <summary>Bumped (on the UI thread) when an MTP discovery replaces the tree: approximate scans started
		/// before that are stale.</summary>
		int authoritativeRevision;
		/// <summary>Approximate scans started / the newest one applied (UI thread): an older scan never overwrites a newer one.</summary>
		int approximateScansStarted, approximateScanApplied;
		Task approximateScan = Task.CompletedTask;
		int suppressBuildDiscoveryCount;
		bool disposed;

		public MtpTestProject(IProject project)
			: base(project)
		{
			UsesVsTest = MtpTestFramework.UsesVsTest(project);
			lastBuildTime = GetAssemblyLastWriteTime();
			SD.BuildService.BuildFinished += OnBuildFinished;
			FileUtility.FileSaved += OnFileSaved;
		}

		/// <summary>
		/// The project is made for VSTest. Its tests are listed from the source, but its assembly has no
		/// Microsoft.Testing.Platform server to discover or run them with. Fixed for the life of this object:
		/// <see cref="TestSolution"/> creates a new one when the project changes sides.
		/// </summary>
		internal bool UsesVsTest { get; }

		/// <summary>
		/// The test-tree model is recreated whenever a project leaves a solution or changes test
		/// framework. It subscribes to process-wide events, so removing it from the visual tree is
		/// not enough: without this teardown every stale instance re-runs discovery after later
		/// builds of a project with the same output, multiplying MTP hosts and starving the IDE.
		/// </summary>
		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			SD.BuildService.BuildFinished -= OnBuildFinished;
			FileUtility.FileSaved -= OnFileSaved;
		}

		protected override void OnNestedTestsInitialized()
		{
			// Deliberately does NOT chain to TestProjectBase.OnNestedTestsInitialized (that does
			// the old Roslyn/parser-based type walk this class replaced with MTP discovery), but
			// MUST still restore the composite-result binding that TestBase sets up - without this
			// the project node's Result stayed None forever, so a failing test coloured its
			// class/namespace nodes but the colour never propagated up to the project node or the
			// "All Tests" solution root above it.
			RebindCompositeResultToNestedTests();
			PopulateApproxTreeFromRoslyn();
			_ = TriggerDiscoveryAsync();
		}

		// Fast, approximate pass: a syntax-only Roslyn scan of the project's evaluated Compile items (see
		// RoslynTestScanner and doc/technotes/unit-testing.md), so the tree shows candidate tests
		// immediately instead of staying empty for the ~30-60s an MTP discovery round trip can
		// take. TriggerDiscoveryAsync's real MTP pass replaces discoveredNodesByTargetFramework (and
		// rebuilds the tree via the same PopulateTree call) once it completes, same as it always
		// did - this just seeds it with an approximate answer first instead of nothing.
		/// <summary>Completes when the latest approximate Roslyn scan has been applied to the tree (or discarded).</summary>
		public Task ApproximateScanCompletion => approximateScan;

		void PopulateApproxTreeFromRoslyn()
		{
			// FileSaved can fire repeatedly while the workbench is opening/restoring documents.
			// Before the Unit Tests tree has been expanded there is no collection to update; doing a
			// full source scan followed by PopulateTree() merely returns immediately. In a full UI
			// run that became a save/log feedback storm (millions of calls while initialized=false),
			// starving unrelated DevFlow and language-service work. OnNestedTestsInitialized always
			// invokes this method once the collection exists, so skipping this pre-initialization
			// work loses neither the fast approximation nor the authoritative MTP pass.
			if (!NestedTestsInitialized)
				return;
			approximateScan = PopulateApproxTreeFromRoslynAsync();
		}

		/// <summary>
		/// Parses the project's sources off the UI thread (seconds for a large test project; done on the UI
		/// thread it froze the IDE after opening a solution with many test projects) and applies the result on
		/// it, unless the tree was replaced meanwhile - e.g. by an MTP discovery, which is authoritative.
		/// </summary>
		async Task PopulateApproxTreeFromRoslynAsync()
		{
			try {
				int revision = authoritativeRevision;
				int scan = ++approximateScansStarted;
				var sourceFiles = GetCompileSourceFiles();
				var targetFrameworks = GetTargetFrameworks();
				var approx = await Task.Run(() => {
					var candidates = RoslynTestScanner.ScanFiles(sourceFiles);
					if (candidates.Count == 0)
						return null;
					var nodesByTargetFramework = new Dictionary<string, IReadOnlyList<MtpTestNode>>(StringComparer.OrdinalIgnoreCase);
					foreach (var targetFramework in targetFrameworks)
						nodesByTargetFramework[targetFramework] = candidates.Select(BuildApproxNode).ToList();
					return nodesByTargetFramework;
				});
				if (approx == null)
					return;
				await SD.MainThread.InvokeAsync(() => {
					if (disposed || revision != authoritativeRevision || scan < approximateScanApplied)
						return; // superseded by an MTP discovery or a newer scan
					approximateScanApplied = scan;
					ReplaceDiscoveredNodes(approx, confirmedFrameworks: null);
				});
			} catch (Exception ex) {
				SD.Log.Warn("Roslyn approximate test scan failed: " + ex.Message);
			}
		}

		/// <summary>Replaces the discovered tests and refreshes the tree. UI thread only.</summary>
		/// <param name="confirmedFrameworks">The target frameworks whose test host answered; null for the scan of the sources.</param>
		void ReplaceDiscoveredNodes(IReadOnlyDictionary<string, IReadOnlyList<MtpTestNode>> nodesByTargetFramework, IReadOnlySet<string>? confirmedFrameworks)
		{
			discoveredNodesByTargetFramework = nodesByTargetFramework;
			if (confirmedFrameworks != null)
				authoritativeRevision++;
			PopulateTree(confirmedFrameworks);
			ApplyPendingResults();
		}

		IReadOnlyList<string> GetCompileSourceFiles()
		{
			var projectDirectory = Project.Directory?.ToString();
			if (string.IsNullOrEmpty(projectDirectory))
				return Array.Empty<string>();

			if (Project is MSBuildBasedProject msbuildProject && msbuildProject.IsSdkStyleProject) {
				return msbuildProject.GetEvaluatedProjectItems()
					.Where(item => string.Equals(item.ItemType, "Compile", StringComparison.OrdinalIgnoreCase))
					.Select(item => ResolveProjectItemPath(projectDirectory, item.EvaluatedInclude))
					.Where(File.Exists)
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.ToArray();
			}

			return Project.GetItemsOfType(ItemType.Compile)
				.Select(item => item.FileName?.ToString())
				.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path))
				.Cast<string>()
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		static string ResolveProjectItemPath(string projectDirectory, string include)
		{
			return Path.IsPathRooted(include) ? include : Path.GetFullPath(Path.Combine(projectDirectory, include));
		}

		// A synthetic MtpTestNode standing in for a not-yet-MTP-confirmed candidate. Uid is
		// deliberately empty (never a valid MTP uid) rather than a made-up value, so
		// MtpTestRunner's unconfirmed-selection guard can detect it cheaply via
		// string.IsNullOrEmpty rather than needing a separate "is this real" flag threaded through
		// MtpTestMethod/MtpTestNode.
		static MtpTestNode BuildApproxNode(RoslynTestCandidate candidate)
		{
			var payload = new Dictionary<string, object?> {
				["uid"] = string.Empty,
				["display-name"] = candidate.DisplayName,
				["node-type"] = "action",
				["location.type"] = candidate.TypeFullName,
				["location.method"] = candidate.MethodName,
			};
			return MtpTestNode.FromJson(JsonSerializer.SerializeToElement(payload));
		}

		// The in-flight (or last completed) discovery pass, so callers can await completion instead
		// of polling the tree and guessing when it has settled. Never faulted: DiscoverTestsAsync
		// handles its own exceptions.
		Task discoveryTask = Task.CompletedTask;

		Task TriggerDiscoveryAsync(CancellationToken cancellationToken = default)
		{
			if (UsesVsTest)
				return Task.CompletedTask;
			if (discoveryInProgress)
				return discoveryTask;

			discoveryInProgress = true;
			return discoveryTask = DiscoverTestsAsync(cancellationToken);
		}

		/// <summary>
		/// Starts a fresh MTP discovery pass (unless one is already in flight) and returns a task
		/// that completes once the tree reflects its result. Discovery otherwise runs only once
		/// (lazily, on first <see cref="TestBase.NestedTests"/> access) and again after every build
		/// (OnBuildFinished), so an explicit "Refresh Tests" action needs this entry point.
		/// </summary>
		/// <param name="cancellationToken">Abandons the pass; the tree keeps whatever it had.</param>
		public Task RefreshAsync(CancellationToken cancellationToken = default) => TriggerDiscoveryAsync(cancellationToken);

		/// <summary>
		/// Temporarily prevents BuildFinished from starting an MTP host. Code coverage builds
		/// immediately before AltCover rewrites the output directory in place; allowing discovery
		/// to overlap that rewrite makes the host lose its JSON-RPC connection or read corrupt
		/// metadata. Explicit/manual discovery remains available while this scope is active.
		/// </summary>
		public IDisposable SuppressBuildDiscovery()
		{
			Interlocked.Increment(ref suppressBuildDiscoveryCount);
			return new DiscoverySuppression(this);
		}

		async Task DiscoverTestsAsync(CancellationToken cancellationToken)
		{
			// Start with the approximate tree. Each successful MTP result replaces its TFM, while
			// an unavailable runtime or unbuilt target keeps the stable Roslyn fallback. Clearing a
			// failed TFM here used to remove its expanded tree node underneath WPF input handling.
			// The approximate scan started with the tree runs in the background: wait for it, so its candidates
			// are the fallback for target frameworks MTP cannot discover.
			await approximateScan;
			var discovered = new Dictionary<string, IReadOnlyList<MtpTestNode>>(
				discoveredNodesByTargetFramework,
				StringComparer.OrdinalIgnoreCase);
			var confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			try {
				foreach (var targetFramework in GetTargetFrameworks()) {
					try {
						var assemblyPath = ResolveAssemblyDll(Project, targetFramework);
						if (assemblyPath == null || !File.Exists(assemblyPath))
							continue;

						cancellationToken.ThrowIfCancellationRequested();
						await using var server = await MtpServerProcess.StartAsync(assemblyPath, Path.GetDirectoryName(assemblyPath), cancellationToken);
						await server.InitializeAsync(cancellationToken);
						discovered[targetFramework] = await server.DiscoverTestsAsync(cancellationToken);
						confirmed.Add(targetFramework);
					} catch (OperationCanceledException) {
						throw;
					} catch (Exception ex) {
						SD.Log.Warn("MTP discovery failed for " + Project.Name + " " + targetFramework + ": " + ex.Message);
					}
				}
			} catch (OperationCanceledException) {
				// The user cancelled from the status bar: leave the tree exactly as it was rather
				// than reporting a failure for something they asked to stop.
			} finally {
				if (confirmed.Count > 0)
					await SD.MainThread.InvokeAsync(() => ReplaceDiscoveredNodes(discovered, confirmed));
				discoveryInProgress = false;
			}
		}

		void PopulateTree(IReadOnlySet<string>? confirmedFrameworks = null)
		{
			if (!NestedTestsInitialized)
				return;

			var collection = base.NestedTestCollection;
			var ordered = discoveredNodesByTargetFramework
				.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
				.ToList();
			var existing = collection.OfType<MtpTargetFramework>()
				.ToDictionary(f => f.TargetFramework, StringComparer.OrdinalIgnoreCase);

			// Refresh in place, reusing the existing model objects for frameworks (and, inside
			// UpdateTree, namespaces/classes/methods) whose names the new discovery still
			// reports. ModelCollectionTreeNode keys child nodes by model identity, so a wholesale
			// Clear+rebuild would drop every node's IsExpanded - silently collapsing whatever the
			// user (or a test) had expanded whenever a build-triggered re-discovery lands
			// (measured in the integration suite: the Unit Tests pad's expanded chain vanished
			// mid-test and its rows never rendered).
			foreach (var gone in collection.OfType<MtpTargetFramework>()
				         .Where(f => !ordered.Any(p => string.Equals(p.Key, f.TargetFramework, StringComparison.OrdinalIgnoreCase)))
				         .ToList())
				collection.Remove(gone);

			foreach (var pair in ordered) {
				if (existing.TryGetValue(pair.Key, out var framework)) {
					MtpTestTreeBuilder.UpdateTree(this, framework.NestedTests, pair.Value, pair.Key, confirmedFrameworks?.Contains(pair.Key) == true);
				} else {
					var created = new MtpTargetFramework(this, pair.Key);
					MtpTestTreeBuilder.BuildTree(this, created.NestedTests, pair.Value, pair.Key);
					collection.Add(created);
				}
			}
		}

		void OnBuildFinished(object? sender, BuildEventArgs args)
		{
			if (disposed)
				return;
			if (!args.Projects.Contains(Project))
				return;
			if (Volatile.Read(ref suppressBuildDiscoveryCount) != 0)
				return;

			var buildTime = GetAssemblyLastWriteTime();
			if (buildTime.HasValue && lastBuildTime.HasValue && buildTime <= lastBuildTime)
				return;

			AddInLog.Log.Debug($"[StreamDiag] MtpTestProject.OnBuildFinished triggering re-discovery (project={DisplayName}) t={DateTime.UtcNow:HH:mm:ss.fff}");
			lastBuildTime = buildTime;
			_ = TriggerDiscoveryAsync();
		}

		void OnFileSaved(object? sender, FileNameEventArgs e)
		{
			if (disposed)
				return;
			if (!NestedTestsInitialized)
				return;
			if (string.IsNullOrEmpty(e?.FileName))
				return;

			var savedFile = e.FileName;
			try
			{
				var sourceFiles = GetCompileSourceFiles();
				if (sourceFiles.Any(f => string.Equals(f, savedFile, StringComparison.OrdinalIgnoreCase)))
				{
					AddInLog.Log.Debug($"[StreamDiag] MtpTestProject.OnFileSaved triggering approximate Roslyn scan for {savedFile}");
					PopulateApproxTreeFromRoslyn();
				}
			}
			catch (ObjectDisposedException)
			{
				// Project was disposed during solution close — ignore.
			}
		}

		sealed class DiscoverySuppression : IDisposable
		{
			MtpTestProject? owner;

			public DiscoverySuppression(MtpTestProject owner)
			{
				this.owner = owner;
			}

			public void Dispose()
			{
				var value = Interlocked.Exchange(ref owner, null);
				if (value != null)
					Interlocked.Decrement(ref value.suppressBuildDiscoveryCount);
			}
		}

		DateTime? GetAssemblyLastWriteTime()
		{
			return GetTargetFrameworks()
				.Select(targetFramework => ResolveAssemblyDll(Project, targetFramework))
				.Where(path => path != null && File.Exists(path))
				.Select(path => (DateTime?)File.GetLastWriteTime(path))
				.DefaultIfEmpty(null)
				.Max();
		}

		public override ITestRunner CreateTestRunner(TestExecutionOptions options)
		{
			// The runner tells the user that it cannot run a VSTest project; a debugger would start its assembly.
			if (options.UseDebugger && !UsesVsTest)
				return new MtpTestDebugger(this, options);
			return new MtpTestRunner(this, options);
		}

		public override IEnumerable<ITest> GetTestsForEntity(IEntity entity)
		{
			return Enumerable.Empty<ITest>();
		}

		public override void UpdateTestResult(TestResult result)
		{
			// Match the incoming result back to the MtpTestMethod it belongs to: by the uid of the test
			// host, else by the display name and the class (see MtpTestNode.IsSameTest).
			var resultName = result is MtpTestResult mtpResult ? mtpResult.FullName : result.Name;
			var node = (result as MtpTestResult)?.Node;
			var separator = resultName.IndexOf('\0');
			var targetFramework = separator >= 0 ? resultName.Substring(0, separator) : null;
			var displayName = separator >= 0 ? resultName.Substring(separator + 1) : resultName;
			var nestedTests = NestedTestCollection;
			AddInLog.Log.Debug($"[StreamDiag] MtpTestProject.UpdateTestResult name={displayName} tfm={targetFramework} nestedTestsInstance={nestedTests.GetHashCode()} discoveryInProgress={discoveryInProgress} t={DateTime.UtcNow:HH:mm:ss.fff}");
			var method = FindTestMethod(nestedTests, targetFramework, displayName, node);
			if (method != null) {
				AddInLog.Log.Debug($"[StreamDiag] MtpTestProject.UpdateTestResult MATCHED name={displayName} methodInstance={method.GetHashCode()} settingResult={result.ResultType} t={DateTime.UtcNow:HH:mm:ss.fff}");
				method.SetResult(result.ResultType);
				method.SetDuration(result.Duration);
			} else {
				// A test the tree does not know yet: a data row of a theory, which the test host reports only once it has run
				// (discovery lists the method alone). The discovery that follows the run adds the row; it gets this result then.
				AddInLog.Log.Debug($"[StreamDiag] MtpTestProject.UpdateTestResult NO MATCH for name={displayName} tfm={targetFramework} - kept for the next discovery t={DateTime.UtcNow:HH:mm:ss.fff}");
				pendingResults[(targetFramework, node?.Uid ?? string.Empty, displayName)] = (node, result.ResultType, result.Duration);
			}
		}

		/// <summary>Results of tests the tree did not have yet, by target framework, uid and display name, until a discovery adds them.</summary>
		readonly Dictionary<(string? TargetFramework, string Uid, string DisplayName), (MtpTestNode? Node, TestResultType Result, TimeSpan? Duration)> pendingResults = new();

		/// <summary>Gives each result in <see cref="pendingResults"/> to the test the tree now has for it.</summary>
		void ApplyPendingResults()
		{
			if (pendingResults.Count == 0 || !NestedTestsInitialized)
				return;
			var nestedTests = base.NestedTestCollection;
			foreach (var pending in pendingResults.ToList()) {
				var method = FindTestMethod(nestedTests, pending.Key.TargetFramework, pending.Key.DisplayName, pending.Value.Node);
				if (method == null)
					continue;
				method.SetResult(pending.Value.Result);
				method.SetDuration(pending.Value.Duration);
				pendingResults.Remove(pending.Key);
			}
		}

		/// <summary>The test of a result: that with the uid of <paramref name="node"/>, else that with the name in the class of it.</summary>
		internal static MtpTestMethod? FindTestMethod(IEnumerable<ITest> tests, string? targetFramework, string name, MtpTestNode? node)
			=> (node is { Uid.Length: > 0 } ? FindTestMethod(tests, targetFramework, method => method.Uid == node.Uid) : null)
				?? FindTestMethod(tests, targetFramework, method => method.DisplayName == name && node?.MayBelongTo(method.Node.DeclaringType) != false);

		static MtpTestMethod? FindTestMethod(IEnumerable<ITest> tests, string? targetFramework, Func<MtpTestMethod, bool> isWanted)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method && isWanted(method)
				    && (targetFramework == null || string.Equals(method.TargetFramework, targetFramework, StringComparison.OrdinalIgnoreCase)))
					return method;
				if (test.NestedTests != null) {
					var found = FindTestMethod(test.NestedTests, targetFramework, isWanted);
					if (found != null)
						return found;
				}
			}
			return null;
		}

		protected override bool IsTestClass(ITypeDefinition typeDefinition)
		{
			return false;
		}

		protected override ITest CreateTestClass(ITypeDefinition typeDefinition)
		{
			return null!;
		}

		protected override void UpdateTestClass(ITest test, ITypeDefinition typeDefinition)
		{
		}

		protected override void AddToDirtyList(TopLevelTypeName className)
		{
		}

		public IReadOnlyList<MtpTestNode> GetTestNodesForSelectedTests(IEnumerable<ITest> selectedTests)
		{
			var nodes = new List<MtpTestNode>();
			CollectTestNodes(selectedTests, nodes);
			return nodes;
		}

		internal IReadOnlyList<MtpTestMethod> GetTestMethodsForSelectedTests(IEnumerable<ITest> selectedTests)
		{
			var methods = new List<MtpTestMethod>();
			CollectTestMethods(selectedTests, methods);
			return methods;
		}

		/// <summary>
		/// The selected tests, discovered first when none is known yet: only C# has its tests in the tree before a build, and a tree
		/// that was never opened has none at all. Empty when there is really nothing to run.
		/// </summary>
		internal async Task<IReadOnlyList<MtpTestMethod>> FindTestMethodsAsync(IReadOnlyList<ITest> selectedTests, CancellationToken cancellationToken)
		{
			var methods = GetTestMethodsForSelectedTests(selectedTests);
			// A discovery that is under way may have looked for the assembly before the build wrote it: then ask once more.
			for (int left = discoveryInProgress ? 2 : 1; methods.Count == 0 && left > 0; left--) {
				await RefreshAsync(cancellationToken);
				cancellationToken.ThrowIfCancellationRequested();
				methods = GetTestMethodsForSelectedTests(selectedTests);
			}
			return methods;
		}

		/// <summary>
		/// The command that runs the selected tests in their own test host process: the built test assembly with one
		/// filter per test, in the words of the project's test framework. For tools that have to start the host themselves, such as the debugger
		/// and the profiler.
		/// </summary>
		public System.Diagnostics.ProcessStartInfo CreateTestHostStartInfo(IEnumerable<ITest> selectedTests)
		{
			var methods = GetTestMethodsForSelectedTests(selectedTests);
			var targetFramework = methods.Select(method => method.TargetFramework).Distinct(StringComparer.OrdinalIgnoreCase).Single();
			var assembly = ResolveAssemblyDll(Project, targetFramework);

			if (assembly == null || !File.Exists(assembly)) {
				throw new InvalidOperationException("Test assembly not found for target framework '" + targetFramework + "': " + assembly);
			}

			var startInfo = new System.Diagnostics.ProcessStartInfo {
				FileName = assembly,
				WorkingDirectory = Path.GetDirectoryName(assembly) ?? Project.Directory ?? Environment.CurrentDirectory
			};
			bool usesXunit = File.Exists(Path.Combine(Path.GetDirectoryName(assembly) ?? "", "xunit.v3.core.dll"));
			bool usesXunitCommandLine = usesXunit && !string.Equals(
				(Project as MSBuildBasedProject)?.GetEvaluatedProperty("UseMicrosoftTestingPlatformRunner"), "true", StringComparison.OrdinalIgnoreCase);
			foreach (string argument in GetFilterArguments(usesXunit, usesXunitCommandLine, methods.Select(method => (method.FullyQualifiedName, method.Uid))))
				startInfo.ArgumentList.Add(argument);

			return startInfo;
		}

		/// <summary>
		/// An xunit.v3 program has a command line of its own and knows the options of Microsoft.Testing.Platform only with
		/// UseMicrosoftTestingPlatformRunner. The platform itself filters by uid, whatever the test framework.
		/// </summary>
		internal static IReadOnlyList<string> GetFilterArguments(bool usesXunit, bool usesXunitCommandLine, IEnumerable<(string Name, string Uid)> tests)
		{
			var arguments = new List<string>();
			if (usesXunitCommandLine)
				arguments.Add("-nocolor");
			foreach (var (name, uid) in tests) {
				bool byUid = !usesXunit && !string.IsNullOrEmpty(uid);
				arguments.Add(usesXunitCommandLine ? "-method" : byUid ? "--filter-uid" : "--filter-method");
				arguments.Add(byUid ? uid : name);
			}
			return arguments;
		}

		internal async Task<IReadOnlyList<MtpTestMethod>> ConfirmTestMethodsAsync(
			IEnumerable<ITest> selectedTests,
			CancellationToken cancellationToken)
		{
			var requested = GetTestMethodsForSelectedTests(selectedTests);
			if (requested.All(method => !string.IsNullOrEmpty(method.Uid)))
				return requested;

			await RefreshAsync(cancellationToken);
			cancellationToken.ThrowIfCancellationRequested();

			var current = GetTestMethodsForSelectedTests(new[] { this })
				.Where(method => !string.IsNullOrEmpty(method.Uid))
				.ToList();
			var confirmed = new List<MtpTestMethod>();
			foreach (var method in requested) {
				var match = current.FirstOrDefault(candidate =>
					string.Equals(candidate.TargetFramework, method.TargetFramework, StringComparison.OrdinalIgnoreCase)
					&& candidate.Node.IsSameTest(method.Node));
				match ??= current.FirstOrDefault(candidate =>
					string.Equals(candidate.TargetFramework, method.TargetFramework, StringComparison.OrdinalIgnoreCase)
					&& string.Equals(candidate.FullyQualifiedName, method.FullyQualifiedName, StringComparison.Ordinal));
				if (match != null && !confirmed.Contains(match))
					confirmed.Add(match);
			}
			return confirmed;
		}

		void CollectTestMethods(IEnumerable<ITest> tests, List<MtpTestMethod> results)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method)
					results.Add(method);
				else if (test.NestedTests != null)
					CollectTestMethods(test.NestedTests, results);
			}
		}

		void CollectTestNodes(IEnumerable<ITest> tests, List<MtpTestNode> results)
		{
			foreach (var test in tests) {
				if (test is MtpTestMethod method) {
					results.Add(method.Node);
				} else if (test.NestedTests != null) {
					CollectTestNodes(test.NestedTests, results);
				}
			}
		}

		// VSTest discovery/execution always needs the managed assembly (.dll), regardless of the
		// project's OutputType. Modern MTP test projects (xunit.v3) set OutputType=Exe so `dotnet
		// exec`/the apphost can run them as a self-hosted test app, but don't necessarily produce a
		// native apphost for every TFM/platform - so project.OutputAssemblyFullPath (which follows
		// OutputType's Exe/WinExe/.exe-or-apphost naming convention) can point at a file that was
		// never built. The managed assembly next to it is always "<AssemblyName>.dll", and that's
		// what `dotnet exec`/MtpServerProcess.StartAsync needs.
		public IReadOnlyList<string> GetTargetFrameworks()
		{
			var frameworks = ProjectTargetFrameworkService.GetTargetFrameworks(Project);
			return frameworks.Count == 0 ? new[] { string.Empty } : frameworks;
		}

		public static string ResolveAssemblyDll(IProject project, string targetFramework)
		{
			// Candidates in preference order; the first that exists on disk wins, so a project whose
			// declared output layout doesn't match what was actually built still resolves.
			var candidates = new List<string>();

			if (project is MSBuildBasedProject msbuildProject && !string.IsNullOrEmpty(targetFramework)) {
				var assemblyName = msbuildProject.GetEvaluatedProperty("AssemblyName", targetFramework);
				if (!string.IsNullOrEmpty(assemblyName)) {
					var configuration = project.ActiveConfiguration.Configuration;
					candidates.Add(Path.Combine(project.Directory.ToString(), "bin", configuration, targetFramework, assemblyName + ".dll"));
				}

				var outputPath = msbuildProject.GetEvaluatedProperty("OutputPath", targetFramework);
				if (!string.IsNullOrEmpty(outputPath) && !string.IsNullOrEmpty(assemblyName)) {
					// OutputPath comes straight from MSBuild, which writes Windows separators
					// ("bin\Debug\") on every platform. Path.Combine does not translate those, so on
					// Unix the backslashes stay literal and the result names one absurd directory
					// ("bin\Debug") that cannot exist - silently skipping discovery for this TFM.
					var normalizedOutputPath = NormalizeDirectorySeparators(outputPath);
					candidates.Add(Path.Combine(project.Directory.ToString(), normalizedOutputPath, assemblyName + ".dll"));
					// OutputPath is TFM-qualified for multi-targeted projects but not always for
					// single-TFM ones, so try both shapes rather than assuming which applies.
					candidates.Add(Path.Combine(project.Directory.ToString(), normalizedOutputPath, targetFramework, assemblyName + ".dll"));
				}
			}

			var dir = Path.GetDirectoryName(project.OutputAssemblyFullPath?.ToString());
			if (dir != null) {
				candidates.Add(Path.Combine(dir, project.AssemblyName + ".dll"));
				// Project models that report a TFM-less OutputAssemblyFullPath such as
				// "bin/Debug/X.dll" while the SDK actually writes "bin/Debug/<tfm>/X.dll".
				if (!string.IsNullOrEmpty(targetFramework))
					candidates.Add(Path.Combine(dir, targetFramework, project.AssemblyName + ".dll"));
			}

			foreach (var candidate in candidates) {
				if (File.Exists(candidate))
					return candidate;
			}
			// Nothing is built yet: hand back the most specific guess so callers report a missing
			// assembly at the path a build would produce, rather than a nonexistent-by-construction one.
			return candidates.Count > 0 ? candidates[candidates.Count - 1] : project.OutputAssemblyFullPath;
		}

		static string NormalizeDirectorySeparators(string path)
		{
			return Path.DirectorySeparatorChar == '\\'
				? path
				: path.Replace('\\', Path.DirectorySeparatorChar);
		}
	}
}
