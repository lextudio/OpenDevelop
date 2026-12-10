using System.IO;
using Microsoft.Win32;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	/// <summary>
	/// Visual Studio's "Save Solution As Filter": writes a .slnf naming the current solution and the
	/// projects that are loaded right now.
	/// </summary>
	[Contribution]
	public class SaveSolutionAsFilter : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.SaveSolutionFilter}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "ShowUnloadedProjects", insertAfter: "Separator2").WithPriority(1080)],
			ItemId = "SaveSolutionAsFilter",
		};

		protected override void Run(IClientContext context)
		{
			var solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return;
			var dialog = new SaveFileDialog {
				Title = ResourceService.GetString("ProjectComponent.ContextMenu.SaveSolutionFilter"),
				Filter = "Solution filter (*.slnf)|*.slnf|All files (*.*)|*.*",
				DefaultExt = ".slnf",
				FileName = solution.Name + ".slnf",
				InitialDirectory = solution.Directory.ToString(),
				OverwritePrompt = true
			};
			if (dialog.ShowDialog() == true) {
				solution.SaveSolutionFilter(FileName.Create(dialog.FileName));
			}
		}
	}
}
