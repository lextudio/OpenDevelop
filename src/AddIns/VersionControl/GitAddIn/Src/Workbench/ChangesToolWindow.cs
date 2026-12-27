#nullable enable
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;
using ICSharpCode.GitAddIn.Workbench.Views;

namespace ICSharpCode.GitAddIn.Workbench;

/// <summary>View &gt; Git Changes: stages and commits, beside the documents, whether or not the graph is open.</summary>
[Contribution]
public sealed class ChangesToolWindow : ToolWindow
{
    static OpenDevelopExtensibility? shell;

    public override ToolWindowConfiguration ToolWindowConfiguration => new("${res:AddIns.Git.Changes}") {
        Placement = ToolWindowPlacement.Right,
        Icon = "KnownMonikers.Commit",
    };

    public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
        => SD.MainThread.InvokeAsync(() => (RemoteUserControl)new WpfControlWrapper(ChangesView.Instance) { InitiallyFocusedControl = ChangesView.Instance.messageBox });

    internal static void Register(OpenDevelopExtensibility extensibility) => shell = extensibility;

    /// <param name="activate">Also give it the focus.</param>
    public static void Show(bool activate) => ShowAsync(activate).FireAndForget();

    internal static Task ShowAsync(bool activate) => shell == null ? Task.CompletedTask
        : shell.Shell().ShowToolWindowAsync(typeof(ChangesToolWindow).FullName!, activate, CancellationToken.None);
}
