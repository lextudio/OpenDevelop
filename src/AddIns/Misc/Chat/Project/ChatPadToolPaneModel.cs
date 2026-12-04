using ICSharpCode.ILSpy.ViewModels;

namespace OpenDevelop.Chat;

public sealed class ChatPadToolPaneModel : ToolPaneModel
{
	public ChatPadToolPaneModel()
	{
		Title = "Chat";
		ContentId = "ChatPad";
		IsVisible = false;
		IsCloseable = true;
		LegacyPadClass = typeof(ChatPad).FullName!;
		PreferredDockSide = ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Right;
		PreferredDockSize = 380;
		Pad = ChatPad.SharedInstance ?? new ChatPad();
		Content = Pad.Control;
	}

	public ChatPad Pad { get; }
}
