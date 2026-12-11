// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>Restores the packages of the open solution's projects in the background.</summary>
	public interface IWorkspaceRestoreService
	{
		/// <summary>Queues a restore of the project; nothing happens in a workspace that is not trusted to build.</summary>
		void RestoreProject(IProject project);
	}
}
