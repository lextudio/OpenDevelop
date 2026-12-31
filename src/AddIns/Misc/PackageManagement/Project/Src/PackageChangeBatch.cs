// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using ICSharpCode.SharpDevelop.Project;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	/// <summary>Package changes that failed. The message has everything, <see cref="Messages"/> a line for each cause.</summary>
	public sealed class PackageChangesFailedException : InvalidOperationException
	{
		public PackageChangesFailedException(IReadOnlyList<string> messages) : base(string.Join(" ", messages)) => Messages = messages;

		public IReadOnlyList<string> Messages { get; }
	}

	/// <summary>
	/// Package changes of several projects as one operation: the projects are edited one after the other and restored together
	/// at the end. A project that fails does not stop the others. As in Visual Studio, one whose restore failed goes back to
	/// what it was, unless packages were only removed from it.
	/// </summary>
	public static class PackageChangeBatch
	{
		// The changes of an operation run on one pool thread, and only theirs belong to the batch.
		[ThreadStatic]
		static PackageChangeSet? current;

		/// <summary>Whether a batch runs on this thread, which restores the projects at its end.</summary>
		public static bool IsRunning => current != null;

		/// <summary>Makes a change of a project, as a part of the batch when there is one.</summary>
		internal static void Make(MSBuildBasedProject project, Action refreshBrowser, string package, string? version, Action change)
		{
			if (current is { } changes)
				changes.Make(project, refreshBrowser, package, version, change);
			else
				change();
		}

		/// <summary>One change; inside a batch a part of it.</summary>
		public static void Run(string project, Action change, ILogger? logger)
		{
			if (IsRunning)
				change();
			else
				Run(new[] { (project, change) }, logger);
		}

		/// <exception cref="PackageChangesFailedException">A project failed.</exception>
		/// <exception cref="OperationCanceledException">The user cancelled it before all projects were restored. The message says what has changed.</exception>
		public static void Run(IEnumerable<(string Project, Action Change)> changes, ILogger? logger)
		{
			CancellationToken cancelled = PackageOperationProgress.Cancellation;
			var messages = new List<string>();
			var set = current = new PackageChangeSet();
			bool complete = true;
			try {
				foreach (var (project, change) in changes) {
					if (cancelled.IsCancellationRequested) {
						complete = false;
						break;
					}
					try {
						change();
					} catch (Exception ex) {
						messages.Add(PackageManagementText.Format("Result.ChangeFailed", "{0} could not be changed: {1}", project, ex.Message));
					}
				}
			} finally {
				current = null;
			}

			IReadOnlyList<MSBuildBasedProject> projects = set.Projects;
			var restore = new SdkStylePackageReferenceService.RestoreResult();
			if (complete && projects.Count > 0)
				restore = SdkStylePackageReferenceService.RestoreAll(projects, logger, cancelled);
			// From here on nothing can be cancelled: either all is done, or what is not goes back.
			bool isCancelled = PackageOperationGate.EndCancellation(cancelled) && (!complete || restore.Failures.Count > 0);
			var notRestored = isCancelled && !complete ? projects : restore.Failures.Select(failure => failure.Project).ToList();
			PackageChangeSet.Result back = set.SetBack(notRestored, all: isCancelled);
			var named = new HashSet<MSBuildBasedProject>();
			if (isCancelled) {
				messages.Insert(0, PackageManagementText.Get("Result.Cancelled", "Cancelled."));
				var changed = projects.Except(notRestored).Except(back.Projects).ToList();
				if (changed.Count > 0)
					messages.Insert(1, PackageManagementText.Format("Result.Changed", "Changed: {0}.", Names(changed)));
			} else {
				foreach (var failures in restore.Failures.GroupBy(failure => failure.Reason)) {
					var failed = failures.Select(failure => failure.Project).ToList();
					string message = PackageManagementText.Format("Result.RestoreFailed", "Restore failed for {0}: {1}.", Names(failed), failures.Key.TrimEnd('.', ' '));
					var returned = failed.Intersect(back.Projects).ToList();
					if (returned.Count > 0)
						message += " " + DescribeSetBack(set, returned);
					named.UnionWith(returned);
					messages.Add(message);
				}
			}
			var others = back.Projects.Except(named).ToList();
			if (others.Count > 0)
				messages.Add(DescribeSetBack(set, others));
			if (others.Count > 0 && !isCancelled && back.Versions.Count > 0)
				messages.Add(PackageManagementText.Format("Result.CentralSetBack", "The central version was set back for all projects: {0}.", string.Join(", ", back.Versions)));
			if (back.Left.Count > 0)
				messages.Add(PackageManagementText.Format("Result.NotSetBack", "Not set back, because the file has other changes or cannot be written: {0}.", string.Join(", ", back.Left)));

			// The restore has written what it found, or did not find, beside the project: that has to fit the old content again.
			if (restore.Started && back.Projects.Count > 0) {
				var still = SdkStylePackageReferenceService.RestoreAll(back.Projects, logger, CancellationToken.None).Failures;
				if (still.Count > 0)
					messages.Add(PackageManagementText.Format("Result.NotRestored", "The packages are not restored yet: {0}.", Names(still.Select(failure => failure.Project))));
			}
			if (isCancelled) {
				string text = string.Join(" ", messages);
				logger?.Log(MessageLevel.Info, "{0}", text);
				throw new OperationCanceledException(text);
			}
			if (messages.Count > 0)
				throw new PackageChangesFailedException(messages);
		}

		static string Names(IEnumerable<MSBuildBasedProject> projects) => string.Join(", ", projects.Select(project => project.Name));

		static string DescribeSetBack(PackageChangeSet set, IReadOnlyList<MSBuildBasedProject> projects)
		{
			return projects.Count == 1 && set.VersionOf(projects[0]) is { } version
				? PackageManagementText.Format("Result.SetBackTo", "{0} was set back to {1}.", projects[0].Name, version)
				: PackageManagementText.Format("Result.SetBack", "Set back: {0}.", Names(projects));
		}
	}
}
