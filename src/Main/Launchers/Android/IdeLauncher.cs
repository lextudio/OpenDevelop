using System.Reflection;
using System.Windows;
using Android.Content;
using LibreWPF.Hosting;

[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]

namespace OpenDevelop.Launchers.Android;

/// <summary>What OpenAvalon's entry point creates as the application: it becomes the IDE's own one.</summary>
public sealed class IdeLauncher
{
	public static implicit operator Application(IdeLauncher _)
	{
		IdeFiles.ResolveFromIde();
		if (IdeFiles.HasSdk) {
			BuildService.Start(global::Android.App.Application.Context);
			DesignerService.Start(global::Android.App.Application.Context);
		}
		var application = IdeFiles.Method<Func<string, Assembly, Action<string>, Application>>("Starter", "Create")(IdeFiles.Folder, typeof(IdeLauncher).Assembly, OpenLink);
		var saveState = IdeFiles.Method<Action>("Starter", "SaveState");
		// Android may end the process from now on without asking.
		AppLifecycle.EnteredBackground += (_, _) => saveState();
		LeaveWithBack(IdeFiles.Method<Func<bool>>("Starter", "HasUnsavedChanges"));
		UncoverWithTheFirstWindow();
		return application;
	}

	/// <summary>Back in the main window leaves the IDE as it is and shows the screen before it. With unsaved changes it closes the window, which
	/// asks to save them: Android may end a process in the background.</summary>
	static void LeaveWithBack(Func<bool> hasUnsavedChanges)
	{
		EventManager.RegisterClassHandler(typeof(Window), PlatformNavigation.BackRequestedEvent, new RoutedEventHandler((sender, e) => {
			if (ReferenceEquals(sender, Application.Current?.MainWindow) && !hasUnsavedChanges())
				e.Handled = LibreWpfActivity.Current?.MoveTaskToBack(true) == true;
		}));
	}

	static void UncoverWithTheFirstWindow()
	{
		bool seen = false;
		// The first event of a window that a class handler gets for certain.
		EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => {
			if (seen)
				return;
			seen = true;
			((Window)sender).ContentRendered += (_, _) => LibreWpfActivity.Uncover();
		}));
	}

	static void OpenLink(string address)
	{
		var intent = new Intent(Intent.ActionView, global::Android.Net.Uri.Parse(address));
		intent.AddFlags(ActivityFlags.NewTask);
		try {
			global::Android.App.Application.Context.StartActivity(intent);
		} catch (ActivityNotFoundException ex) {
			throw new InvalidOperationException("No application on this device opens " + address, ex);
		}
	}
}
