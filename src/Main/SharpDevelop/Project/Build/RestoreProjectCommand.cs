using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	/// <summary>Queues a restore for the project whose context menu invoked it (the Projects pad's current project otherwise).</summary>
	[Contribution]
	internal sealed class RestoreProject : ProjectBrowserCommandBase
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectBrowser.ContextMenu.RestoreProject}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertBefore: "Add").WithPriority(1040)],
			ItemId = "RestoreProject",
			VisibleWhen = ShellExtension.ProjectHasProgram,
			EnabledWhen = ActivationConstraint.ClientContext(ShellContextKey.CanBuildWorkspace, "^true$"),
		};

		protected override void Run(ProjectBrowserNodeContext node)
		{
			var project = ResolveOwnerProject(node) ?? SD.ProjectService.CurrentProject;
			if (project != null)
				SD.GetService<BackgroundWorkspaceRestoreService>()?.RestoreProject(project);
		}
	}
}
