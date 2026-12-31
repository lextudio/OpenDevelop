// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;
using NuGet;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// Package changes of several projects as one operation: the projects are edited one after the other and restored together
	/// at the end. A project that fails does not stop the others; all that failed are named in one exception.
	/// </summary>
	static class PackageChangeBatch
	{
		// The changes of an operation run on one pool thread, and only theirs belong to the batch.
		[ThreadStatic]
		static List<MSBuildBasedProject>? changed;

		/// <summary>Inside a batch, leaves the restore of the project to its end. False outside of one.</summary>
		public static bool DefersRestoreOf(MSBuildBasedProject project)
		{
			if (changed == null)
				return false;
			if (!changed.Contains(project))
				changed.Add(project);
			return true;
		}

		public static void Run(IEnumerable<(string Project, Action Change)> changes, ILogger logger)
		{
			var failures = new List<(string Project, string Reason)>();
			var projects = changed = new List<MSBuildBasedProject>();
			try {
				foreach (var (project, change) in changes) {
					try {
						change();
					} catch (Exception ex) {
						failures.Add((project, ex.Message));
					}
				}
			} finally {
				changed = null;
			}
			if (projects.Count > 0)
				failures.AddRange(SdkStylePackageReferenceService.RestoreAll(projects, logger));
			if (failures.Count > 0) {
				throw new InvalidOperationException("Failed for " + string.Join(", ", failures.Select(failure => failure.Project).Distinct()) + ". "
					+ string.Join(" ", failures.Select(failure => failure.Project + ": " + failure.Reason)));
			}
		}
	}
}
