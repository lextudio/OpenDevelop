// Copyright (c) 2026 SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Restores a trusted workspace after it opens so the language-service project snapshots can
	/// resolve NuGet analyzers, generated sources and editorconfig files without requiring a build.
	/// </summary>
	sealed class BackgroundWorkspaceRestoreService : IWorkspaceRestoreService, IDisposable
	{
		const string OutputChannelName = "Restore";
		readonly IDisposable solutionOpenedSubscription;
		readonly IDisposable solutionClosedSubscription;
		readonly SemaphoreSlim restoreGate = new SemaphoreSlim(1, 1);
		readonly IWorkspaceTrustService workspaceTrust;
		CancellationTokenSource restoreCancellation;
		long generation;
		volatile Task lastRestore = Task.CompletedTask;
		// What a restore had written when each project was last evaluated here. Kept beyond one restore: one that is
		// replaced after writing its files never comes to reload the projects.
		readonly System.Runtime.CompilerServices.ConditionalWeakTable<IProject, string> evaluatedFrom = new();
		bool disposed;

		public BackgroundWorkspaceRestoreService()
		{
			// Declared as a <Service> in ICSharpCode.SharpDevelop.addin, so SD.GetService resolves it from the
			// add-in tree on demand and it is not null this early. Were it absent, WorkspaceTrust.IsAllowed answers
			// true for every capability and trust can never change, so the open-time restore still runs and there
			// is nothing to subscribe to; say so instead of skipping the subscription silently.
			workspaceTrust = SD.GetService<IWorkspaceTrustService>();
			if (workspaceTrust == null)
				LoggingService.Warn("No IWorkspaceTrustService: background restore will not react to trust changes.");
			solutionOpenedSubscription = MessageBus<SolutionOpenedMessageEventArgs>.Subscribe(OnSolutionOpened);
			solutionClosedSubscription = MessageBus<SolutionClosedMessageEventArgs>.Subscribe(OnSolutionClosed);
			if (workspaceTrust != null)
				workspaceTrust.TrustChanged += WorkspaceTrustChanged;
			Sdk.VisualStudioBuildTools.Changed += BuildToolsChanged;
			if (SD.ProjectService.CurrentSolution is ISolution solution)
				QueueRestore(solution, null, automatic: true);
		}

		void OnSolutionOpened(object sender, SolutionOpenedMessageEventArgs e) => QueueRestore(e.Solution, null, automatic: true);

		void OnSolutionClosed(object sender, SolutionClosedMessageEventArgs e) => CancelRestore();

		void WorkspaceTrustChanged(object sender, EventArgs e)
		{
			if (SD.ProjectService.CurrentSolution is ISolution solution)
				QueueRestore(solution, null, automatic: true);
		}

		/// <summary>The open solution follows other build tools or another .NET SDK at once.</summary>
		void BuildToolsChanged(object sender, EventArgs e)
		{
			if (SD.ProjectService.CurrentSolution is not ISolution solution)
				return;
			// A C++ project is read with the files of its tools; one that could not be read may be readable now.
			foreach (var project in solution.Projects.Where(project => project is MSBuildBasedProject { IsBuiltByDotNet: false } or ErrorProject).ToArray())
				SD.ProjectService.ReloadProject(project);
			QueueRestore(solution, null, automatic: true);
			// All others are read again after the restore, also when it writes nothing: their references come from the new tools.
			foreach (var project in solution.Projects.OfType<MSBuildBasedProject>().Where(project => project.IsBuiltByDotNet))
				evaluatedFrom.AddOrUpdate(project, string.Empty);
		}

		public void RestoreProject(IProject project)
		{
			if (project?.ParentSolution != SD.ProjectService.CurrentSolution)
				return;
			QueueRestore(project.ParentSolution, project, automatic: false);
		}

		public void RestoreAddedProjects(IReadOnlyCollection<IProject> projects)
		{
			var solution = SD.ProjectService.CurrentSolution;
			var added = projects.OfType<MSBuildBasedProject>().Where(project => project.IsBuiltByDotNet && project.ParentSolution == solution).ToArray();
			if (solution == null || added.Length == 0)
				return;
			// A restore that still runs is replaced by this one, so it has to do the work of both.
			QueueRestore(solution, added.Length == 1 && restoreCancellation == null ? added[0] : null, automatic: true);
		}

		void QueueRestore(ISolution solution, IProject project, bool automatic)
		{
			if (disposed)
				return;
			foreach (var msbuildProject in solution.Projects.OfType<MSBuildBasedProject>())
				evaluatedFrom.GetValue(msbuildProject, _ => msbuildProject.GetRestoreOutputState());
			if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild)) {
				OutputChannel.WriteResource(OutputChannelName, "Output.Restore.Skipped", "Restore skipped: {0}", WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
				return;
			}
			CancelRestore();
			if (automatic && HasNothingToRestore(solution))
				return;
			var cancellation = new CancellationTokenSource();
			restoreCancellation = cancellation;
			long requestGeneration = ++generation;
			// Requests replace each other and run one at a time, so the last one ends after those before it.
			var restore = RestoreAsync(solution, project, automatic, requestGeneration, cancellation);
			lastRestore = Task.WhenAll(lastRestore, restore);
			restore.FireAndForget();
		}

		static bool HasNothingToRestore(ISolution solution)
			=> solution.Projects.Count > 0 && solution.Projects.All(project => project is MSBuildBasedProject && StandaloneProjectFile.Is(project.FileName));

		public async Task WaitForRestoreAsync(CancellationToken cancellationToken)
		{
			Task current;
			do {
				current = lastRestore;
				await current.WaitAsync(cancellationToken).ConfigureAwait(false);
			} while (current != lastRestore);
		}

		public Task WaitBeforeBuildAsync(CancellationToken cancellationToken)
			=> RestoreBeforeBuild.WaitAsync(WaitForRestoreAsync, () => SD.MainThread.InvokeIfRequired(CancelRestore),
				RestoreBeforeBuild.Limit, RestoreBeforeBuild.StopLimit, cancellationToken);

		void CancelRestore()
		{
			++generation;
			var cancellation = Interlocked.Exchange(ref restoreCancellation, null);
			if (cancellation != null) {
				try {
					cancellation.Cancel();
				} catch (ObjectDisposedException) {
					// RestoreAsync's finally disposed it between the exchange above and now: already finished.
				}
			}
		}

		async Task RestoreAsync(ISolution solution, IProject project, bool automatic, long requestGeneration, CancellationTokenSource requestCancellation)
		{
			bool enteredGate = false;
			CancellationToken cancellationToken = requestCancellation.Token;
			try {
				await restoreGate.WaitAsync(cancellationToken).ConfigureAwait(false);
				enteredGate = true;
				// Let solution loading and the first workspace snapshot settle before launching an
				// external MSBuild process. This is not a build and does not publish build diagnostics.
				await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
				if (!IsCurrent(solution, requestGeneration) || !WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild))
					return;
				var engine = SD.MSBuildEngine as MinimalMSBuildEngine;
				if (engine == null)
					return;
				string target = (project?.FileName ?? solution.FileName).ToString();
				OutputChannel.WriteResource(OutputChannelName, automatic ? "Output.Restore.BackgroundStarted" : "Output.Restore.RequestedStarted", (automatic ? "Background" : "Requested") + " restore started: {0}", target);
				IOutputCategory output = SD.OutputPad.GetOrCreateCategory(OutputChannelName);
				if (!automatic)
					await SD.MainThread.InvokeAsync(() => output.Activate(false)).ConfigureAwait(false);
				var feedback = new RestoreFeedbackSink(output);
				bool restored = await engine.RestoreAsync(target, new ProjectBuildOptions(BuildTarget.Build), feedback, cancellationToken).ConfigureAwait(false);
				if (!restored || !IsCurrent(solution, requestGeneration) || !WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild)) {
					if (!cancellationToken.IsCancellationRequested)
						OutputChannel.WriteResource(OutputChannelName, "Output.Restore.Failed", "Restore failed: {0}", target);
					return;
				}

				await ReloadProjectsAfterRestoreAsync(solution, project, requestGeneration).ConfigureAwait(false);
				OutputChannel.WriteResource(OutputChannelName, "Output.Restore.Completed", "Restore completed: {0}", target);
			} catch (OperationCanceledException) {
				// Replaced by a newer solution/trust request or application shutdown.
			} catch (Exception ex) {
				LoggingService.Warn("Background workspace restore failed for " + solution.FileName, ex);
			} finally {
				if (enteredGate)
					restoreGate.Release();
				Interlocked.CompareExchange(ref restoreCancellation, null, requestCancellation);
				requestCancellation.Dispose();
			}
		}

		async Task ReloadProjectsAfterRestoreAsync(ISolution solution, IProject requestedProject, long requestGeneration)
		{
			var projects = requestedProject != null ? new[] { requestedProject }
				: await SD.MainThread.InvokeAsync(() => solution.Projects.ToArray()).ConfigureAwait(false);
			// One project at a time, below the priority of input: a large one takes seconds to evaluate.
			foreach (var project in projects)
				await SD.MainThread.InvokeAsync(() => ReloadProjectAfterRestore(solution, project, requestedProject != null, requestGeneration), DispatcherPriority.Background).ConfigureAwait(false);
		}

		void ReloadProjectAfterRestore(ISolution solution, IProject project, bool requested, long requestGeneration)
		{
			// The solution may have changed since the project before this one.
			if (!IsCurrent(solution, requestGeneration) || !solution.Projects.Contains(project))
				return;
			// ProjectService.ReloadProject swaps a placeholder for the freshly evaluated project, so reloading an
			// UnloadedProject here would silently undo the user's Unload Project (and its saved state). The user
			// reloads it explicitly; an Error/Missing placeholder may well become valid after a restore.
			if (project is UnloadedProject)
				return;
			// A restore that wrote nothing for this project leaves its evaluation as it is. Reloading all of them
			// blocked the window for 9 s in a solution of 84 projects (doc/technotes/fast-mode.md).
			string restored = (project as MSBuildBasedProject)?.GetRestoreOutputState();
			if (restored != null) {
				if (!requested && evaluatedFrom.TryGetValue(project, out string before) && before == restored)
					return;
				evaluatedFrom.AddOrUpdate(project, restored);
			}
			if (!SD.ProjectService.ReloadProject(project)) {
				// ReloadProject deliberately returns false when project shape changed (for example
				// TargetFrameworks changed). The normal watcher will take the full-solution route
				// for that rare case; a background restore never closes user documents itself.
				LoggingService.Debug("Background restore did not reload project " + project.FileName);
			}
		}

		sealed class RestoreFeedbackSink : IBuildFeedbackSink
		{
			readonly IOutputCategory output;

			public RestoreFeedbackSink(IOutputCategory output) => this.output = output;

			public void ReportError(BuildError error) => output?.AppendLine(new RichText(error.ToString()));

			public void ReportMessage(RichText message) => output?.AppendLine(message);
		}

		bool IsCurrent(ISolution solution, long requestGeneration)
			=> !disposed && requestGeneration == Interlocked.Read(ref generation) && ReferenceEquals(SD.ProjectService.CurrentSolution, solution);

		public void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			CancelRestore();
			solutionOpenedSubscription.Dispose();
			solutionClosedSubscription.Dispose();
			if (workspaceTrust != null)
				workspaceTrust.TrustChanged -= WorkspaceTrustChanged;
			Sdk.VisualStudioBuildTools.Changed -= BuildToolsChanged;
		}
	}
}
