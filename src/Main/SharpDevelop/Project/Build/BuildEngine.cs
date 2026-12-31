// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Supports building a project with dependencies or the whole solution.
	/// Creates a build graph and then builds it using topological sort.
	/// Supports building multiple projects in parallel.
	/// 
	/// This class is not related to MSBuild: it simply "builds" a project by calling IBuildable.StartBuild.
	/// </summary>
	sealed class BuildEngine
	{
		#region StartBuild
		/// <summary>
		/// Starts to run a build.
		/// </summary>
		/// <param name="project">The project/solution to build</param>
		/// <param name="options">The build options that should be used</param>
		/// <param name="buildFeedbackSink">The build feedback sink that receives the build output.
		/// The output is nearly sent "as it comes in": sometimes output must wait because the BuildEngine
		/// will ensure that output from two projects building in parallel isn't interleaved.</param>
		/// <param name="progressMonitor">The progress monitor that receives build progress. The monitor will be disposed
		/// when the build completes.</param>
		public static Task<BuildResults> BuildAsync(IBuildable project, BuildOptions options, IBuildFeedbackSink buildFeedbackSink, IProgressMonitor progressMonitor)
		{
			if (project == null)
				throw new ArgumentNullException("project");
			if (options == null)
				throw new ArgumentNullException("options");
			
			BuildEngine engine = new BuildEngine(options, project);
			engine.buildStart = DateTime.Now;
			PerfTimeline.Begin(PerfTimeline.Build);
			engine.combinedBuildFeedbackSink = buildFeedbackSink;
			engine.progressMonitor = progressMonitor;
			try {
				engine.rootNode = engine.CreateBuildGraph(project);
			} catch (CyclicDependencyException ex) {
				BuildError error;
				if (ex.Project1 != null && ex.Project2 != null)
					error = new BuildError(null, StringParser.Format("${res:MainWindow.CompilerMessages.CyclicDependency}", ex.Project1.Name, ex.Project2.Name));
				else
					error = new BuildError(null, StringParser.Parse("${res:MainWindow.CompilerMessages.CyclicDependencyUnknown}"));
				engine.results.Add(error);
				if (engine.combinedBuildFeedbackSink != null) {
					engine.combinedBuildFeedbackSink.ReportError(error);
					engine.combinedBuildFeedbackSink.ReportMessage(error.ToRichText());
				}
				
				engine.results.Result = BuildResultCode.BuildFileError;
				engine.ReportDone();
				return engine.tcs.Task;
			}
			
			engine.FindUnavailableProjects();

			engine.workersToStart = options.ParallelProjectCount;
			if (engine.workersToStart < 1)
				engine.workersToStart = 1;
			
			engine.cancellationRegistration = engine.progressMonitor.CancellationToken.Register(engine.BuildCancelled);
			
			engine.ReportMessageLine("${res:MainWindow.CompilerMessages.BuildStarted}");
			engine.RestoreUpFrontThenStartAsync();
			return engine.tcs.Task;
		}
		
		/// <summary>
		/// A project that could not be loaded fails the build when it is what was asked for, or when there is nothing else to
		/// build. Otherwise it is a warning, and the closing line names it.
		/// </summary>
		void FindUnavailableProjects()
		{
			var projects = nodeDict.Values.Select(n => BuildModifiedProjectsOnlyService.ProjectOf(n.project))
				.Where(p => p != null && !(p is UnloadedProject)).ToList();
			results.NotBuiltProjects = projects.Where(p => UnavailableProjects.ReasonOf(p) != null).Select(p => p.Name).ToList();
			unavailableProjectsFailBuild = UnavailableProjects.FailBuild(
				UnavailableProjects.ReasonOf(BuildModifiedProjectsOnlyService.ProjectOf(rootNode.project)) != null,
				projects.Select(p => UnavailableProjects.ReasonOf(p) != null).ToList());
		}

		/// <summary>
		/// `dotnet build` restores on every call, so building N projects ran N restores (a third of a
		/// no-op build's time per project, measured). Restore the build's root once instead, and let
		/// every project whose global properties match that restore build with --no-restore. A
		/// project with different properties (restore output depends on them: a Platform or
		/// RuntimeIdentifier changes the assets file's targets) restores itself as before, and so
		/// does everything when the up-front restore fails or does not apply.
		/// </summary>
		async void RestoreUpFrontThenStartAsync()
		{
			try {
				await CheckUpToDateUpFrontAsync();
				await RestoreUpFrontAsync();
				await BuildUpFrontAsync();
			} catch (OperationCanceledException) {
				// Cancelled during restore: StartBuildProjects sees the cancellation and finishes.
			} catch (Exception ex) {
				LoggingService.Warn("Up-front restore skipped: " + ex.Message);
			}
			StartBuildProjects();
			UpdateProgressTaskName();
		}
		
		async Task RestoreUpFrontAsync()
		{
			if (!(SD.MSBuildEngine is MinimalMSBuildEngine msbuild))
				return;
			// Escape hatch, and the way to measure the per-project-restore baseline.
			if (Environment.GetEnvironmentVariable("OD_BUILD_UPFRONT_RESTORE") == "0")
				return;
			// The root buildable is usually a BuildModifiedProjectsOnlyService wrapper, not the
			// solution itself, so restore the open solution: it contains every project an IDE build
			// can reach. Restoring a whole solution costs more than a few projects restoring
			// themselves, so only do it when the build covers a good share of the solution.
			var solution = SD.ProjectService.CurrentSolution;
			if (solution?.FileName == null)
				return;
			// Projects the fast up-to-date check will skip need no restore either: a no-op build of
			// an unchanged solution would otherwise spend its longest step restoring it.
			var building = nodeDict.Values.Where(n => n.options != null && n.options.Target != BuildTarget.Clean
				&& !(BuildModifiedProjectsOnlyService.ProjectOf(n.project) is IProject p && FastUpToDateCheck.IsUpToDate(p, n.options, out _))).ToList();
			int solutionProjects = solution.Projects.Count();
			if (building.Count < 2 || building.Count * 2 < solutionProjects)
				return;
			// One restore of the solution gives a C++/CLI project no platform, so for the .NET projects that refer to it it ends in an
			// error (NETSDK1145). They restore themselves with the right one.
			if (building.Any(n => BuildModifiedProjectsOnlyService.ProjectOf(n.project) is MSBuildBasedProject { IsBuiltByDotNet: true, ToolsetProject: not null }))
				return;
			// The properties most projects build with are the ones worth restoring with.
			var template = building
				.GroupBy(n => MinimalMSBuildEngine.GlobalPropertiesKey(n.options))
				.OrderByDescending(g => g.Count())
				.First();
			string key = template.Key;
			bool restored = await msbuild.RestoreAsync(solution.FileName.ToString(), template.First().options, combinedBuildFeedbackSink, progressMonitor.CancellationToken);
			int skipping = 0;
			if (restored) {
				foreach (var node in building) {
					if (MinimalMSBuildEngine.GlobalPropertiesKey(node.options) != key)
						continue;
					node.options.Properties[MinimalMSBuildEngine.RestoredUpFrontProperty] = "true";
					skipping++;
				}
			}
			PerfTimeline.Mark(PerfTimeline.Build, "restored-up-front",
				(restored ? "ok" : "failed") + ", " + skipping + "/" + building.Count + " projects skip their own restore");
		}
		
		/// <summary>
		/// Answers the fast up-to-date check for every project once, off the UI thread and four at
		/// a time; the restore and one-process decisions and the per-project builds then reuse the
		/// answers (FastUpToDateCheck keeps them per build). Sequentially on the UI thread this was
		/// ~3 s of a no-op build of OpenDevelop.Mvp, with the window frozen.
		/// </summary>
		Task CheckUpToDateUpFrontAsync()
		{
			var work = nodeDict.Values
				.Where(n => n.options != null && n.options.Target == BuildTarget.Build)
				.Select(n => (Options: n.options, Project: BuildModifiedProjectsOnlyService.ProjectOf(n.project)))
				.Where(w => w.Project is MSBuildBasedProject { ToolsetProject: null })
				.ToList();
			return Task.Run(() => Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = 4 },
				w => FastUpToDateCheck.IsUpToDate(w.Project, w.Options, out _)));
		}
		
		/// <summary>
		/// Builds the projects that are not up to date in one MSBuild process before the
		/// per-project scheduling starts; that then finds them up to date and skips them, and
		/// builds only what failed here on its own (doc/technotes/fast-mode.md).
		/// OD_ONE_PROCESS_BUILD=0 disables it.
		/// </summary>
		async Task BuildUpFrontAsync()
		{
			if (!(SD.MSBuildEngine is MinimalMSBuildEngine msbuild))
				return;
			if (Environment.GetEnvironmentVariable("OD_ONE_PROCESS_BUILD") == "0")
				return;
			var solution = SD.ProjectService.CurrentSolution;
			if (solution?.FileName == null)
				return;
			var candidates = nodeDict.Values
				.Where(n => n.options != null && n.options.Target == BuildTarget.Build)
				.Select(n => (Node: n, Project: BuildModifiedProjectsOnlyService.ProjectOf(n.project)))
				.Where(c => c.Project is MSBuildBasedProject { ToolsetProject: null } && !FastUpToDateCheck.IsUpToDate(c.Project, c.Node.options, out _))
				.ToList();
			if (candidates.Count == 0)
				return;
			// Everything above a project that rebuilds goes too: its references' outputs are
			// about to change, so the check would send it to a process of its own afterwards.
			// MSBuild skips its compile cheaply when the reference assembly did not change.
			var stale = new HashSet<BuildNode>(candidates.Select(c => c.Node));
			bool added;
			do {
				added = false;
				foreach (var node in nodeDict.Values) {
					if (stale.Contains(node) || node.options == null || node.options.Target != BuildTarget.Build || node.dependencies == null)
						continue;
					if (node.dependencies.Any(stale.Contains) && BuildModifiedProjectsOnlyService.ProjectOf(node.project) is MSBuildBasedProject { ToolsetProject: null } project) {
						stale.Add(node);
						candidates.Add((node, project));
						added = true;
					}
				}
			} while (added);
			// One project gains nothing from a shared process. Counted after the closure: an edit
			// to one library leaves only that library stale until it has rebuilt.
			if (candidates.Count < 3)
				return;
			var group = candidates
				.GroupBy(c => MinimalMSBuildEngine.GlobalPropertiesKey(c.Node.options))
				.OrderByDescending(g => g.Count())
				.First()
				.ToList();
			var nodeOf = group.ToDictionary(c => c.Project, c => c.Node);
			// Dependency waves within the group: a project goes one wave after the last of its
			// dependencies in the group.
			var inGroup = new HashSet<BuildNode>(group.Select(c => c.Node));
			var depth = new Dictionary<BuildNode, int>();
			int Depth(BuildNode node)
			{
				if (depth.TryGetValue(node, out var known))
					return known;
				depth[node] = 0; // a cycle is reported by the graph builder; do not loop on it here
				int value = (node.dependencies ?? Array.Empty<BuildNode>()).Where(inGroup.Contains).Select(d => Depth(d) + 1).DefaultIfEmpty(0).Max();
				return depth[node] = value;
			}
			var waves = group.GroupBy(c => Depth(c.Node)).OrderBy(g => g.Key)
				.Select(g => (IReadOnlyList<IProject>)g.Select(c => c.Project).ToList()).ToList();
			var result = await msbuild.BuildInOneProcessAsync(solution.FileName.ToString(), waves,
				group[0].Node.options,
				line => combinedBuildFeedbackSink?.ReportMessage(new RichText(line)),
				(project, error) => {
					results.Add(error);
					combinedBuildFeedbackSink?.ReportError(error);
				},
				progressMonitor.CancellationToken);
			// Their errors are already in the Error List; building them again would only repeat them.
			foreach (var project in result.FailedWithErrors)
				nodeOf[project].failedUpFront = true;
			foreach (var project in result.Built)
				nodeOf[project].builtUpFront = true;
			// A failure here is already final: the scheduler must not start anything else, but the
			// projects that failed still run their node so their errors are not lost.
			if (SolutionBuildFailurePolicy.ShouldStop(stopAfterFirstFailure, result.FailedWithErrors.Count > 0))
				buildHasFailed = true;
		}
		#endregion
		
		#region inner class BuildNode
		sealed class BuildNode : IBuildFeedbackSink
		{
			readonly BuildEngine engine;
			internal readonly IBuildable project;
			/// <summary>The build options used for this node. Might be null.</summary>
			internal ProjectBuildOptions options;
			internal BuildNode[] dependencies;
			/// <summary>specifies whether the node has been constructed completely (all dependencies initialized)</summary>
			internal bool nodeComplete;
			/// <summary>specifies whether this node has started building</summary>
			internal bool buildStarted;
			/// <summary>specifies whether this node has finished building</summary>
			internal bool buildFinished;
			
			/// <summary>specifies whether the node produces build errors</summary>
			internal bool hasErrors;
			/// <summary>Failed, with its errors reported, in the one-process build; not built again.</summary>
			internal bool failedUpFront;
			/// <summary>Built successfully in the one-process build; still scheduled to record its result.</summary>
			internal bool builtUpFront;
			/// <summary>Not built because the build stopped after an earlier project failed.</summary>
			internal bool skippedAfterFailure;
			
			/// <summary>The number of dependencies missing until this node can be built</summary>
			internal int outstandingDependencies;
			
			/// <summary>The list of nodes that directly depend on this node</summary>
			internal List<BuildNode> dependentOnThis = new List<BuildNode>();
			
			/// <summary>Progress monitor just for this node, used only while the node is being built</summary>
			internal IProgressMonitor perNodeProgressMonitor;
			
			int totalDependentOnThisCount = -1;
			
			/// <summary>Gets the number of nodes that depend on this node
			/// directly or indirectly</summary>
			internal int TotalDependentOnThisCount {
				get {
					if (totalDependentOnThisCount >= 0)
						return totalDependentOnThisCount;
					
					// make a depth-first search to determine the size of the tree of
					// projects that depends on this project:
					HashSet<BuildNode> visitedNodes = new HashSet<BuildNode>();
					VisitDependentOnThis(visitedNodes, this);
					totalDependentOnThisCount = visitedNodes.Count;
					return totalDependentOnThisCount;
				}
			}
			
			static void VisitDependentOnThis(HashSet<BuildNode> visitedNodes, BuildNode node)
			{
				if (visitedNodes.Add(node)) {
					foreach (BuildNode n in node.dependentOnThis) {
						VisitDependentOnThis(visitedNodes, n);
					}
				}
			}
			
			/// <summary>The list of messages that were not reported because another node held the
			/// output lock</summary>
			internal List<RichText> unreportedMessageList;
			
			public BuildNode(BuildEngine engine, IBuildable project)
			{
				this.engine = engine;
				this.project = project;
			}
			
			public async void DoStartBuild(object state)
			{
				string name = string.Empty;
				try {
					name = project.Name;
					if (failedUpFront) {
						ReportMessage(new RichText(StringParser.Format("${res:MainWindow.CompilerMessages.ProjectFailedAbove}", name)));
						Done(false);
						return;
					}
					var projectToBuild = BuildModifiedProjectsOnlyService.ProjectOf(project);
					if (UnavailableProjects.ReasonOf(projectToBuild) is string reason) {
						ReportError(new BuildError(projectToBuild.FileName, reason) { IsWarning = !engine.unavailableProjectsFailBuild });
						Done(!engine.unavailableProjectsFailBuild);
						return;
					}
					bool success = await project.BuildAsync(options, this, perNodeProgressMonitor).ConfigureAwait(false);
					Done(success);
				} catch (ObjectDisposedException) {
					// Handle ObjectDisposedException that occurs when trying to build a project that was unloaded.
					ReportError(new BuildError(null, StringParser.Format("${res:MainWindow.CompilerMessages.ProjectWasUnloaded}", name)));
					Done(false);
				}
			}
			
			public void ReportError(BuildError error)
			{
				TransformBuildError(error);
				if (error.IsWarning) {
					if (perNodeProgressMonitor.Status != OperationStatus.Error)
						perNodeProgressMonitor.Status = OperationStatus.Warning;
				} else {
					perNodeProgressMonitor.Status = OperationStatus.Error;
				}
				engine.ReportError(this, error);
			}

			void TransformBuildError(BuildError error)
			{
				if (error.IsWarning) {
					// treat "MSB3274: The primary reference "{0}" could not be resolved because it was 
					// built against the "{1}" framework. This is a higher version than the currently 
					// targeted framework "{2}"." as error.
					if ("MSB3274".Equals(error.ErrorCode, StringComparison.OrdinalIgnoreCase)) {
						error.IsWarning = false;
						return;
					}
					// treat "MSB3275: The primary reference "{0}" could not be resolved because it has
					// an indirect dependency on the assembly "{1}" which was built against the "{2}"
					// framework. This is a higher version than the currently targeted framework "{3}"."
					// as error.
					if ("MSB3275".Equals(error.ErrorCode, StringComparison.OrdinalIgnoreCase)) {
						error.IsWarning = false;
						return;
					}
				}
			}
			
			public void ReportMessage(RichText message)
			{
				engine.ReportMessage(this, message);
			}
			
			public void Done(bool success)
			{
				engine.OnBuildFinished(this, success);
			}
		}
		#endregion
		
		#region BuildEngine fields and constructor
		readonly Dictionary<IBuildable, BuildNode> nodeDict = new Dictionary<IBuildable, BuildNode>();
		readonly BuildOptions options;
		readonly bool stopAfterFirstFailure;
		bool buildHasFailed;
		bool unavailableProjectsFailBuild;
		IProgressMonitor progressMonitor;
		CancellationTokenRegistration cancellationRegistration;
		readonly TaskCompletionSource<BuildResults> tcs = new TaskCompletionSource<BuildResults>();
		BuildNode rootNode;
		readonly IBuildable rootProject;
		readonly BuildResults results = new BuildResults();
		DateTime buildStart;
		
		readonly List<BuildNode> projectsCurrentlyBuilding = new List<BuildNode>();
		readonly List<BuildNode> projectsReadyForBuildStart = new List<BuildNode>();
		int workersToStart, runningWorkers;
		
		private BuildEngine(BuildOptions options, IBuildable rootProject)
		{
			this.options = options;
			this.rootProject = rootProject;
			this.stopAfterFirstFailure = BuildOptions.StopSolutionBuildAfterFirstFailure;
		}
		#endregion
		
		#region CreateBuildGraph
		BuildNode CreateBuildGraph(IBuildable project)
		{
			BuildNode node;
			if (nodeDict.TryGetValue(project, out node)) {
				return node;
			}
			node = new BuildNode(this, project);
			nodeDict[project] = node;
			InitializeProjectOptions(node);
			InitializeDependencies(node);
			
			node.nodeComplete = true;
			return node;
		}
		
		void InitializeProjectOptions(BuildNode node)
		{
			IBuildable project = node.project;
			// Create options for building the project
			node.options = project.CreateProjectBuildOptions(options, project == rootProject);
		}
		
		void InitializeDependencies(BuildNode node)
		{
			// Initialize dependencies
			if (options.BuildDependentProjects) {
				var dependencies = node.project.GetBuildDependencies(node.options);
				if (dependencies != null) {
					node.dependencies = dependencies
						.Select<IBuildable, BuildNode>(CreateBuildGraph)
						.Distinct().ToArray();
				}
			}
			if (node.dependencies == null) {
				node.dependencies = new BuildNode[0];
			}
			node.outstandingDependencies = node.dependencies.Length;
			foreach (BuildNode d in node.dependencies) {
				if (!d.nodeComplete)
					throw new CyclicDependencyException(node.project, d.project);
				d.dependentOnThis.Add(node);
			}
			if (node.outstandingDependencies == 0) {
				projectsReadyForBuildStart.Add(node);
			}
		}
		
		[Serializable]
		sealed class CyclicDependencyException : Exception
		{
			public IBuildable Project1, Project2;
			
			public CyclicDependencyException()
			{
			}
			
			public CyclicDependencyException(IBuildable project1, IBuildable project2)
			{
				this.Project1 = project1;
				this.Project2 = project2;
			}
		}
		#endregion
		
		#region Building
		void StartBuildProjects()
		{
			// Projects skipped because the build already failed are only chosen under the lock; their
			// message and completion run after it is released. The message goes to the output pad,
			// which can make the calling thread wait for the UI thread, and the UI thread takes this
			// lock when the user cancels (BuildCancelled): reporting under the lock could deadlock.
			var skippedAfterFailure = new List<BuildNode>();
			StartBuildProjects(skippedAfterFailure);
			foreach (BuildNode node in skippedAfterFailure) {
				// The root is the solution (or a wrapper of it), not a project: only projects are named.
				if (node != rootNode && !string.IsNullOrEmpty(node.project.Name))
					ReportMessage(node, new RichText(StringParser.Format("${res:MainWindow.CompilerMessages.ProjectAfterFailure}", node.project.Name)));
				node.Done(false);
			}
		}

		void StartBuildProjects(List<BuildNode> skippedAfterFailure)
		{
			lock (this) {
				while (workersToStart > 0) {
					if (buildIsCancelled || projectsReadyForBuildStart.Count == 0) {
						if (runningWorkers == 0) {
							BuildDone();
						}
						return;
					}
					
					workersToStart--;
					
					int projectToStartIndex = 0;
					for (int i = 1; i < projectsReadyForBuildStart.Count; i++) {
						if (CompareBuildOrder(projectsReadyForBuildStart[i],
						                      projectsReadyForBuildStart[projectToStartIndex]) < 0)
						{
							projectToStartIndex = i;
						}
					}
					BuildNode node = projectsReadyForBuildStart[projectToStartIndex];
					projectsReadyForBuildStart.RemoveAt(projectToStartIndex);
					node.perNodeProgressMonitor = progressMonitor.CreateSubTask(1.0 / nodeDict.Count);
					node.buildStarted = true;
					
					bool hasDependencyErrors = false;
					foreach (BuildNode n in node.dependencies) {
						if (!n.buildFinished)
							throw new Exception("Trying to build project with unfinished dependencies");
						hasDependencyErrors |= n.hasErrors;
					}
					
					ICSharpCode.Core.LoggingService.Info("Start building " + node.project.Name);
					runningWorkers++;
					projectsCurrentlyBuilding.Add(node);
					if (SolutionBuildFailurePolicy.ShouldStop(stopAfterFirstFailure, buildHasFailed)
					    && !node.failedUpFront && !node.builtUpFront) {
						ICSharpCode.Core.LoggingService.Debug("Skipped building " + node.project.Name + " (an earlier project failed)");
						node.skippedAfterFailure = true;
						// Counted as running until StartBuildProjects() completes it outside the lock.
						skippedAfterFailure.Add(node);
					} else if (hasDependencyErrors) {
						ICSharpCode.Core.LoggingService.Debug("Skipped building " + node.project.Name + " (errors in dependencies)");
						node.hasErrors = true;
						node.Done(false);
					} else {
						// do not run "DoStartBuild" inside lock - run it async on the thread pool
						System.Threading.ThreadPool.QueueUserWorkItem(node.DoStartBuild);
					}
				}
			}
		}
		
		static int CompareBuildOrder(BuildNode a, BuildNode b)
		{
			// When the build graph looks like this:
			//    1   2
			//     \ / \
			//      3   4
			//     / \
			//    5   6
			// And we have 2 build workers, determining the build order alphabetically only would result
			// in this order:
			//  4, 5
			//  6
			//  3
			//  1, 2
			// However, we can build faster if we build 5+6 first:
			//  5, 6
			//  3, 4
			//  1, 2
			//
			// As heuristic, we first build the projects that have the most projects dependent on it.
			int r = -(a.TotalDependentOnThisCount.CompareTo(b.TotalDependentOnThisCount));
			if (r == 0)
				r = string.Compare(a.project.Name, b.project.Name, StringComparison.CurrentCultureIgnoreCase);
			return r;
		}
		
		void OnBuildFinished(BuildNode node, bool success)
		{
			ICSharpCode.Core.LoggingService.Info("Finished building " + node.project.Name + ", success=" + success);
			node.perNodeProgressMonitor.Progress = 1;
			node.perNodeProgressMonitor.Dispose();
			lock (this) {
				if (node.buildFinished) {
					throw new InvalidOperationException("This node already finished building, do not call IBuildFeedbackSink.Done() multiple times!");
				}
				runningWorkers--;
				node.buildFinished = true;
				node.hasErrors = !success && !node.skippedAfterFailure;
				if (!success && !node.skippedAfterFailure)
					buildHasFailed = true;
				
				projectsCurrentlyBuilding.Remove(node);
				
				foreach (BuildNode n in node.dependentOnThis) {
					n.outstandingDependencies--;
					if (n.outstandingDependencies == 0)
						projectsReadyForBuildStart.Add(n);
				}
				workersToStart++;
			}
			LogBuildFinished(node);
			StartBuildProjects();
			UpdateProgressTaskName();
		}
		
		bool buildIsDone;
		
		void BuildDone()
		{
			lock (this) {
				if (buildIsDone)
					return;
				buildIsDone = true;
			}
			if (!buildIsCancelled) {
				foreach (BuildNode n in nodeDict.Values) {
					if (!n.buildFinished) {
						throw new Exception("All workers done, but a project did not finish building");
					}
				}
			}
			string buildTime = " (" + (DateTime.Now - buildStart).ToString() + ")";
			
			if (buildIsCancelled) {
				results.Result = BuildResultCode.Cancelled;
				
				ReportMessageLine("${res:MainWindow.CompilerMessages.BuildCancelled}");
			} else if (rootNode.hasErrors || (stopAfterFirstFailure && buildHasFailed)) {
				results.Result = BuildResultCode.Error;
				
				ReportMessageLine("${res:MainWindow.CompilerMessages.BuildFailed}" + results.NotBuiltRemark + buildTime);
			} else {
				results.Result = BuildResultCode.Success;
				
				ReportMessageLine("${res:MainWindow.CompilerMessages.BuildFinished}" + results.NotBuiltRemark + buildTime);
			}
			cancellationRegistration.Dispose();
			ReportDone();
		}
		
		/// <summary>
		/// Notifies the callback hooks that the build is done.
		/// </summary>
		void ReportDone()
		{
			PerfTimeline.Mark(PerfTimeline.Build, "build-finished", results.Result.ToString());
			tcs.SetResult(results);
		}
		#endregion
		
		#region Cancel build
		bool buildIsCancelled;
		
		void BuildCancelled()
		{
			lock (this) {
				if (buildIsDone)
					return;
				buildIsCancelled = true;
			}
			results.Add(new BuildError(null, StringParser.Parse("${res:MainWindow.CompilerMessages.BuildCancelled}")));
		}
		#endregion
		
		#region Logging
		IBuildFeedbackSink combinedBuildFeedbackSink;
		/// <summary>
		/// The node that currently may output messages.
		/// To avoid confusing the user in parallel builds, only one project may output messages;
		/// the messages from other projects will be enqueued and written to the output as soon
		/// as the project holding the lock finishes building.
		/// </summary>
		BuildNode nodeWithOutputLock;
		Queue<BuildNode> nodesWaitingForOutputLock = new Queue<BuildNode>();
		
		void ReportError(BuildNode source, BuildError error)
		{
			if (!error.IsWarning)
				source.hasErrors = true;
			results.Add(error);
			ReportMessage(source, error.ToRichText());
			if (combinedBuildFeedbackSink != null) {
				combinedBuildFeedbackSink.ReportError(error);
			}
		}
		
		void ReportMessage(BuildNode source, RichText message)
		{
			bool hasOutputLock;
			lock (this) {
				if (nodeWithOutputLock == null) {
					nodeWithOutputLock = source;
				}
				hasOutputLock = nodeWithOutputLock == source;
				if (!hasOutputLock) {
					if (source.unreportedMessageList == null) {
						nodesWaitingForOutputLock.Enqueue(source);
						source.unreportedMessageList = new List<RichText>();
					}
					source.unreportedMessageList.Add(message);
				}
			}
			if (hasOutputLock) {
				ReportMessageInternal(message);
			}
		}
		
		void LogBuildFinished(BuildNode node)
		{
			List<RichText> messagesToReport = null;
			bool newNodeWithOutputLockAlreadyFinishedBuilding = false;
			lock (this) {
				if (node == nodeWithOutputLock) {
					if (nodesWaitingForOutputLock.Count > 0) {
						nodeWithOutputLock = nodesWaitingForOutputLock.Dequeue();
						messagesToReport = nodeWithOutputLock.unreportedMessageList;
						nodeWithOutputLock.unreportedMessageList = null;
						newNodeWithOutputLockAlreadyFinishedBuilding = nodeWithOutputLock.buildFinished;
					} else {
						nodeWithOutputLock = null;
					}
				}
			}
			if (messagesToReport != null) {
				// we can report these messages outside the lock:
				// while they swap order with messages currently coming in (ReportMessage),
				// this shouldn't be a problem as nodes should not report messages after they finish building.
				messagesToReport.ForEach(ReportMessageInternal);
			}
			if (newNodeWithOutputLockAlreadyFinishedBuilding) {
				// if the node already finished building before it got the output lock, we need
				// to release the output lock again here
				LogBuildFinished(nodeWithOutputLock);
			}
		}
		
		void ReportMessageLine(string message)
		{
			ReportMessageInternal(new RichText(StringParser.Parse(message)));
		}
		
		void ReportMessageInternal(RichText message)
		{
			if (combinedBuildFeedbackSink != null)
				combinedBuildFeedbackSink.ReportMessage(message);
		}
		
		void UpdateProgressTaskName()
		{
			lock (this) {
				progressMonitor.TaskName = StringParser.Parse("${res:MainWindow.CompilerMessages.BuildVerb} ")
					+ string.Join(", ", projectsCurrentlyBuilding.Select(n => n.project.Name))
					+ "...";
			}
		}
		#endregion
	}
}
