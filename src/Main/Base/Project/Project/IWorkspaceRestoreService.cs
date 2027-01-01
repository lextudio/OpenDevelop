// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>Restores the packages of the open solution's projects in the background.</summary>
	public interface IWorkspaceRestoreService
	{
		/// <summary>Queues a restore of the project; nothing happens in a workspace that is not trusted to build.</summary>
		void RestoreProject(IProject project);

		/// <summary>Restores projects that were just added to the open solution, silently, as opening the solution does.</summary>
		void RestoreAddedProjects(IReadOnlyCollection<IProject> projects);

		/// <summary>
		/// Completes when no restore is running or queued. A build in a process of its own, for another runtime identifier, waits
		/// for this: both write project.assets.json, and a restore that ends in between makes the build fail with NETSDK1047.
		/// </summary>
		Task WaitForRestoreAsync(CancellationToken cancellationToken);

		/// <summary>
		/// For code that starts a build or a publish: as <see cref="WaitForRestoreAsync"/>, but a restore that takes longer than five
		/// minutes is stopped, so that it does not hold up the build for ever. The build then restores by itself.
		/// </summary>
		Task WaitBeforeBuildAsync(CancellationToken cancellationToken);
	}
}
