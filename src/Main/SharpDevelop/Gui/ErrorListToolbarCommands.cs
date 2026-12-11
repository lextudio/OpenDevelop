using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Toolbar items for the Error List pad. Resolve <see cref="ErrorListViewModel"/> directly via MEF
/// (doc/technotes/ilspy.md "Docking and layout replacement" item 4, 2026-08-03) rather than through
/// <c>ErrorListPad.Instance</c> (a legacy singleton set only when that shim class actually gets
/// constructed, which no longer happens on the common MEF-first path) - same pattern already used
/// for <c>TaskListPadCommands.cs</c>.
/// </summary>
[Contribution]
public class ShowErrorsToggleButton : MainThreadToggleCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.ErrorList.ErrorButton.Label}") {
        Placements = [ShellPlacements.ErrorListToolbar.WithInsertPosition(insertBefore: "ErrorsSeparator").WithPriority(10)],
        ItemId = "Errors",
        Icon = "Icons.16x16.Error",
        IconSettings = IconSettings.IconAndText,
        TooltipText = "${res:MainWindow.Windows.ErrorList.ErrorButton.ToolTip}",
    };

    public override bool GetIsChecked(object owner) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowErrors;

    protected override void SetIsChecked(object owner, bool value) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowErrors = value;
}

[Contribution]
public class ShowWarningsToggleButton : MainThreadToggleCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.ErrorList.WarningButton.Label}") {
        Placements = [ShellPlacements.ErrorListToolbar.WithInsertPosition(insertBefore: "WarningsSeparator", insertAfter: "ErrorsSeparator").WithPriority(30)],
        ItemId = "Warnings",
        Icon = "Icons.16x16.Warning",
        IconSettings = IconSettings.IconAndText,
        TooltipText = "${res:MainWindow.Windows.ErrorList.WarningButton.ToolTip}",
    };

    public override bool GetIsChecked(object owner) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowWarnings;

    protected override void SetIsChecked(object owner, bool value) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowWarnings = value;
}

[Contribution]
public class ShowMessagesToggleButton : MainThreadToggleCommand
{
    public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.ErrorList.MessageButton.Label}") {
        Placements = [ShellPlacements.ErrorListToolbar.WithInsertPosition(insertAfter: "WarningsSeparator").WithPriority(50)],
        ItemId = "Messages",
        Icon = "Icons.16x16.Information",
        IconSettings = IconSettings.IconAndText,
        TooltipText = "${res:MainWindow.Windows.ErrorList.MessageButton.ToolTip}",
    };

    public override bool GetIsChecked(object owner) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowMessages;

    protected override void SetIsChecked(object owner, bool value) => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowMessages = value;
}

/// <summary>
/// The Error List's Open Help Link item: opens the selected task's <see cref="SDTask.HelpLink"/> (an extension
/// diagnostic's <c>DocumentDiagnostic.HelpLink</c>) in the system browser. The context menu's caller is the list.
/// </summary>
[Contribution]
public sealed class OpenTaskHelpLinkCommand : MainThreadCommand
{
    public override CommandConfiguration CommandConfiguration => new("Open Help Link") {
        Placements = [ShellPlacements.ErrorListTaskContextMenu.WithInsertPosition(insertAfter: "Copy").WithPriority(20)],
        ItemId = "OpenHelpLink",
        EnabledWhen = ActivationConstraint.ClientContext(ShellContextKey.TaskHelpLink, "."),
    };

    protected override void Run(IClientContext context)
    {
        string link = ShellContextKey.GetValue(ShellContextKey.TaskHelpLink.Name, SDExtensibilityHost.CallerOf(context));
        if (string.IsNullOrEmpty(link))
            return;
        try {
            Commands.LinkCommand.WebLauncher(link);
        } catch (System.Exception ex) {
            SD.MessageService.ShowError("Can't open " + link + "\n" + ex.Message);
        }
    }
}
