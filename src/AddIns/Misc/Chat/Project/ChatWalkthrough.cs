using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.Chat;

/// <summary>The walkthrough of Chat: a command line tool of the user's own, its sign-in and the first question.</summary>
public static class ChatWalkthrough
{
	[Contribution]
	public static Walkthrough SetUpChat { get; } = new("set-up-chat", "%Walkthrough.Chat.Title%", "%Walkthrough.Chat.Description%",
		new WalkthroughStep("install", "%Walkthrough.Chat.Install.Title%", "%Walkthrough.Chat.Install.Text%"),
		new WalkthroughStep("sign-in", "%Walkthrough.Chat.SignIn.Title%", "%Walkthrough.Chat.SignIn.Text%"),
		new WalkthroughStep("open", "%Walkthrough.Chat.Open.Title%", "%Walkthrough.Chat.Open.Text%") {
			Action = WalkthroughAction.Command<ShowChatCommand>("%Walkthrough.Chat.Open.Button%"),
		},
		new WalkthroughStep("ask", "%Walkthrough.Chat.Ask.Title%", "%Walkthrough.Chat.Ask.Text%"),
		new WalkthroughStep("complete", "%Walkthrough.Chat.Completion.Title%", "%Walkthrough.Chat.Completion.Text%")) { Order = 45, Group = WalkthroughGroup.ToolsAndExtensions };
}
