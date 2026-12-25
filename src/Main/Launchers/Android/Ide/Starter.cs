using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using ICSharpCode.SharpDevelop.Startup;
using OpenDevelop.Launchers.Ide;
using ProGPU.Wpf.Interop;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>Prepares the process for the IDE and starts it through <see cref="HostedStartup"/>.</summary>
public static class Starter
{
	static LastSession? session;
	static readonly Stopwatch clock = Stopwatch.StartNew();

	internal static void Log(string text) => Console.WriteLine($"[launcher] {clock.ElapsedMilliseconds} ms: {text}");

	/// <param name="files">The application's folder on the device.</param>
	/// <param name="launcher">The assembly of the package.</param>
	/// <param name="openLink">Opens a web address in the browser.</param>
	/// <param name="systemPicker">OpenAvalon's file dialogs: Android's picker, which gives a copy of a single document.</param>
	public static Application Create(string files, Assembly launcher, Action<string> openLink, Func<PortableFileDialogRequest, PortableFileDialogResult?> systemPicker)
	{
		Log("starting");
		string ide = Path.Combine(files, "ide");
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled: " + e.ExceptionObject);
		Directory.CreateDirectory(WorkerProtocol.SocketFolder(files));
		// Settings of a test run, such as OD_TEST_MODE: lines of name=value.
		string settings = Path.Combine(files, "env");
		foreach (string line in File.Exists(settings) ? File.ReadAllLines(settings) : [])
			if (line.Split('=', 2) is [var name, var value])
				Environment.SetEnvironmentVariable(name, value);
		Environment.SetEnvironmentVariable("HOME", Path.Combine(files, "home"));
		if (Directory.Exists(Path.Combine(files, "dotnet"))) {
			Environment.SetEnvironmentVariable("DOTNET_ROOT", Path.Combine(files, "dotnet"));
			Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(files, "dotnet", "packages"));
		}
		Environment.SetEnvironmentVariable("OD_BUILD_SOCKET", BuildHost.SocketPath(files));
		Environment.SetEnvironmentVariable("OD_DESIGN_SOCKET", DesignHost.SocketPath(files));
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", ide + "/");

		var program = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(ide, "OpenDevelop.dll"));
		// A process on Android has no entry assembly. With the launcher as the one, the IDE's module initializers leave the platform alone.
		Assembly.SetEntryAssembly(launcher);
		RuntimeHelpers.RunModuleConstructor(program.ManifestModule.ModuleHandle);
		// Resource addresses like "/Resources/x.png" mean the entry assembly.
		Assembly.SetEntryAssembly(program);
		return CreateApplication(files, ide, openLink, systemPicker);
	}

	// A method of its own: the types of OpenDevelop.dll may be touched only after the lines above.
	[MethodImpl(MethodImplOptions.NoInlining)]
	static Application CreateApplication(string files, string ide, Action<string> openLink, Func<PortableFileDialogRequest, PortableFileDialogResult?> systemPicker)
	{
		// Android gives no path to a folder outside the application, and of a solution only its file.
		string home = Path.Combine(files, "home");
		Directory.CreateDirectory(home);
		FileDialogs.Register(home, home, new(
			request => request.Kind == "PickFolder" ? null : "Files of other applications...",
			request => Task.FromResult(systemPicker(request)?.SelectedPaths.ToArray())));
		DesignerHostProcessClient.DefaultStarter = new HostStarter(ide, Log);
		XamlLanguageServers.StartInProcess = XamlServer.Start;
		// It is there only if Android ended the IDE, or an error did.
		session = new LastSession(Path.Combine(files, "config", "session"), home, SessionPart.All);
		var start = HostedStartup.Create(new HostedStartupOptions {
			ApplicationRootPath = ide,
			ConfigDirectory = Path.Combine(files, "config"),
			InitialFiles = session.InitialFiles,
			RegisterServices = services => {
				services.AddService(typeof(ITerminalProcessStarter), new TerminalStarter(Path.Combine(ide, "AddIns/Misc/Terminal")));
				services.AddService(typeof(ISystemOpener), new IntentOpener(openLink));
			},
		});
		// In steps, each in a turn of its own, so that Android's events (focus, touch) get theirs in between: without an answer for
		// five seconds it calls the application "not responding".
		start.Application.Startup += (_, _) => Later(() => {
			start.StartCore();
			Log("core started");
			Later(() => {
				start.ShowWorkbench();
				session.Start();
				Log("workbench shown");
			});
		});
		return start.Application;
	}

	static void Later(Action step)
	{
		var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
		timer.Tick += (_, _) => {
			timer.Stop();
			try {
				step();
			} catch (Exception ex) {
				Log("start failed: " + ex);
				throw;
			}
		};
		timer.Start();
	}

	/// <summary>The application leaves the screen.</summary>
	public static void SaveState()
	{
		if (Application.Current != null && SD.Workbench != null)
			SD.ShutdownService.SaveState();
		session?.Save();
	}
}
