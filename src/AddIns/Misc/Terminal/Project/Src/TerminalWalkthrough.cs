#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.Terminal
{
	/// <summary>The walkthrough of the Terminal pad.</summary>
	public static class TerminalWalkthrough
	{
		[Contribution]
		public static Walkthrough UseTerminal { get; } = new("use-the-terminal", "${res:Walkthrough.Terminal.Title}", "${res:Walkthrough.Terminal.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.Terminal.Open.Title}", "${res:Walkthrough.Terminal.Open.Text}") {
				Action = WalkthroughAction.Command<ShowTerminalCommand>("${res:Walkthrough.Terminal.Open.Button}"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.Terminal.Run.Title}", "${res:Walkthrough.Terminal.Run.Text}"),
			new WalkthroughStep("second", "${res:Walkthrough.Terminal.Second.Title}", "${res:Walkthrough.Terminal.Second.Text}"),
			new WalkthroughStep("folder", "${res:Walkthrough.Terminal.Folder.Title}", "${res:Walkthrough.Terminal.Folder.Text}"),
			new WalkthroughStep("send", "${res:Walkthrough.Terminal.Send.Title}", "${res:Walkthrough.Terminal.Send.Text}")) {
				Order = 46, Group = WalkthroughGroup.ToolsAndExtensions,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
