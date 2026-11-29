using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	/// <summary>Queues a restore for the project whose context menu invoked it (the Projects pad's current project otherwise).</summary>
	internal sealed class RestoreProject : ProjectBrowserCommandBase
	{
		public override bool IsEnabled {
			get => (ResolveOwnerProject() ?? ProjectService.CurrentProject) != null && WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild);
			set { }
		}

		public override void Run()
		{
			var project = ResolveOwnerProject() ?? ProjectService.CurrentProject;
			if (project != null)
				SD.GetService<BackgroundWorkspaceRestoreService>()?.RestoreProject(project);
		}
	}
}
