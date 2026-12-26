using System.Reflection;
using System.Windows;
using Foundation;
using LibreWPF.Hosting;
using UIKit;

namespace OpenDevelop.Launchers.iPad;

/// <summary>What OpenAvalon's entry point creates as the application: it becomes the IDE's own one.</summary>
public sealed class IdeLauncher
{
	public static implicit operator Application(IdeLauncher _)
	{
		IdeFiles.ResolveFromIde();
		var application = IdeFiles.Method<Func<string, string, Assembly, Action<string>, Func<string?>, Func<string, bool>, (string, string)[], Action, Application>>("iPad.Ide.Starter", "Create")(
			IdeFiles.Bundle, IdeFiles.Data, typeof(IdeLauncher).Assembly, OpenLink, LibreWpfFileDialogs.PickFolder, LibreWpfFileDialogs.IsPicked, LibreWpfFileDialogs.OpenPicked(), StartPicture.TakeAway);
		IdeFiles.Method<Action<Func<string, Action<string>, Action<bool>, Action>>>("iPad.Ide.ProgramWindows", "Connect")(ProgramWindow.Open);
		var saveState = IdeFiles.Method<Action>("Ide.IdeStart", "SaveState");
		// iPadOS may end the process from now on without asking.
		AppLifecycle.EnteredBackground += (_, _) => saveState();
		AppLifecycle.LeavingBackground += (_, _) => EndServing();
		return application;
	}

	static void OpenLink(string address)
	{
		if (NSUrl.FromString(address) is not { } url)
			throw new InvalidOperationException(address + " is not a web address");
		UIApplication.SharedApplication.BeginInvokeOnMainThread(() => {
			if (new Uri(address).IsLoopback)
				KeepServing();
			UIApplication.SharedApplication.OpenUrl(url, new UIApplicationOpenUrlOptions(), null);
		});
	}

	static nint serving = UIApplication.BackgroundTaskInvalid;

	/// <summary>The page comes from a program of the user, in this process. When Safari covers the IDE, iPadOS lets it go on for about half a
	/// minute: enough to load the page and to put the two side by side.</summary>
	static void KeepServing()
	{
		EndServing();
		serving = UIApplication.SharedApplication.BeginBackgroundTask("web server", EndServing);
	}

	static void EndServing()
	{
		if (serving == UIApplication.BackgroundTaskInvalid)
			return;
		UIApplication.SharedApplication.EndBackgroundTask(serving);
		serving = UIApplication.BackgroundTaskInvalid;
	}
}
