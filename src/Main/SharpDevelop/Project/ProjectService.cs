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
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Dom;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Logging;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.Build.Exceptions;

namespace ICSharpCode.SharpDevelop.Project
{
	sealed class SDProjectService : IProjectService, IProjectServiceRaiseEvents
	{
		public SDProjectService()
		{
			allSolutions = new NullSafeSimpleModelCollection<ISolution>();
			allProjects = allSolutions.SelectMany(s => s.Projects);
			projectBindings = SD.AddInTree.BuildItems<ProjectBindingDescriptor>("/SharpDevelop/Workbench/ProjectBindings", null, false);
			targetFrameworks = SD.AddInTree.BuildItems<TargetFramework>("/SharpDevelop/TargetFrameworks", null, false);
			
			var scheduler = SynchronizationContext.Current != null
				? TaskScheduler.FromCurrentSynchronizationContext()
				: TaskScheduler.Default;
			SD.GetFutureServiceAsync<IWorkbench>().ContinueWith(t => MessageBus<WorkbenchContextChangedEventArgs>.Subscribers += ActiveViewContentChanged, scheduler).FireAndForget();
			
			var applicationStateInfoService = SD.GetService<ApplicationStateInfoService>();
			if (applicationStateInfoService != null) {
				applicationStateInfoService.RegisterStateGetter("ProjectService.CurrentSolution", delegate { return CurrentSolution; });
				applicationStateInfoService.RegisterStateGetter("ProjectService.CurrentProject", delegate { return CurrentProject; });
			}
			
			SD.Services.AddService(typeof(IProjectServiceRaiseEvents), this);
		}
		
		#region CurrentSolution property + AllProjects collection
		volatile static ISolution currentSolution;
		readonly SimpleModelCollection<ISolution> allSolutions;
		readonly IModelCollection<IProject> allProjects;
		ISolution configurationObservedSolution;
		long lifecycleRevision;
		
		public event PropertyChangedEventHandler<ISolution> CurrentSolutionChanged = delegate { };
		
		public ISolution CurrentSolution {
			[DebuggerStepThrough]
			get { return currentSolution; }
			private set {
				SD.MainThread.VerifyAccess();
				var oldValue = currentSolution;
				if (oldValue != value) {
					// Hand the model to the main thread before anyone can see it (starts its watchers).
					(value as Solution)?.Publish();
					currentSolution = value;
					if (oldValue != null)
						allSolutions.Remove(oldValue);
					CurrentSolutionChanged(this, new PropertyChangedEventArgs<ISolution>(oldValue, value));
					if (value != null)
						allSolutions.Add(value);
					CommandManager.InvalidateRequerySuggested();
					SD.ParserService.InvalidateCurrentSolutionSnapshot();
				}
			}
		}
		
		public IModelCollection<IProject> AllProjects {
			get { return allProjects; }
		}
		#endregion
		
		#region CurrentProject property
		volatile static IProject currentProject;
		public event PropertyChangedEventHandler<IProject> CurrentProjectChanged = delegate { };
		
		public IProject CurrentProject {
			[DebuggerStepThrough]
			get { return currentProject; }
			set {
				SD.MainThread.VerifyAccess();
				var oldValue = currentProject;
				if (oldValue != value) {
					LoggingService.Info("CurrentProject changed to " + (value == null ? "null" : value.Name));
					currentProject = value;
					CurrentProjectChanged(this, new PropertyChangedEventArgs<IProject>(oldValue, value));
					MessageBus.Send(this, new ActiveProjectChangedMessageEventArgs(oldValue, value, NextLifecycleRevision()));
					CommandManager.InvalidateRequerySuggested();
				}
			}
		}
		
		IViewContent lastViewContent;

		void ActiveViewContentChanged(object sender, WorkbenchContextChangedEventArgs e)
		{
			IViewContent viewContent = SD.Workbench.ActiveViewContent;
			// The message also comes when a pad gets the focus. The Projects pad has then made its own project the current one,
			// and the commands of its menu would work on the project of the editor's file.
			bool isOtherView = viewContent != lastViewContent;
			lastViewContent = viewContent;
			if (!isOtherView && !ReferenceEquals(e.ActiveDockContent, e.ActiveWorkbenchWindow))
				return;
			if (currentSolution == null || viewContent == null) {
				return;
			}
			FileName fileName = viewContent.PrimaryFileName;
			if (fileName == null) {
				return;
			}
			IProject project = FindProjectContainingFile(fileName);
			if (project != null)
				CurrentProject = project;
		}
		#endregion
		
		#region FindProjectContainingFile
		public IProject FindProjectContainingFile(FileName fileName)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			
			IProject currentProject = this.CurrentProject;
			if (currentProject != null && !currentProject.IsDisposed && currentProject.IsFileInProject(fileName))
				return currentProject;
			
			ISolution solution = this.CurrentSolution;
			if (solution == null)
				return null;
			// Try all project's in the solution.
			IProject linkedProject = null;
			foreach (IProject project in solution.Projects) {
				FileProjectItem file = project.FindFile(fileName);
				if (file != null) {
					if (file.IsLink)
						linkedProject = project;
					else
						return project; // prefer projects with non-links over projects with links
				}
			}
			return linkedProject;
		}
		#endregion
		
		#region OpenSolutionOrProject
		public event EventHandler<SolutionEventArgs> SolutionOpened = delegate {};
		
		public bool OpenSolutionOrProject(FileName fileName)
		{
			if (!IsSolutionOrProjectFile(fileName)) {
				ShowNotASolutionOrProjectError(fileName);
				return false;
			}
			if (ReportMissingFile(fileName))
				return false;
			SupersedeLoadsInProgress();
			solutionBuilder.WaitUntilIdle();
			if (!CloseSolution(allowCancel: true))
				return false;
			try {
				FileUtility.ObservedLoad(OpenSolutionOrProjectInternal, fileName);
			} finally {
				ClearWorkspaceTrustIfNoSolution();
			}
			
			return currentSolution != null;
		}
		
		readonly BackgroundSolutionBuilder solutionBuilder = new BackgroundSolutionBuilder();

		FileName loadingSolution;

		public FileName LoadingSolution {
			get { return loadingSolution; }
			private set {
				SD.MainThread.VerifyAccess();
				if (loadingSolution != value) {
					loadingSolution = value;
					LoadingSolutionChanged(this, EventArgs.Empty);
				}
			}
		}

		public event EventHandler LoadingSolutionChanged = delegate { };

		/// <summary>
		/// Opens a solution without blocking the UI thread: the solution and its projects are built on the
		/// thread pool (<see cref="BuildSolution"/>, which never touches the UI) and published on the UI thread
		/// when complete (<see cref="PublishSolution"/>). <see cref="CurrentSolution"/> stays null until then;
		/// a later open or <see cref="CloseSolution"/> cancels a build in progress. Project files (which may ask
		/// how to add the project to a solution) and OD_ASYNC_SOLUTION_LOAD=0 take the synchronous path.
		/// </summary>
		public async Task<bool> OpenSolutionOrProjectAsync(FileName fileName, CancellationToken cancellationToken = default)
		{
			SD.MainThread.VerifyAccess();
			if (ReportMissingFile(fileName))
				return false;
			try {
				await BundledDotNetSdk.WhenLoaded(fileName);
			} catch (IOException ex) {
				SD.MessageService.ShowError(ex.Message);
				return false;
			}
			if (!SolutionLoadOptions.AsyncLoad || !IsSolutionFile(fileName)) {
				// Not blocking for a load in progress: a web page has no other thread that could finish it.
				SupersedeLoadsInProgress();
				int open = loadingSolutionGeneration;
				await solutionBuilder.WhenIdle();
				return open == loadingSolutionGeneration && OpenSynchronouslyReportingAllErrors(fileName); // else something newer opens
			}
			var trust = SD.GetService<IWorkspaceTrustService>();
			string decidedRoot = CurrentSolution?.FileName == fileName ? trust?.CurrentWorkspaceRoot : null;
			if (!CloseSolution(allowCancel: true))
				return false;

			WorkspaceTrustPrompt.Establish(trust, fileName, decidedRoot: decidedRoot);
			BeginSolutionOpen();
			ResolveProjectBindings();
			LoadingSolution = fileName;
			int load = ++loadingSolutionGeneration;
			Solution solution;
			try {
				solution = await solutionBuilder.BuildAsync(
					progress => BuildSolution(fileName, progress),
					token => SD.StatusBar.CreateProgressMonitor(token),
					cancellationToken).ConfigureAwait(false);
			} catch (Exception ex) {
				// Same reporting as the synchronous open: ObservedLoad informs about I/O-type errors
				// ("error while loading") and lets anything else propagate to the caller.
				SD.MainThread.InvokeIfRequired(() => {
					if (load != loadingSolutionGeneration)
						return; // superseded: the user has moved on, do not report this load's failure
					EndLoadingSolution(load);
					ClearWorkspaceTrustIfNoSolution();
					ObservedLoadReportingAllErrors(() => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw(), fileName);
				});
				return false;
			}
			if (SolutionLoadOptions.TestPublishDelay > TimeSpan.Zero)
				await Task.Delay(SolutionLoadOptions.TestPublishDelay).ConfigureAwait(false);
			// Explicitly back on the UI thread: the caller may have no SynchronizationContext (startup).
			return SD.MainThread.InvokeIfRequired(() => {
				if (load != loadingSolutionGeneration) {
					// Superseded after the build finished but before this ran on the UI thread: a newer open
					// or a close already happened, and there was no running build left for it to cancel.
					if (solution != null) {
						solution.ThreadAffinity.TransferOwnershipToCurrentThread();
						solution.Dispose();
					}
					return false;
				}
				EndLoadingSolution(load);
				bool opened = solution != null && CompleteSolutionOpen(solution, fileName); // null: cancelled or superseded
				if (!opened)
					ClearWorkspaceTrustIfNoSolution();
				return opened;
			});
		}

		/// <summary>
		/// Counts background loads, so a superseded load can neither clear a newer one's marker (same file or not)
		/// nor be published: a newer open or a close advances it (<see cref="SupersedeLoadsInProgress"/>).
		/// </summary>
		int loadingSolutionGeneration;

		/// <summary>
		/// A load that failed or was cancelled leaves the workspace decided at its start behind; nothing is open, so the
		/// Restricted badge and gates must not stay. Not while another load is in flight: that one decided its own.
		/// </summary>
		void ClearWorkspaceTrustIfNoSolution()
		{
			if (currentSolution == null && loadingSolution == null)
				SD.GetService<IWorkspaceTrustService>()?.SetCurrentWorkspace(null);
		}

		/// <summary>
		/// Called by every open and by <see cref="CloseSolution"/>: cancels a background build still running, and
		/// invalidates one that has finished but is still waiting to be published on the UI thread, which
		/// cancellation cannot reach.
		/// </summary>
		void SupersedeLoadsInProgress()
		{
			solutionBuilder.CancelPending();
			loadingSolutionGeneration++;
			LoadingSolution = null;
		}

		void EndLoadingSolution(int load)
		{
			if (load == loadingSolutionGeneration)
				LoadingSolution = null;
		}

		/// <summary>Publishes a finished build on the UI thread, which takes the model over.</summary>
		bool CompleteSolutionOpen(Solution solution, FileName fileName)
		{
			solution.ThreadAffinity.TransferOwnershipToCurrentThread();
			if (currentSolution != null) {
				solution.Dispose(); // something else was opened meanwhile (synchronous path)
				return false;
			}
			ObservedLoadReportingAllErrors(() => PublishSolution(solution), fileName);
			return currentSolution == solution;
		}

		/// <summary>
		/// Runs <paramref name="load"/> like the synchronous open does - <see cref="FileUtility.ObservedLoad"/> reports
		/// I/O-type errors ("error while loading") - and shows any other exception too, instead of letting it
		/// propagate: the asynchronous open reports every error itself, so its task never faults and callers
		/// simply await it.
		/// </summary>
		static void ObservedLoadReportingAllErrors(FileOperationDelegate load, FileName fileName)
		{
			try {
				FileUtility.ObservedLoad(load, fileName);
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, "${res:FileUtilityService.ErrorWhileLoading}: " + fileName);
			}
		}

		bool OpenSynchronouslyReportingAllErrors(FileName fileName)
		{
			try {
				return OpenSolutionOrProject(fileName);
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, "${res:FileUtilityService.ErrorWhileLoading}: " + fileName);
				return false;
			}
		}

		static bool IsSolutionFile(FileName fileName) => fileName.HasExtension(".sln") || fileName.HasExtension(".slnx") || fileName.HasExtension(".slnf");

		/// <summary>Says so when the file is not there, before the solution that is open is closed for it.</summary>
		static bool ReportMissingFile(FileName fileName)
		{
			// A .sln that was migrated opens as the .slnx beside it (MigrateToSlnxIfPossible).
			if (SD.FileSystem.FileExists(fileName)
			    || fileName.HasExtension(".sln") && SD.FileSystem.FileExists(new FileName(Path.ChangeExtension(fileName, ".slnx"))))
				return false;
			SD.MessageService.ShowError(StringParser.Parse("${res:Fileutility.CantFindFileError}", new StringTagPair("FILE", fileName)));
			return true;
		}

		void ShowNotASolutionOrProjectError(FileName fileName)
		{
			SD.MessageService.ShowError(StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.OpenCombine.InvalidProjectOrCombine}", new StringTagPair("FileName", fileName)));
		}

		/// <summary>
		/// Creates the project bindings' add-in objects on the UI thread before a background build asks them
		/// to load projects: add-in activation is not meant to race.
		/// </summary>
		void ResolveProjectBindings()
		{
			foreach (var descriptor in projectBindings) {
				try {
					_ = descriptor.Binding;
				} catch (Exception ex) {
					LoggingService.Warn("Could not create the project binding for " + descriptor.ProjectFileExtension, ex);
				}
			}
		}

		void OpenSolutionOrProjectInternal(FileName fileName)
		{
			if (IsSolutionFile(fileName)) {
				OpenSolutionInternal(fileName);
			} else {
				OpenProjectInternal(fileName);
			}
		}
		
		void OpenSolutionInternal(FileName fileName)
		{
			WorkspaceTrustPrompt.Establish(SD.GetService<IWorkspaceTrustService>(), fileName);
			BundledDotNetSdk.WhenLoaded(fileName).GetAwaiter().GetResult();
			BeginSolutionOpen();
			Solution solution;
			using (var progress = SD.StatusBar.CreateProgressMonitor()) {
				solution = BuildSolution(fileName, progress);
			}
			PublishSolution(solution);
		}

		void BeginSolutionOpen()
		{
			PerfTimeline.Begin(PerfTimeline.SolutionOpen);
			ReferenceResolutionDiagnostics.Reset();
		}

		/// <summary>
		/// Reads the solution file and constructs the solution with all of its projects, evaluating them in
		/// parallel. Runs on any thread and never touches the UI: the result is an unpublished model owned by
		/// the calling thread until <see cref="PublishSolution"/>.
		/// </summary>
		Solution BuildSolution(FileName fileName, IProgressMonitor progress)
		{
			// A .slnf is not a solution: it names one and lists the projects to load. Resolve it
			// first so migration and the loaders see the real solution file, and keep the filter so
			// the loader can unload every project it does not list.
			SolutionFilter filter = null;
			if (fileName.HasExtension(".slnf")) {
				filter = SolutionFilter.Load(fileName);
				fileName = filter.SolutionFileName;
			}
			fileName = MigrateToSlnxIfPossible(fileName);
			using (SolutionLoadOptions.SharedEvaluation ? MSBuildInternals.BeginSharedEvaluation() : null) {
				var solution = LoadSolution(fileName, progress, filter);
				// MSBuild refuses a filter that names a project the solution does not contain; loading
				// the rest silently would hide a stale filter, so fail the open with that project named.
				if (filter != null && solution.FilterMissingProjects.Count > 0) {
					string message = StringParser.Format("${res:SharpDevelop.Solution.FilterMissingProjects}", filter.FilterFileName,
						string.Join(", ", solution.FilterMissingProjects));
					solution.Dispose();
					throw new ProjectLoadException(message);
				}
				return solution;
			}
		}

		/// <summary>
		/// Makes a built solution the current one (publishing it to the UI thread) and runs the solution-opened
		/// work: project behaviors, SolutionOpened handlers and messages, recent list, upgrade/error dialogs.
		/// </summary>
		void PublishSolution(ISolution solution)
		{
			SD.MainThread.VerifyAccess();
			// Watchers start one per idle dispatcher turn, after the handlers (fast-mode.md step 3).
			using (SolutionLoadOptions.DeferProjectWatchers ? ProjectChangeWatcher.DeferEnabling() : null) {
				this.CurrentSolution = solution;
			}
			PerfTimeline.Mark(PerfTimeline.SolutionOpen, "projects-evaluated", solution.Projects.Count() + " projects");
			ReportSdkAvailability();
			OnSolutionOpened(solution);
			PerfTimeline.Mark(PerfTimeline.SolutionOpen, "solution-opened-handlers-done");
		}

		/// <summary>
		/// Shows the ".NET SDK check" as a copyable modal error, once the workbench has rendered, and
		/// then leaves, when this process has no usable .NET SDK at all. Without one every SDK-style
		/// project fails to load and build, and the Build pad's copy of this text sits behind the
		/// first failure's dialog: issue #21's follow-up pasted the resulting stack and nothing
		/// actionable.
		///
		/// Leaving rather than opening a session that cannot do its job is deliberate: a .NET SDK 10
		/// is a prerequisite of this IDE, not a problem to work around after the fact. Test runs
		/// (OD_TEST_MODE) cannot show the dialog, so they skip it and still exit with the same code -
		/// which is also what makes the path reachable on a machine that has an SDK
		/// (OD_IGNORE_DOTNET_SDKS).
		/// </summary>
		public void ReportMissingSdkAtStartup()
		{
			var discovered = DotNetSdkService.DiscoverSdks();
			string preferredRoot = DotNetSdkService.SelectedSdkRootPath;
			bool evaluationFailed = MSBuildInternals.NoCompatibleInProcessSdkFound;
			if (DotNetSdkService.DescribeAvailability(discovered, preferredRoot, evaluationFailed).InProcessSdk != null)
				return;

			var report = DotNetSdkService.DescribeAvailabilityReport(
				discovered, preferredRoot, evaluationFailed, RuntimeInformation.ProcessArchitecture);
			if (report.Count == 0)
				return;

			// The log gets the same text as the pad and the dialog: it is the only record left once
			// the process is gone, and the only one a CI run can see.
			LoggingService.Error("No usable .NET SDK was found for this process: " + Environment.NewLine + string.Join(Environment.NewLine, report));
			try {
				if (!TestMode.IsActive) {
					ExceptionBox.ShowCopyableError(
						"OpenDevelop needs the .NET SDK 10 or newer",
						string.Join(Environment.NewLine, report),
						System.Windows.Application.Current?.MainWindow);
				}
			} catch (Exception ex) {
				// A missing SDK must not turn into a crash of its own; the log already has the text.
				LoggingService.Warn("Could not show the .NET SDK error.", ex);
			}

			// Environment.ExitCode, not Shutdown's argument: the entry point is a void Main that
			// ignores Application.Run's return value, so the code has to be set on the process.
			Environment.ExitCode = 1;
			if (System.Windows.Application.Current != null)
				System.Windows.Application.Current.Shutdown();
			else
				Environment.Exit(1);
		}

		static bool reportedSdkAvailability;
		static bool reportedAfterEvaluationFailure;

		/// <summary>
		/// Reports, once per session (plus once more if in-process evaluation later fails for real), whether this machine has a .NET SDK this IDE can actually use,
		/// and whether the SDK picked under Tools &gt; Options &gt; .NET SDK is still installed.
		///
		/// Runs at startup (WorkbenchStartup.Run) as well as when a solution is opened, because the
		/// failure it describes is silent: every SDK-style project simply loads with no children/items,
		/// and the only other trace is a build-channel message ("The SDK resolver assembly ... could
		/// not be loaded") the user has no reason to be looking at. Saying it before anything is opened
		/// is what makes it actionable.
		///
		/// Three separate facts go into the message, because each fails differently:
		///  - .NET SDK 10 is what this IDE and the projects it opens target (net10.0);
		///  - the NuGet SDK resolver this IDE loads in-process is an architecture-specific
		///    (ReadyToRun) assembly, so an SDK of another architecture cannot stand in for a missing
		///    one, even though "dotnet build" from a terminal works fine with it;
		///  - the SDK picked in Options can be gone (uninstalled, moved, a network root that is not
		///    mounted).
		/// A preferred SDK being present is therefore not reassurance on its own, which is why the
		/// message says so instead of stopping at "found".
		///
		/// Deliberately the Output pad's Build category - the same channel ErrorProject.ProjectLoaded
		/// uses for a project that failed to load - and NOT a MessageBox: this text names SDK paths
		/// and a command the user has to act on, and a native modal dialog can neither be copied out
		/// of nor left open beside the Projects Pad while fixing the problem. Diagnostics belong in a
		/// pad that can be scrolled back to, not in a popup that must be dismissed to see the tree it
		/// is describing. The same lines are also carried by an exception dialog when in-process
		/// MSBuild had no usable SDK (<see cref="DotNetSdkService.DescribeAvailabilityReport"/>), since
		/// a crash report is exactly when nobody opens the pad.
		/// </summary>
		public void ReportSdkAvailability()
		{
			// The startup call runs before any project is evaluated, so it can only infer from
			// discovery. NoCompatibleInProcessSdkFound is the definitive signal and is only produced
			// by the first real evaluation; when it flips to true after an earlier report (e.g. the
			// SDK was uninstalled while the IDE ran), report again once rather than stay silent.
			bool evaluationFailed = MSBuildInternals.NoCompatibleInProcessSdkFound;
			if (reportedSdkAvailability && (reportedAfterEvaluationFailure || !evaluationFailed))
				return;

			var report = DotNetSdkService.DescribeAvailabilityReport(
				DotNetSdkService.DiscoverSdks(),
				DotNetSdkService.SelectedSdkRootPath,
				evaluationFailed,
				RuntimeInformation.ProcessArchitecture);

			// Set only once discovery has succeeded, so a transient failure above does not
			// suppress the report for the rest of the session.
			reportedSdkAvailability = true;
			reportedAfterEvaluationFailure = evaluationFailed;

			// Say nothing when there is nothing to act on: an in-process SDK 10, plus either no
			// preference or a preference that still resolves, is a working setup.
			if (report.Count == 0)
				return;

			var category = SD.OutputPad.BuildCategory;
			category.Activate(bringPadToFront: true);
			category.AppendLine(string.Empty);
			foreach (var line in report)
				category.AppendLine(line);
			category.AppendLine(string.Empty);
		}
		
		/// <summary>
		/// Converts a classic <c>.sln</c> to the XML <c>.slnx</c> format and returns the file that
		/// should actually be opened.
		/// </summary>
		/// <remarks>
		/// Best effort by design: anything that goes wrong (no usable SDK, a <c>dotnet</c> too old to
		/// know the command, an unwritable directory, a malformed solution) leaves the original
		/// <c>.sln</c> to be opened exactly as before, because failing to modernise a solution is not a
		/// reason to refuse to open it. An existing <c>.slnx</c> beside the <c>.sln</c> is adopted
		/// rather than regenerated, so a hand-edited one is never overwritten.
		/// </remarks>
		FileName MigrateToSlnxIfPossible(FileName fileName)
		{
			if (!fileName.HasExtension(".sln"))
				return fileName;
			// `dotnet sln migrate` runs in the solution's folder; a Restricted workspace opens the .sln as it is.
			if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild))
				return fileName;

			var slnxFileName = new FileName(Path.ChangeExtension(fileName, ".slnx"));
			if (SD.FileSystem.FileExists(slnxFileName)) {
				LoggingService.Info("Opening " + slnxFileName + " instead of " + fileName + " (.slnx already present).");
				return slnxFileName;
			}

			string dotnetPath;
			try {
				dotnetPath = Sdk.DotNetSdkService.ResolveEffectiveSdk()?.DotnetExecutablePath;
			} catch (Exception ex) {
				LoggingService.Warn("Could not resolve a dotnet host to migrate " + fileName + " to .slnx.", ex);
				return fileName;
			}

			if (string.IsNullOrEmpty(dotnetPath))
				return fileName;

			try {
				using (IProgramProcess process = ChildProcessStarter.Current.Start(new ProgramProcessStart {
					Executable = dotnetPath,
					Arguments = new[] { "sln", fileName.ToString(), "migrate" },
					WorkingDirectory = Path.GetDirectoryName(fileName),
					Output = ProgramOutput.Separate,
				})) {
					// Bounded: this runs on the solution-load path, so a dotnet that hangs must not
					// take the whole open with it.
					if (!process.TryReadToEnd(30000, out _, out string error)) {
						LoggingService.Warn("Timed out migrating " + fileName + " to .slnx.");
						return fileName;
					}
					int exitCode = process.Exit.Result;
					if (exitCode != 0) {
						LoggingService.Warn("dotnet sln migrate failed for " + fileName + " (exit code " + exitCode + "): " + error);
						return fileName;
					}
				}
			} catch (Exception ex) {
				LoggingService.Warn("Could not migrate " + fileName + " to .slnx.", ex);
				return fileName;
			}

			if (!SD.FileSystem.FileExists(slnxFileName)) {
				LoggingService.Warn("dotnet sln migrate reported success but produced no " + slnxFileName + ".");
				return fileName;
			}

			LoggingService.Info("Migrated " + fileName + " to " + slnxFileName + "; opening the .slnx.");
			return slnxFileName;
		}

		public bool OpenSolution(FileName fileName)
		{
			if (!CloseSolution(allowCancel: true))
				return false;
			try {
				FileUtility.ObservedLoad(OpenSolutionInternal, fileName);
			} finally {
				ClearWorkspaceTrustIfNoSolution();
			}
			return currentSolution != null;
		}
		
		public bool OpenSolution(ISolution solution)
		{
			if (solution == null)
				throw new ArgumentNullException("solution");
			if (!CloseSolution(allowCancel: true))
				return false;
			var trust = SD.GetService<IWorkspaceTrustService>();
			if (trust != null && trust.CurrentWorkspaceRoot == null && solution.FileName != null) {
				// A solution handed over as an object without a prior decision takes the open-time decision as
				// well. This method cannot tell a solution the user just created from one a caller supplied, so
				// it must not persist trust on its own.
				WorkspaceTrustPrompt.Establish(trust, solution.FileName);
			}
			this.CurrentSolution = solution;
			OnSolutionOpened(solution);
			return true;
		}
		
		void OnSolutionOpened(ISolution solution)
		{
			// Every step here runs on the UI thread while the window waits; each one slower than
			// SlowSolutionOpenedStepMilliseconds is recorded in PerfTimeline (fast-mode.md step 3).
			var step = Stopwatch.StartNew();
			foreach (var project in solution.Projects)
				project.ProjectLoaded();
			MarkIfSlow(step, "ProjectLoaded (all projects)");
			var args = new SolutionEventArgs(solution);
			foreach (EventHandler<SolutionEventArgs> handler in SolutionOpened?.GetInvocationList() ?? Array.Empty<Delegate>()) {
				step.Restart();
				handler(this, args);
				MarkIfSlow(step, "SolutionOpened: " + handler.Method.DeclaringType?.FullName + "." + handler.Method.Name);
			}
			ObserveConfigurationChanges(solution);
			step.Restart();
			MessageBus.Send(this, new SolutionOpenedMessageEventArgs(solution, NextLifecycleRevision()));
			MarkIfSlow(step, "MessageBus SolutionOpenedMessage");
			SD.FileService.RecentOpen.AddRecentProject(solution.FileName);
			step.Restart();
			Project.Converter.UpgradeViewContent.ShowIfRequired(solution);
			MarkIfSlow(step, "UpgradeViewContent.ShowIfRequired");
			foreach (var project in solution.Projects.OfType<ErrorProject>()) {
				var error = project.Exception as ProjectLoadException;
				if (error != null && error.CanShowDialog) {
					error.ShowDialog();
					break; // show at most 1 dialog
				}
			}
		}
		
		const int SlowSolutionOpenedStepMilliseconds = 50;

		static void MarkIfSlow(Stopwatch step, string name)
		{
			if (step.ElapsedMilliseconds >= SlowSolutionOpenedStepMilliseconds)
				PerfTimeline.Mark(PerfTimeline.SolutionOpen, "slow-step", name + " " + step.ElapsedMilliseconds + "ms");
		}

		void OpenProjectInternal(FileName fileName)
		{
			if (!Path.IsPathRooted(fileName))
				throw new ArgumentException("Path must be rooted!");
			WorkspaceTrustPrompt.Establish(SD.GetService<IWorkspaceTrustService>(), fileName);
			FileName solutionFile = new FileName(Path.ChangeExtension(fileName, ".sln"));
			if (!SD.FileSystem.FileExists(solutionFile)) {
				FileName solutionFileX = new FileName(Path.ChangeExtension(fileName, ".slnx"));
				// "dotnet" cannot read the .sln written for a project type that no SDK knows.
				if (SD.FileSystem.FileExists(solutionFileX) || StandaloneProjectFile.Is(fileName))
					solutionFile = solutionFileX;
			}
			ISolution solution = null;
			bool solutionOpened = false;
			// Use try-finally block to dispose the solution unless it is opened successfully. 
			try {
				if (SD.FileSystem.FileExists(solutionFile)) {
					using (var progress = SD.StatusBar.CreateProgressMonitor()) {
						solution = LoadSolutionFile(solutionFile, progress);
					}
					// If LoadSolutionFile() throws ProjectLoadException, let that be handled by the ObservedLoad.
					
					if (solution.Projects.Any(p => p.FileName == fileName)) {
						// We can use the solution as-is
						OpenSolution(solution);
						solutionOpened = true;
						return;
					}
					// The solution does not contain the project, ask the user on how to proceed:
					var parseArgs = new[] { new StringTagPair("SolutionName", Path.GetFileName(solutionFile)), new StringTagPair("ProjectName", Path.GetFileName(fileName)) };
					int res = SD.MessageService.ShowCustomDialog(SD.MessageService.ProductName,
						StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.OpenCombine.SolutionDoesNotContainProject}", parseArgs),
						0, 2,
						StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.OpenCombine.SolutionDoesNotContainProject.AddProjectToSolution}", parseArgs),
						StringParser.Parse("${res:ICSharpCode.SharpDevelop.Commands.OpenCombine.SolutionDoesNotContainProject.CreateNewSolution}", parseArgs),
						"${res:Global.IgnoreButtonText}");
					if (res == 0) {
						// Fall-through: the code below will add the project to the solution
					} else if (res == 1) {
						// Create new solution: first make a backup of the old one
						try {
							File.Copy(solutionFile, Path.ChangeExtension(solutionFile, ".old.sln"), true);
						} catch (IOException) {
						}
						// Replace solution with an empty one:
						solution.Dispose();
						solution = CreateEmptySolutionFile(solutionFile);
						// Fall-through: the code below will add the project to the solution
					} else {
						// ignore, just open the solution as-is
						OpenSolution(solution);
						solutionOpened = true;
						return;
					}
				} else {
					// Solution does not already exist; create a new one
					solution = CreateEmptySolutionFile(solutionFile);
				}
				solution.AddExistingProject(fileName);
				solution.Save();
				OpenSolution(solution);
				solutionOpened = true;
			} finally {
				// Dispose the solution if it was not opened successfully
				if (solution != null && !solutionOpened)
					solution.Dispose();
			}
		}
		#endregion
		
		#region CloseSolution
		public event EventHandler<SolutionClosingEventArgs> SolutionClosing = delegate { };
		public event EventHandler<SolutionEventArgs> SolutionClosed = delegate { };
		
		public bool CloseSolution(bool allowCancel = true)
		{
			SD.MainThread.VerifyAccess();
			SupersedeLoadsInProgress();
			if (!FolderWorkspace.Close(allowCancel))
				return false;
			var solution = this.CurrentSolution;
			if (solution == null)
				return true;
			
			var cancelEventArgs = new SolutionClosingEventArgs(solution, allowCancel);
			SolutionClosing(this, cancelEventArgs);
			if (allowCancel && cancelEventArgs.Cancel)
				return false;
			
			foreach (var project in solution.Projects)
				project.SavePreferences();
			solution.SavePreferences();
			
			if (!SD.Workbench.CloseAllSolutionViews(force: !allowCancel))
				return false;
			
			// If a build is running, cancel it.
			// If we would let a build run but unload the MSBuild projects, the next project.StartBuild call
			// could cause an exception.
			SD.BuildService.CancelBuild();
			
			CurrentProject = null;
			
			StopObservingConfigurationChanges(solution);
			this.CurrentSolution = null; // this will fire the CurrentSolutionChanged event
			SD.GetService<IWorkspaceTrustService>()?.SetCurrentWorkspace(null);
			SolutionClosed(this, new SolutionEventArgs(solution));
			MessageBus.Send(this, new SolutionClosedMessageEventArgs(solution, NextLifecycleRevision()));
			solution.Dispose();
			return true;
		}

		long NextLifecycleRevision() => ++lifecycleRevision;

		/// <summary>The keys of the project's language-service slices: one per TargetFramework when
		/// multi-targeted, a single unnamed one otherwise (LanguageServiceProjectSnapshotFactory).</summary>
		static HashSet<string> LanguageServiceSlices(IProject project)
		{
			var frameworks = ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceProjectSnapshotFactory.GetTargetFrameworks(project);
			return frameworks.Count <= 1
				? new HashSet<string> { "" }
				: new HashSet<string>(frameworks, StringComparer.OrdinalIgnoreCase);
		}

		/// <summary>The slices a project had before an in-place reload found that its set changed and
		/// declined, until a reload returns false for it again. The project already holds the new
		/// evaluation by then, so a second caller (the background restore and the file watcher both
		/// react to one edit) would otherwise compare the new set with itself, reload in place and
		/// never take the solution route.</summary>
		readonly System.Runtime.CompilerServices.ConditionalWeakTable<IProject, HashSet<string>> pendingSliceChanges = new();

		public bool ReloadProject(IProject project)
		{
			SD.MainThread.VerifyAccess();
			if (project == null || project.ParentSolution != CurrentSolution)
				return false;
			// Placeholders reload by evaluating the project file again and swapping the placeholder
			// for the result; loaded projects re-evaluate in place below.
			if (project is UnloadedProject || project is ErrorProject || project is MissingProject)
				return ReloadUnloadedProject(project);
			if (!(project is MSBuildBasedProject msbuildProject) || project.ParentSolution == null || project.ParentSolution != CurrentSolution)
				return false;
			if (!pendingSliceChanges.TryGetValue(project, out var slicesBefore))
				slicesBefore = LanguageServiceSlices(project);
			try {
				msbuildProject.ReloadFromDisk();
			} catch (Exception ex) {
				LoggingService.Warn("Reloading " + project.FileName + " in place failed; reloading the solution instead.", ex);
				return false;
			}
			// The language service can add and update a project's per-TargetFramework slices but not
			// drop one (the protocol has no "remove project"), so an edit that changes the set - a
			// framework removed from TargetFrameworks, or single <-> multi-targeted - would leave the
			// old slice and its reference graph in the host. The solution reload rebuilds the
			// host's workspace from scratch. (Removed ProjectReferences are fine in place: each
			// slice's reference list is replaced as a whole.)
			if (!slicesBefore.SetEquals(LanguageServiceSlices(project))) {
				LoggingService.Info("The target frameworks of " + project.Name + " changed; reloading the solution.");
				pendingSliceChanges.AddOrUpdate(project, slicesBefore);
				return false;
			}
			pendingSliceChanges.Remove(project);
			MessageBus.Send(this, new ProjectReloadedMessageEventArgs(project, NextLifecycleRevision()));
			return true;
		}

		/// <summary>
		/// Replaces a loaded project with an <see cref="UnloadedProject"/> placeholder at the same
		/// position, records the state per user and saves the solution preferences. The removed
		/// project is disposed by the solution model, so its evaluation and language-service slice go
		/// away while the solution file keeps its project entry and configurations.
		/// </summary>
		public bool UnloadProject(IProject project)
			=> UnloadProject(project, UnloadDocumentPolicy.Prompt);

		public bool UnloadProject(IProject project, UnloadDocumentPolicy documentPolicy)
		{
			SD.MainThread.VerifyAccess();
			if (project == null || project.ParentSolution != CurrentSolution)
				return false;
			if (project is UnloadedProject || project is ErrorProject || project is MissingProject)
				return false;
			if (project.ParentFolder is not SolutionFolder folder)
				return false;

			// Visual Studio asks about unsaved work, closes the project's documents, and stops a debug
			// session that this unload would pull the ground from under. A dirty document is never
			// discarded silently: Cancel/Prompt-with-No leave the project loaded.
			var openViews = SD.Workbench.WorkbenchWindowCollection
				.SelectMany(window => window.ViewContents.Select(view => new { Window = window, View = view }))
				.Where(entry => entry.View.PrimaryFileName != null
					&& SD.ProjectService.FindProjectContainingFile(entry.View.PrimaryFileName) == project)
				.ToList();
			var dirtyFiles = openViews
				.Select(entry => SD.FileService.GetOpenedFile(entry.View.PrimaryFileName))
				.Where(file => file?.IsDirty == true)
				.Distinct()
				.ToList();
			if (dirtyFiles.Count > 0) {
				bool save = documentPolicy switch {
					UnloadDocumentPolicy.Save => true,
					UnloadDocumentPolicy.Cancel => false,
					_ => SD.MessageService.AskQuestion("${res:ProjectBrowser.UnloadProject.SaveFiles}", "${res:ProjectBrowser.UnloadProject.Title}")
				};
				if (!save)
					return false;
				foreach (var file in dirtyFiles) {
					ICSharpCode.SharpDevelop.Commands.SaveFile.Save(file);
					if (file.IsDirty)
						return false;
				}
			}
			foreach (var entry in openViews) {
				entry.Window.CloseWindow(false);
			}
			try {
				foreach (var bookmark in SD.BookmarkManager.GetProjectBookmarks(project)
					         .Where(bookmark => bookmark.GetType().Name == "BreakpointBookmark")
					         .ToList()) {
					SD.BookmarkManager.RemoveMark(bookmark);
				}
			} catch (Exception ex) {
				LoggingService.Warn("Could not remove the breakpoints of " + project.Name + ".", ex);
			}
			try {
				if (SD.Debugger.IsDebugging)
					SD.Debugger.Stop();
			} catch (Exception ex) {
				LoggingService.Warn("Could not stop the debugger before unloading " + project.Name + ".", ex);
			}

			var placeholder = new UnloadedProject(CreateLoadInformation(project));
			if (!folder.ReplaceItem(project, placeholder))
				return false;
			if (ReferenceEquals(CurrentProject, project))
				CurrentProject = placeholder;
			CurrentSolution.SetProjectUnloaded(project.FileName, true);
			CurrentSolution.SavePreferences();
			return true;
		}

		public int UnloadProjects(ISolutionFolder folder)
		{
			SD.MainThread.VerifyAccess();
			if (folder == null || folder.ParentSolution != CurrentSolution)
				return 0;
			int count = 0;
			foreach (var project in ProjectsIn(folder).ToList()) {
				if (project is UnloadedProject || project is ErrorProject || project is MissingProject)
					continue;
				if (UnloadProject(project))
					count++;
			}
			return count;
		}

		public int ReloadProjects(ISolutionFolder folder)
		{
			SD.MainThread.VerifyAccess();
			if (folder == null || folder.ParentSolution != CurrentSolution)
				return 0;
			int count = 0;
			foreach (var project in ProjectsIn(folder).ToList()) {
				if (project is UnloadedProject || project is ErrorProject || project is MissingProject) {
					if (ReloadProject(project))
						count++;
				}
			}
			return count;
		}

		static IEnumerable<IProject> ProjectsIn(ISolutionFolder folder)
		{
			foreach (var item in folder.Items) {
				if (item is IProject project)
					yield return project;
				else if (item is ISolutionFolder subFolder)
					foreach (var child in ProjectsIn(subFolder))
						yield return child;
			}
		}

		bool ReloadUnloadedProject(IProject project)
		{
			if (project.ParentFolder is not SolutionFolder folder)
				return false;
			// Clear the recorded state first: LoadProjectWithErrorHandling consults it and would
			// otherwise hand back another UnloadedProject placeholder instead of evaluating the file.
			CurrentSolution.SetProjectUnloaded(project.FileName, false);
			var reloaded = LoadProjectWithErrorHandling(CreateLoadInformation(project), forceLoad: true);
			if (!folder.ReplaceItem(project, reloaded)) {
				CurrentSolution.SetProjectUnloaded(project.FileName, true);
				return false;
			}
			if (ReferenceEquals(CurrentProject, project))
				CurrentProject = reloaded;
			CurrentSolution.SavePreferences();
			return true;
		}

		/// <summary>Copies the parts of a loaded project (or placeholder) that the solution file needs
		/// into a fresh load request, so unloading and reloading neither lose the project's GUID/type
		/// nor its ProjectConfigurationPlatforms entries.</summary>
		static ProjectLoadInformation CreateLoadInformation(IProject project)
		{
			var info = new ProjectLoadInformation(project.ParentSolution, project.FileName, project.Name) {
				IdGuid = project.IdGuid,
				TypeGuid = project.TypeGuid,
				ActiveProjectConfiguration = project.ActiveConfiguration,
				ConfigurationMapping = project.ConfigurationMapping
			};
			foreach (var section in project.ProjectSections) {
				info.ProjectSections.Add(section);
			}
			return info;
		}

		/// <summary>Loads a project and, for the failures the solution loaders already handle, keeps
		/// the project in the solution as <see cref="MissingProject"/> or <see cref="ErrorProject"/>
		/// instead of failing the whole operation.</summary>
		internal static IProject LoadProjectWithErrorHandling(ProjectLoadInformation projectInfo, bool forceLoad = false)
		{
			// A solution filter is authoritative for which projects load; a plain solution consults
			// the per-user unloaded set instead. Either way the project keeps its solution entry and
			// configuration mapping without evaluating the project file.
			if (!forceLoad) {
				if (projectInfo.Solution is Solution filtered && filtered.SolutionFilter != null) {
					if (!filtered.SolutionFilter.Includes(projectInfo.FileName))
						return new UnloadedProject(projectInfo);
				} else if (projectInfo.Solution.IsProjectUnloaded(projectInfo.FileName)) {
					return new UnloadedProject(projectInfo);
				}
			}

			Exception exception;
			try {
				return SD.ProjectService.LoadProject(projectInfo);
			} catch (FileNotFoundException) {
				return new MissingProject(projectInfo);
			} catch (ProjectLoadException ex) {
				exception = ex;
			} catch (IOException ex) {
				exception = ex;
			} catch (UnauthorizedAccessException ex) {
				exception = ex;
			}
			LoggingService.Warn("Project load error", exception);
			return new ErrorProject(projectInfo, exception);
		}

		void ObserveConfigurationChanges(ISolution solution)
		{
			if (ReferenceEquals(configurationObservedSolution, solution))
				return;
			if (configurationObservedSolution != null)
				configurationObservedSolution.ActiveConfigurationChanged -= ActiveConfigurationChanged;
			configurationObservedSolution = solution;
			solution.ActiveConfigurationChanged += ActiveConfigurationChanged;
		}

		void StopObservingConfigurationChanges(ISolution solution)
		{
			if (!ReferenceEquals(configurationObservedSolution, solution))
				return;
			solution.ActiveConfigurationChanged -= ActiveConfigurationChanged;
			configurationObservedSolution = null;
		}

		void ActiveConfigurationChanged(object sender, EventArgs e)
		{
			var solution = sender as ISolution;
			if (solution == null || !ReferenceEquals(solution, CurrentSolution))
				return;
			MessageBus.Send(this, new SolutionConfigurationChangedMessageEventArgs(solution, solution.ActiveConfiguration, NextLifecycleRevision()));
		}
		#endregion
		
		#region IsSolutionOrProjectFile
		public bool IsSolutionOrProjectFile(FileName fileName)
		{
			AddInTreeNode addinTreeNode = SD.AddInTree.GetTreeNode("/SharpDevelop/Workbench/Combine/FileFilter");
			foreach (Codon codon in addinTreeNode.Codons) {
				string pattern = codon.Properties.Get("extensions", "*.*");
				if (pattern != "*.*" && FileUtility.MatchesPattern(fileName, pattern)) {
					return true;
				}
			}
			return false;
		}
		#endregion
		
		#region LoadSolutionFile + CreateEmptySolutionFile
		public ISolution LoadSolutionFile(FileName fileName, IProgressMonitor progress)
		{
			BundledDotNetSdk.WhenLoaded(fileName).GetAwaiter().GetResult();
			return LoadSolution(fileName, progress);
		}

		Solution LoadSolution(FileName fileName, IProgressMonitor progress, SolutionFilter filter = null)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			if (progress == null)
				throw new ArgumentNullException("progress");
			if (fileName.IsRelative)
				throw new ArgumentException("Path must be rooted!");
			Solution solution = new Solution(fileName, new ProjectChangeWatcher(fileName), SD.FileService) {
				SolutionFilter = filter
			};
			bool ok = false;
			try {
				if (fileName.HasExtension(".slnx")) {
					using (var loader = new SlnxSolutionLoader(fileName)) {
						loader.ReadSolution(solution, progress);
					}
				} else {
					using (var loader = new SolutionLoader(fileName)) {
						loader.ReadSolution(solution, progress);
					}
				}
				ok = true;
			} finally {
				if (!ok)
					solution.Dispose();
			}
			if (filter != null) {
				var present = solution.AllItems.OfType<IProject>()
					.Select(project => FileUtility.GetRelativePath(solution.Directory.ToString(), project.FileName.ToString()).Replace('\\', '/'))
					.ToList();
				solution.FilterMissingProjects = filter.ProjectPaths
					.Where(path => !present.Contains(path, StringComparer.OrdinalIgnoreCase))
					.ToList();
				if (solution.FilterMissingProjects.Count > 0) {
					LoggingService.Warn("Solution filter '" + filter.FilterFileName + "' lists projects that are not in the solution: "
						+ string.Join(", ", solution.FilterMissingProjects));
				}
			}
			return solution;
		}
		
		public ISolution CreateEmptySolutionFile(FileName fileName)
		{
			if (fileName == null)
				throw new ArgumentNullException("fileName");
			if (fileName.IsRelative)
				throw new ArgumentException("Path must be rooted!");
			BundledDotNetSdk.WhenLoaded().GetAwaiter().GetResult(); // For the projects that are added to it.
			Solution solution = new Solution(fileName, new ProjectChangeWatcher(fileName), SD.FileService);
			solution.LoadPreferences();
			return solution;
		}
		#endregion
		
		#region IProjectServiceRaiseEvents
		public event EventHandler<ProjectEventArgs> ProjectCreated = delegate { };
		public event EventHandler<SolutionEventArgs> SolutionCreated = delegate { };
		public event EventHandler<ProjectItemEventArgs> ProjectItemAdded = delegate { };
		public event EventHandler<ProjectItemEventArgs> ProjectItemRemoved = delegate { };
		
		void IProjectServiceRaiseEvents.RaiseProjectCreated(ProjectEventArgs e)
		{
			ProjectCreated(this, e);
		}
		
		void IProjectServiceRaiseEvents.RaiseSolutionCreated(SolutionEventArgs e)
		{
			SolutionCreated(this, e);
		}
		
		void IProjectServiceRaiseEvents.RaiseProjectItemAdded(ProjectItemEventArgs e)
		{
			ProjectItemAdded(this, e);
		}
		
		void IProjectServiceRaiseEvents.RaiseProjectItemRemoved(ProjectItemEventArgs e)
		{
			ProjectItemRemoved(this, e);
		}
		#endregion
		
		#region Project Bindings
		readonly IReadOnlyList<ProjectBindingDescriptor> projectBindings;
		
		public IReadOnlyList<ProjectBindingDescriptor> ProjectBindings {
			get { return projectBindings; }
		}
		
		public IProject LoadProject(ProjectLoadInformation info)
		{
			if (info == null)
				throw new ArgumentNullException("info");
			info.ProgressMonitor.CancellationToken.ThrowIfCancellationRequested();
			ProjectBindingDescriptor descriptor = null;
			if (info.TypeGuid != Guid.Empty) {
				descriptor = projectBindings.FirstOrDefault(b => b.TypeGuid == info.TypeGuid);
			}
			if (descriptor == null) {
				string extension = info.FileName.GetExtension();
				if (extension.Equals(".proj", StringComparison.OrdinalIgnoreCase) || extension.Equals(".build", StringComparison.OrdinalIgnoreCase))
					return new MSBuildFileProject(info);
				if (extension.Equals(".shproj", StringComparison.OrdinalIgnoreCase)) {
					if (!SD.FileSystem.FileExists(info.FileName))
						throw new FileNotFoundException("Project file not found", info.FileName);
					return new SharedProject(info);
				}
				descriptor = projectBindings.FirstOrDefault(b => extension.Equals(b.ProjectFileExtension, StringComparison.OrdinalIgnoreCase));
			}
			if (descriptor == null)
				throw new ProjectLoadException(SD.ResourceService.GetString("ICSharpCode.SharpDevelop.Commands.ProjectBrowser.NoBackendForProjectType"));
			
			// Set type GUID based on file extension
			info.TypeGuid = descriptor.TypeGuid;
			IProjectBinding binding = descriptor.Binding;
			if (binding == null)
				throw new ProjectLoadException(SD.ResourceService.GetString("ICSharpCode.SharpDevelop.Commands.ProjectBrowser.NoBackendForProjectType"));
			if (!binding.HandlingMissingProject && !SD.FileSystem.FileExists(info.FileName))
				throw new FileNotFoundException("Project file not found", info.FileName);
			var result = binding.LoadProject(info);
			if (result == null)
				throw new InvalidOperationException("IProjectBinding.LoadProject() must not return null");
			return result;
		}
		#endregion
		
		#region Target Frameworks
		readonly IReadOnlyList<TargetFramework> targetFrameworks;
		
		public IReadOnlyList<TargetFramework> TargetFrameworks {
			get { return targetFrameworks; }
		}
		#endregion
	}
}
