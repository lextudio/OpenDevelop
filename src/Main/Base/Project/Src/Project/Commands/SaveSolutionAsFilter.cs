using System.IO;
using Microsoft.Win32;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	/// <summary>
	/// Visual Studio's "Save Solution As Filter": writes a .slnf naming the current solution and the
	/// projects that are loaded right now.
	/// </summary>
	public class SaveSolutionAsFilter : AbstractMenuCommand
	{
		public override void Run()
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
