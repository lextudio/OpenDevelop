using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using OpenDevelop.Launchers.Ide;
using ProGPU.Wpf.Interop;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Prepares the process for the IDE and starts it.</summary>
public static class Starter
{
	/// <param name="files">The folder of the unpacked files. The user's are beside it.</param>
	/// <param name="launcher">The assembly of the package.</param>
	/// <param name="openLink">Opens a web address in the browser.</param>
	/// <param name="showIde">Puts the IDE in front of a program's screen, if there is one.</param>
	/// <param name="systemPicker">OpenAvalon's file dialogs: Android's picker, which gives a copy of a single document.</param>
	/// <param name="startWorker">Starts the process with this name for its socket, unless it runs.</param>
	/// <param name="convertSecret">Encrypts (true) or decrypts with a key that Android keeps.</param>
	public static Application Create(string files, Assembly launcher, Action<string> openLink, Func<PortableFileDialogRequest, PortableFileDialogResult?> systemPicker, Func<bool> showIde, Action showProgram, Action closeProgram, Action<string> startWorker, Func<byte[], bool, byte[]?> convertSecret)
	{
		IdeStart.Log("starting");
		string data = Path.GetDirectoryName(files)!, ide = Path.Combine(files, "ide"), home = Path.Combine(data, "home");
		Directory.CreateDirectory(WorkerProtocol.SocketFolder(files));
		foreach (string setting in TestSettings())
			if (setting.Split('=', 2) is [var name, var value])
				Environment.SetEnvironmentVariable(name, value);
		Environment.SetEnvironmentVariable("HOME", home);
		string dotnet = Path.Combine(files, "dotnet");
		if (Directory.Exists(dotnet)) {
			Environment.SetEnvironmentVariable("DOTNET_ROOT", dotnet);
			// What the user restores stays when a new version replaces the packed packages.
			Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(home, ".nuget", "packages"));
			Environment.SetEnvironmentVariable("NUGET_FALLBACK_PACKAGES", Path.Combine(dotnet, "packages"));
		}
		Environment.SetEnvironmentVariable("OD_BUILD_SOCKET", BuildHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_DESIGN_SOCKET", DesignHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_PROGRAM_SOCKET", ProgramHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_TEST_SOCKET", TestHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_BELL", WorkerBell.Listen(files, startWorker));
		IdeStart.Prepare(ide, launcher);
		Environment.SetEnvironmentVariable("OD_GIT_SOCKET", GitPrograms.Listen(files, Path.Combine(files, "git")));
		PackageSignatures.Prepare(files);
		DebugSession.Prepare(files);
		ProgramScreen.Prepare(showIde, showProgram, closeProgram);
		// Android gives no path to a folder outside the application, and of a solution only its file.
		var otherFiles = new FileDialogs.Outside(
			request => request.Kind == "PickFolder" ? null : "Files of other applications...",
			request => Task.FromResult(systemPicker(request)?.SelectedPaths.ToArray()));
		return IdeStart.Create(ide, Path.Combine(data, "config"), home, otherFiles, services => {
			var terminals = new TerminalStarter(Path.Combine(ide, "AddIns/Misc/Terminal"));
			services.AddService(typeof(ITerminalProcessStarter), terminals);
			services.AddService(typeof(IProgramProcessStarter), new ProgramStarter(terminals));
			services.AddService(typeof(ISecretStore), new SecretStore(Path.Combine(data, "config", "secrets"), convertSecret));
			services.AddService(typeof(ISystemOpener), new LinkOpener(openLink, "Android"));
		}, workbenchShown: () => {
			ShowProgramsInTerminal();
			ProgramScreen.Follow();
		});
	}

	/// <summary>There is no console window.</summary>
	static void ShowProgramsInTerminal()
	{
		const string setting = "Debugger.RunConsoleProgramsInTerminal";
		if (!SD.PropertyService.Contains(setting))
			SD.PropertyService.Set(setting, true);
	}

	/// <summary>Environment variables for a test run, such as OD_TEST_MODE=1, separated by spaces: a property that only `adb shell setprop` can set.</summary>
	static string[] TestSettings()
	{
		var value = new byte[92]; // PROP_VALUE_MAX
		int length = __system_property_get("debug.opendevelop.env", value);
		return Encoding.UTF8.GetString(value, 0, Math.Max(0, length)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
	}

	[DllImport("libc")]
	static extern int __system_property_get(string name, byte[] value);
}
