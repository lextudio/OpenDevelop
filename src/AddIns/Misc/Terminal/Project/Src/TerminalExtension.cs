using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// The integrated terminal, written against OpenDevelop.Extensibility. It runs in the IDE's process: its pad hosts a
	/// native terminal surface, so the pad, its toolbar controls and its options page are host contributions.
	/// </summary>
	[Contribution]
	public sealed class TerminalExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.Terminal", new Version(1, 0), "LeXtudio", "Terminal", "Integrated terminal pad"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The Terminal pad's toolbar, which <see cref="TerminalPaneModel"/> builds.</summary>
		public static CommandPlacement ToolBar { get; } = CommandPlacement.PadToolBar("TerminalPad");

		/// <summary>
		/// Not category "Main": View &gt; (pad list) would then list "Terminal" a second time next to View &gt; Terminal
		/// (<see cref="ShowTerminalCommand"/>, which also carries the shortcut and focuses the terminal).
		/// </summary>
		[Contribution]
		public static HostContribution Pad { get; } = HostContribution.Pad(typeof(TerminalPad), "${res:Terminal.View.Show}",
			ToolWindowPlacement.Bottom, icon: "Icons.16x16.Console", category: "Terminal", hidden: true);

		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(TerminalOptions), "${res:Terminal.Options.Title}", OptionsCategory.General);

		/// <summary>The list of terminals, first on the toolbar.</summary>
		[Contribution]
		public static HostContribution Sessions { get; } = HostContribution.ToolBarControl(typeof(TerminalSessionComboBox), ToolBar,
			insertBefore: typeof(NewTerminalCommand).FullName);

		/// <summary>The shell menu, right after New Terminal.</summary>
		[Contribution]
		public static HostContribution NewShell { get; } = HostContribution.ToolBarControl(typeof(TerminalNewShellButton), ToolBar,
			insertAfter: typeof(NewTerminalCommand).FullName, insertBefore: typeof(SplitTerminalCommand).FullName);
	}

	/// <summary>
	/// Registers the terminal host the shell opens terminals through, and the terminal's own shortcuts for the Keyboard page
	/// of the Options dialog. Loading the assembly also lets DevFlow find the <c>od.terminal.*</c> actions.
	/// </summary>
	[Contribution]
	public sealed class TerminalStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load the Terminal") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				new RegisterTerminalServicesCommand().Run();
				new RegisterTerminalKeyCommandsCommand().Run();
			});
	}
}
