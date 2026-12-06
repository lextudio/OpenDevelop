using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.WpfDesign.AddIn.Commands;
using ICSharpCode.WpfDesign.AddIn.HotReload;
using ICSharpCode.WpfDesign.AddIn.Options;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.WpfDesign.AddIn
{
	/// <summary>
	/// The WPF designer, as an in-process OpenDevelop.Extensibility extension: its design view is drawn on the shared design
	/// canvas (the ICSharpCode.DesignerCanvas extension's assembly), so the view, the thumbnail pad, the editor options page
	/// and the WPF Hot Reload adapter are host contributions.
	/// </summary>
	[Contribution]
	public sealed class WpfDesignExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.WpfDesigner", new System.Version(1, 0), "Daniel Grunwald", "WPF Designer AddIn", "WPF Designer"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The Design tab of a WPF .xaml file.</summary>
		[Contribution]
		public static HostContribution Designer { get; } = HostContribution.DisplayBinding(typeof(WpfSecondaryDisplayBinding), @"\.xaml$", secondary: true);

		[Contribution]
		public static HostContribution ThumbnailView { get; } = HostContribution.Pad(typeof(ThumbnailViewPad), "${res:ICSharpCode.WpfDesign.AddIn.ThumbnailViewPad}",
			ToolWindowPlacement.Right, icon: "PadIcons.Toolbar", hidden: true);

		[Contribution]
		public static HostContribution EditorOptions { get; } = HostContribution.OptionsPanel(typeof(WpfEditorOptionPanel),
			"${res:ICSharpCode.WpfDesign.AddIn.Options.Title}", OptionsCategory.TextEditor);

		/// <summary>
		/// Runtime Hot Reload for WPF applications (LibreWPF and Microsoft WPF). The agents it injects are deployed beside the
		/// extension under HotReload/&lt;runtime&gt;/.
		/// </summary>
		[Contribution]
		public static HostContribution HotReload { get; } = HostContribution.HotReloadAdapter(typeof(WpfApplicationHotReloadAdapter));
	}

	/// <summary>
	/// Registers the XAML language servers and the status bar's XAML source generator indicator. Running at startup also
	/// loads the assembly, so DevFlow finds the <c>od.wpf-designer.*</c> actions.
	/// </summary>
	[Contribution]
	public sealed class WpfDesignStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load the WPF Designer") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				new RegisterXamlLanguageServersCommand().Run();
				new XsgStatusBarIndicator().Run();
			});
	}

	/// <summary>The XAML editor's context menu: open the C# the XAML source generator wrote for the file, read-only.</summary>
	[Contribution]
	public sealed class ViewGeneratedCodeFromEditorCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("View Generated Code") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.xaml$"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new ViewGeneratedCode().Run());
	}
}
