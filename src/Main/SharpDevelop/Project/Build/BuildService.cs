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
using System.Windows.Input;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project
{
	sealed class BuildService : IBuildService
	{
		readonly BuildModifiedProjectsOnlyService buildModifiedProjectsOnly;
		
		public BuildService()
		{
			this.buildModifiedProjectsOnly = new BuildModifiedProjectsOnlyService(this, SD.ProjectService);
		}
		
		public event EventHandler<BuildEventArgs> BuildStarted;
		public event EventHandler<BuildEventArgs> BuildFinished;
		
		RunningBuild guiBuild;
		
		public bool IsBuilding {
			get { return guiBuild != null; }
		}
		
		public void CancelBuild()
		{
			if (guiBuild != null)
				guiBuild.Cancel();
		}
		
		public async Task<BuildResults> BuildAsync(IEnumerable<IProject> projects, BuildOptions options)
		{
			if (projects == null)
				throw new ArgumentNullException("projects");
			if (options == null)
				throw new ArgumentNullException("options");
			SD.MainThread.VerifyAccess();
			if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild)) {
				BuildResults denied = new BuildResults();
				BuildError deniedError = new BuildError(null, WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
				denied.Add(deniedError);
				TaskService.Add(new SDTask(deniedError));
				denied.Result = BuildResultCode.Error;
				WorkspaceTrust.Demand(TrustCapability.ExecuteBuild);
				return denied;
			}
			var turn = await RunningBuild.WaitForTurnAsync(() => guiBuild, () => StartAfterDesignerBuild.Instance.IsBuilding, () => SD.ProjectService.CurrentSolution);
			if (turn == RunningBuild.Turn.Cancelled)
				return new BuildResults { Result = BuildResultCode.Cancelled };
			if (turn == RunningBuild.Turn.Refused) {
				BuildResults results = new BuildResults();
				BuildError error = new BuildError(null, ResourceService.GetString("MainWindow.CompilerMessages.MSBuildAlreadyRunning"));
				results.Add(error);
				// The status bar goes on with the build that runs
				if (!options.IsStartedByDesigner) {
					SD.StatusBar.SetMessage(ResourceService.GetString("MainWindow.CompilerMessages.MSBuildAlreadyRunning"));
					TaskService.Add(new SDTask(error));
				}
				results.Result = BuildResultCode.MSBuildAlreadyRunning;
				return results;
			}
			var projectsList = projects.ToList();
			var build = guiBuild = new RunningBuild();
			// Build menu/toolbar commands key their enabled state off IsBuilding; a build started
			// programmatically (e.g. by the designer) raises no input event that would make WPF
			// re-query them, so do it explicitly on both transitions.
			CommandManager.InvalidateRequerySuggested();
			try {
				using (var progressMonitor = SD.StatusBar.CreateProgressMonitor(build.Token)) {
					if (BuildStarted != null)
						BuildStarted(this, new BuildEventArgs(projectsList, options));
					
					var trackedFeature = SD.AnalyticsMonitor.TrackFeature("ICSharpCode.SharpDevelop.Project.BuildEngine.Build");
					SD.StatusBar.SetMessage(StringParser.Parse("${res:MainWindow.CompilerMessages.BuildVerb}..."));
					// Show the Output pad with the Build category selected so the user can follow
					// the build as it runs (Activate switches CurrentCategory, and with
					// bringPadToFront: true also docks/brings the pad to the front).
					SD.OutputPad.BuildCategory.Activate(bringPadToFront: true);
					var sink = new UIBuildFeedbackSink(SD.OutputPad.BuildCategory, SD.StatusBar);
					if (!await WaitForRestoreAsync(sink, build.Token)) {
						var cancelled = new BuildResults { Result = BuildResultCode.Cancelled };
						sink.ReportMessage(new RichText(cancelled.StatusText));
						SD.StatusBar.SetLocalizedMessage(() => cancelled.StatusText);
						trackedFeature.EndTracking();
						BuildFinished?.Invoke(this, new BuildEventArgs(projectsList, options, cancelled));
						return cancelled;
					}
					projectsList = projectsList.ConvertAll(Current);
					IBuildable buildable;
					if (projectsList.Count == 1)
						buildable = projectsList[0];
					else
						buildable = new MultipleProjectBuildable(projectsList);
					
					buildable = buildModifiedProjectsOnly.WrapBuildable(buildable, options.BuildDetection);

					// Actually run the build:
					// [TimingDiag] ad-hoc instrumentation (integration-test rebuild-overhead
					// investigation, 2026-08-11) - remove once that's resolved.
					var buildSw = System.Diagnostics.Stopwatch.StartNew();
					var results = await BuildEngine.BuildAsync(buildable, options, sink, progressMonitor);
					LoggingService.Debug($"[TimingDiag] BuildEngine.BuildAsync detection={options.BuildDetection} elapsedMs={buildSw.ElapsedMilliseconds} result={results.Result} projects={projectsList.Count}");

					SD.StatusBar.SetLocalizedMessage(() => results.StatusText);
					trackedFeature.EndTracking();
					if (BuildFinished != null)
						BuildFinished(this, new BuildEventArgs(projectsList, options, results));
					
					return results;
				}
			} finally {
				guiBuild = null;
				build.End();
				CommandManager.InvalidateRequerySuggested();
			}
		}
		
		/// <summary>Waits until no restore runs in the background, and says so. False when the build was cancelled meanwhile.</summary>
		static async Task<bool> WaitForRestoreAsync(IBuildFeedbackSink sink, CancellationToken cancellationToken)
		{
			if (SD.GetService<IWorkspaceRestoreService>() is not { } restoreService)
				return true;
			var restore = restoreService.WaitBeforeBuildAsync(cancellationToken);
			if (!restore.IsCompleted) {
				string message = StringParser.Parse("${res:MainWindow.CompilerMessages.RestoringPackages}");
				SD.StatusBar.SetMessage(message);
				sink.ReportMessage(new RichText(message));
			}
			try {
				await restore;
			} catch (OperationCanceledException) {
				return false;
			}
			SD.StatusBar.SetMessage(StringParser.Parse("${res:MainWindow.CompilerMessages.BuildVerb}..."));
			return !cancellationToken.IsCancellationRequested;
		}

		/// <summary>After a restore, a project that could not be loaded before may have been replaced by the loaded one.</summary>
		static IProject Current(IProject project)
		{
			var projects = SD.ProjectService.CurrentSolution?.Projects;
			return projects == null || projects.Contains(project) ? project : projects.FirstOrDefault(p => p.FileName == project.FileName) ?? project;
		}

		public Task<BuildResults> BuildAsync(IProject project, BuildOptions options)
		{
			if (project != null)
				return BuildAsync(new[] { project }, options);
			else
				return Task.FromResult(new BuildResults { Result = BuildResultCode.Error });
		}
		
		public Task<BuildResults> BuildAsync(ISolution solution, BuildOptions options)
		{
			if (solution != null) {
				var solutionConfiguration = new ConfigurationAndPlatform(options.SolutionConfiguration ?? solution.ActiveConfiguration.Configuration,
			                                                         options.SolutionPlatform ?? solution.ActiveConfiguration.Platform);
				return BuildAsync(solution.Projects.Where(p => p.ConfigurationMapping.IsBuildEnabled(solutionConfiguration)), options);
			} else {
				return Task.FromResult(new BuildResults { Result = BuildResultCode.Error });
			}
		}
		
		public Task<BuildResults> BuildInBackgroundAsync(IBuildable buildable, BuildOptions options, IBuildFeedbackSink buildFeedbackSink, IProgressMonitor progressMonitor)
		{
			return BuildEngine.BuildAsync(buildable, options, buildFeedbackSink, progressMonitor);
		}
	}
}
