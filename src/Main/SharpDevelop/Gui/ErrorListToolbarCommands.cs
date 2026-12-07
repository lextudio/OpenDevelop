using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Gui;

/// <summary>
/// Toolbar items for the Error List pad. Resolve <see cref="ErrorListViewModel"/> directly via MEF
/// (doc/technotes/ilspy.md "Docking and layout replacement" item 4, 2026-08-03) rather than through
/// <c>ErrorListPad.Instance</c> (a legacy singleton set only when that shim class actually gets
/// constructed, which no longer happens on the common MEF-first path) - same pattern already used
/// for <c>TaskListPadCommands.cs</c>.
/// </summary>
public class ShowErrorsToggleButton : AbstractCheckableMenuCommand
{
    public override bool IsChecked {
        get => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowErrors;
        set => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowErrors = value;
    }
}

public class ShowWarningsToggleButton : AbstractCheckableMenuCommand
{
    public override bool IsChecked {
        get => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowWarnings;
        set => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowWarnings = value;
    }
}

public class ShowMessagesToggleButton : AbstractCheckableMenuCommand
{
    public override bool IsChecked {
        get => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowMessages;
        set => OpenDevelopMefHost.ExportProvider.GetExportedValue<ErrorListViewModel>().ShowMessages = value;
    }
}

/// <summary>
/// The Error List's Open Help Link item: opens the selected task's <see cref="SDTask.HelpLink"/> (an extension
/// diagnostic's <c>DocumentDiagnostic.HelpLink</c>) in the system browser. The context menu's caller is the list.
/// </summary>
public sealed class OpenTaskHelpLinkCommand : SimpleCommand
{
    public override event System.EventHandler CanExecuteChanged {
        add => System.Windows.Input.CommandManager.RequerySuggested += value;
        remove => System.Windows.Input.CommandManager.RequerySuggested -= value;
    }

    internal static string HelpLinkOf(object parameter)
        => ((parameter as System.Windows.Controls.ListView)?.SelectedItem as SDTask)?.HelpLink;

    public override bool CanExecute(object parameter) => !string.IsNullOrEmpty(HelpLinkOf(parameter));

    public override void Execute(object parameter)
    {
        string link = HelpLinkOf(parameter);
        if (string.IsNullOrEmpty(link))
            return;
        try {
            Commands.LinkCommand.WebLauncher(link);
        } catch (System.Exception ex) {
            MessageService.ShowError("Can't open " + link + "\n" + ex.Message);
        }
    }
}
