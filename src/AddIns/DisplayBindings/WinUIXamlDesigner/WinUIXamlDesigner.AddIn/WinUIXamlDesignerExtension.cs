using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.WinUIXamlDesigner.HotReload;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>
/// The visual designer for WinUI 3 and Uno Platform XAML, as an in-process OpenDevelop.Extensibility extension: its design
/// view is drawn on the shared design canvas (the ICSharpCode.DesignerCanvas extension's assembly), so the view, its
/// options page and its Hot Reload adapter are host contributions.
/// </summary>
[Contribution]
public sealed class WinUIXamlDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.WinUIXamlDesigner", new System.Version(1, 0), "LeXtudio", "WinUI and Uno XAML Designer",
			"Visual designer for WinUI 3 and Uno Platform XAML."),
		RequiresInProcessHosting = true,
	};

	/// <summary>The Design tab of a WinUI or Uno .xaml file.</summary>
	[Contribution]
	public static HostContribution Designer { get; } = HostContribution.DisplayBinding(typeof(WinUIXamlDesignerDisplayBinding), @"\.xaml$", secondary: true);

	/// <summary>The designer's runtime choice (Experimental Features).</summary>
	[Contribution]
	public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(WinUIXamlDesignerOptions),
		"${res:Dialog.Options.IDEOptions.ExperimentalFeatures.PanelName}", OptionsCategory.General);

	/// <summary>
	/// Runtime Hot Reload for Windows App SDK (WinUI 3) applications. The agent and its native TAPs are deployed beside the
	/// extension under HotReload/winui/.
	/// </summary>
	[Contribution]
	public static HostContribution HotReload { get; } = HostContribution.HotReloadAdapter(typeof(WinUIApplicationHotReloadAdapter));
}

/// <summary>
/// Registers the WinUI design hosts and DevFlow actions, and the XAML language servers. Running at startup also loads the
/// assembly, so DevFlow finds the <c>od.winui-designer.*</c> actions.
/// </summary>
[Contribution]
public sealed class WinUIXamlDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the WinUI and Uno XAML Designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterDevFlowActionsCommand().Run();
			new RegisterXamlLanguageServersCommand().Run();
		});
}
