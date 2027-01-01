using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Startup;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility.Remoting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts the IDE with the page's services. The page's own project calls it by name, as it is built without the IDE's assemblies.</summary>
public static partial class BrowserStartup
{
	/// <summary>Where the page unpacks its .NET SDK.</summary>
	const string SdkFolder = "/usr/local/share/dotnet";

	[JSImport("globalThis.shell.loadSdk")]
	private static partial Task LoadSdk();

	/// <returns>"all", "unsaved" or "nothing", see <see cref="SessionPart"/>.</returns>
	[JSImport("globalThis.shell.release.sessionToRestore")]
	private static partial string SessionToRestore();

	static LastSession? session;

	/// <summary>The page may close or start again.</summary>
	internal static void SaveState()
	{
		SD.GetService<IShutdownService>()?.SaveState();
		session?.Save();
	}

	public static Application Create(string ide, string configuration, string[] files, Action<string> log)
	{
		PageEvents.Connect();
		FileDialogs.Register("/", Path.Combine(ide, "samples"), ComputerFolders.Button);
		session = new LastSession(Path.Combine(configuration, "session"), "/home", SessionToRestore() switch {
			"all" => SessionPart.All,
			"unsaved" => SessionPart.WithUnsavedText,
			_ => SessionPart.Nothing,
		});
		HostedStartup startup = HostedStartup.Create(new() {
			ApplicationRootPath = ide,
			ConfigDirectory = configuration,
			AllowUserAddIns = false, // The storage that keeps the settings is open to every program that runs in the page.
			InitialFiles = files.Length > 0 ? files : session.InitialFiles,
			RegisterServices = Register,
		});
		startup.Application.Startup += (_, _) => {
			try {
				startup.StartCore();
				log("core started");
				startup.ShowWorkbench();
				DialogKeys.Connect();
				StillProgressBars.Connect();
				session.Start();
				TestActions.ConnectIfWanted();
				_ = OpenRepository.Start();
				log("workbench shown");
			} catch (Exception e) {
				log("start failed: " + e);
				throw;
			}
		};
		return startup.Application;
	}

	static void Register(IServiceContainer services)
	{
		Dotnet.InstallGit();
		services.AddService(typeof(IProgramProcessStarter), new ProgramStarter());
		services.AddService(typeof(ITerminalProcessStarter), new TerminalStarter());
		services.AddService(typeof(IExtensionProcessStarter), new ExtensionHosts());
		services.AddService(typeof(IFileWatcherSource), new FolderWatchers());
		services.AddService(typeof(ISystemOpener), new TabOpener());
		services.AddService(typeof(IFileDownload), new FileDownload());
		services.AddService(typeof(IGitHubSignIn), new PageSignIn());
		services.AddService(typeof(BundledDotNetSdk), new BundledDotNetSdk(SdkFolder, WaitForSdk));
		DesignerHostProcessClient.DefaultStarter = new HostStarters(new CSharpServiceStarter(),
			new DesignHostStarter("wpf", "WpfDesign.SurfaceHost.dll"), new DesignHostStarter("forms", "FormsDesigner.Host.dll"));
		// A page has no console window, and its runtime cannot change a running program.
		SetDefault("Debugger.RunConsoleProgramsInTerminal", true);
		SetDefault("Debugger.HotReload.Enabled", false);
		// Where clone.js puts them too.
		SetDefault("GitHub.CloneFolder", "/home/repos");
	}

	static async Task WaitForSdk(string? solutionOrProject)
	{
		try {
			await LoadSdk();
		} catch (JSException e) {
			throw new IOException(e.Message);
		}
		if (solutionOrProject != null)
			await ProjectSdks.Download(solutionOrProject);
	}

	/// <summary>Only until the user decides.</summary>
	static void SetDefault<T>(string name, T value)
	{
		if (!SD.PropertyService.Contains(name))
			SD.PropertyService.Set(name, value);
	}
}
