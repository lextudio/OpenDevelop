using System.Reflection;
using System.Windows;
using Android.Content;
using LibreWPF.Hosting;
using ProGPU.Wpf.Interop;

[assembly: Android.App.Application(Icon = "@mipmap/start_icon")]
[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]

namespace OpenDevelop.Launchers.Android;

/// <summary>What OpenAvalon's entry point creates as the application: it becomes the IDE's own one.</summary>
public sealed class IdeLauncher
{
	public static implicit operator Application(IdeLauncher _)
	{
		if (ProgramActivity.IsProgram)
			return ProgramActivity.CreateApplication();
		IdeFiles.ResolveFromIde();
		foreach (string library in new[] { "libghostty-vt.so", "libmuxer-pty.so" })
			IdeFiles.LinkToPackage("ide/AddIns/Misc/Terminal/" + library, library);
		foreach (var (name, program) in new[] {
			("git", "libgit.so"), ("git-upload-pack", "libgit.so"), ("git-receive-pack", "libgit.so"), ("git-upload-archive", "libgit.so"),
			("git-remote-http", "libgit-remote-http.so"), ("git-remote-https", "libgit-remote-http.so"),
			("git-sh-i18n--envsubst", "libgit-sh-i18n--envsubst.so"), ("git-credential-opendevelop", "libdotnet.so"),
		})
			IdeFiles.LinkToPackage("git/" + name, program);
		if (IdeFiles.HasSdk) {
			IdeFiles.LinkToPackage("dotnet/dotnet", "libdotnet.so");
			foreach (string library in new[] { "libmscordbi.so", "libmscordaccore.so" })
				IdeFiles.LinkToPackage("ide/AddIns/Debugger/" + library, library);
			WorkerService.Start(typeof(BuildService), again: true); // It keeps what MSBuild has loaded.
		}
		var application = IdeFiles.Method<Func<string, Assembly, Action<string>, Func<PortableFileDialogRequest, PortableFileDialogResult?>, Func<bool>, Action, Action, Action<string>, Func<byte[], bool, byte[]?>, Application>>("Android.Ide.Starter", "Create")(
			IdeFiles.Folder, typeof(IdeLauncher).Assembly, OpenLink, LibreWpfFileDialogs.ShowSystemPicker, Screens.ShowIde, Screens.ShowProgram, Screens.CloseProgram, StartWorker, Secrets.Convert);
		var saveState = IdeFiles.Method<Action>("Ide.IdeStart", "SaveState");
		// Android may end the process from now on without asking.
		AppLifecycle.EnteredBackground += (_, _) => saveState();
		LeaveWithBack();
		UncoverWithTheFirstWindow();
		return application;
	}

	/// <param name="name">Its socket's, which Ide/ knows.</param>
	static void StartWorker(string name) => WorkerService.Start(name switch {
		"design" => typeof(DesignerService),
		"program" => typeof(ProgramService),
		"tests" => typeof(TestService),
		_ => throw new ArgumentException(name)
	});

	/// <summary>Back in the main window leaves the IDE as it is and shows the screen before it. Android may end a process in the background, but
	/// the next start brings back what was open (Shared/LastSession.cs).</summary>
	static void LeaveWithBack()
	{
		EventManager.RegisterClassHandler(typeof(Window), PlatformNavigation.BackRequestedEvent, new RoutedEventHandler((sender, e) => {
			if (ReferenceEquals(sender, Application.Current?.MainWindow))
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
