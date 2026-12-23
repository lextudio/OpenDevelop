using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands;

[Contribution]
public class SaveAllFiles : MainThreadCommand
{
	public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.SaveAll}") {
		Placements = [
			CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "PrintSeparator", insertAfter: "SaveAs").WithPriority(90),
			CommandPlacement.KnownPlacements.StandardToolBar.WithInsertPosition(insertBefore: "Separator1").WithPriority(50),
		],
		ItemId = "SaveAll",
		Icon = "Icons.16x16.SaveAllIcon",
		TooltipText = "${res:XML.MainMenu.FileMenu.SaveAll.Description}",
		EnabledWhen = ActivationConstraint.ClientContext(ShellContextKey.AnyDocumentDirty, "^true$"),
		Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "S"),
	};

	public static void SaveAll()
	{
		PendingEdits.FinishBeforeSave(SD.Workbench.ViewContentCollection);
		foreach (IViewContent content in SD.Workbench.ViewContentCollection) {
			var customizedCommands = content.GetService<ICustomizedCommands>();
			if (customizedCommands != null && content.IsDirty) {
				customizedCommands.SaveCommand();
			}
		}
		foreach (OpenedFile file in SD.FileService.OpenedFiles) {
			if (file.IsDirty) {
				SaveFile.Save(file);
			}
		}
	}
	
	protected override void Run(IClientContext context)
	{
		Editor.Commands.DocumentFormatter.RunSave(SD.Workbench.WorkbenchWindowCollection.Select(window => window.ActiveViewContent).ToArray(), SaveAll);
	}
}
