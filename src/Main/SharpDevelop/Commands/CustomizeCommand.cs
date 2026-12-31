using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands;

/// <summary>Tools > Customize: the menus and tool bars.</summary>
[Contribution]
sealed class CustomizeCommand : MainThreadCommand
{
	public override CommandConfiguration CommandConfiguration => new("${res:Dialog.Customize.Menu}") {
		Placements = [CommandPlacement.KnownPlacements.ToolsMenu.WithInsertPosition(insertAfter: "LastSeparator").WithPriority(70)],
		ItemId = "Customize",
	};

	protected override void Run(IClientContext context) => (SD.Workbench as WpfWorkbench)?.ShowCustomizeDialog();
}
