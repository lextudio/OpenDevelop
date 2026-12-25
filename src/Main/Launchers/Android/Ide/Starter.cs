using System.IO;
using System.Reflection;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Launchers.Ide;
using ProGPU.Wpf.Interop;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Prepares the process for the IDE and starts it.</summary>
public static class Starter
{
	/// <param name="files">The application's folder on the device.</param>
	/// <param name="launcher">The assembly of the package.</param>
	/// <param name="openLink">Opens a web address in the browser.</param>
	/// <param name="systemPicker">OpenAvalon's file dialogs: Android's picker, which gives a copy of a single document.</param>
	public static Application Create(string files, Assembly launcher, Action<string> openLink, Func<PortableFileDialogRequest, PortableFileDialogResult?> systemPicker)
	{
		IdeStart.Log("starting");
		string ide = Path.Combine(files, "ide"), home = Path.Combine(files, "home");
		Directory.CreateDirectory(WorkerProtocol.SocketFolder(files));
		// Settings of a test run, such as OD_TEST_MODE: lines of name=value.
		string settings = Path.Combine(files, "env");
		foreach (string line in File.Exists(settings) ? File.ReadAllLines(settings) : [])
			if (line.Split('=', 2) is [var name, var value])
				Environment.SetEnvironmentVariable(name, value);
		Environment.SetEnvironmentVariable("HOME", home);
		if (Directory.Exists(Path.Combine(files, "dotnet"))) {
			Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.Combine(files, "dotnet"));
			Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(files, "dotnet", "packages"));
		}
		Environment.SetEnvironmentVariable("OD_BUILD_SOCKET", BuildHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_DESIGN_SOCKET", DesignHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_PROGRAM_SOCKET", ProgramHost.SocketPath(files));
		IdeStart.Prepare(ide, launcher);
		// Android gives no path to a folder outside the application, and of a solution only its file.
		var otherFiles = new FileDialogs.Outside(
			request => request.Kind == "PickFolder" ? null : "Files of other applications...",
			request => Task.FromResult(systemPicker(request)?.SelectedPaths.ToArray()));
		return IdeStart.Create(ide, Path.Combine(files, "config"), home, otherFiles, services => {
			var terminals = new TerminalStarter(Path.Combine(ide, "AddIns/Misc/Terminal"));
			services.AddService(typeof(ITerminalProcessStarter), terminals);
			services.AddService(typeof(IProgramProcessStarter), new ProgramStarter(terminals));
			services.AddService(typeof(ISystemOpener), new LinkOpener(openLink, "Android"));
		});
	}
}
