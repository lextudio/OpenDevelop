using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.ViewModels;
using OpenDevelop.Chat.Providers;
using OpenDevelop.Chat.Sessions;

namespace OpenDevelop.Chat;

public sealed class RegisterChatServicesCommand : AbstractCommand
{
	public override void Run()
	{
		var registry = new ChatProviderRegistry();
		registry.Register(new OpenCodeSessionProvider());
		registry.Register(new CodexSessionProvider());
		registry.Register(new ClaudeCodeSessionProvider());
		SD.Services.AddService(typeof(IChatProviderRegistry), registry);
		PadToolPaneProvider.Register(typeof(ChatPad).FullName!, () => new ChatPadToolPaneModel());
	}
}

public sealed class ShowChatCommand : AbstractMenuCommand
{
	public override void Run()
	{
		SD.Workbench.GetPad(typeof(ChatPad))?.BringPadToFront();
		ChatPad.SharedInstance?.Focus();
	}
}
