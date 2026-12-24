using System.ComponentModel.Design;
using System.IO;
using System.Runtime.InteropServices.JavaScript;
using System.Windows;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.Sdk;
using ICSharpCode.SharpDevelop.Startup;
using OpenDevelop.Extensibility.Remoting;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Starts the IDE with the page's services. The page's own project calls it by name, as it is built without the IDE's assemblies.</summary>
public static partial class BrowserStartup
{
	/// <summary>Where the page unpacks its .NET SDK.</summary>
	const string SdkFolder = "/usr/local/share/dotnet";

	[JSImport("globalThis.shell.loadSdk")]
	private static partial Task LoadSdk();

	public static Application Create(string ide, string configuration, string[] files, Action<string> log)
	{
		PageEvents.Connect();
		FileDialogs.Register("/", Path.Combine(ide, "samples"), ComputerFolders.Button);
		HostedStartup startup = HostedStartup.Create(new() {
			ApplicationRootPath = ide,
			ConfigDirectory = configuration,
			InitialFiles = files,
			RegisterServices = Register,
		});
		startup.Application.Startup += (_, _) => {
			try {
				startup.StartCore();
				log("core started");
				startup.ShowWorkbench();
				FormsNotice.Connect();
				TestActions.ConnectIfWanted();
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
		services.AddService(typeof(IProgramProcessStarter), new ProgramStarter());
		services.AddService(typeof(ITerminalProcessStarter), new TerminalStarter());
		services.AddService(typeof(IExtensionProcessStarter), new ExtensionHosts());
		services.AddService(typeof(IFileWatcherSource), new FolderWatchers());
		services.AddService(typeof(ISystemOpener), new TabOpener());
		services.AddService(typeof(BundledDotNetSdk), new BundledDotNetSdk(SdkFolder, WaitForSdk));
		DesignerHostProcessClient.DefaultStarter = new HostStarters(new CSharpServiceStarter(), new DesignHostStarter());
		// A page has no console window, and its runtime cannot change a running program.
		SetDefault("Debugger.RunConsoleProgramsInTerminal", true);
		SetDefault("Debugger.HotReload.Enabled", false);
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
	static void SetDefault(string name, bool value)
	{
		if (!SD.PropertyService.Contains(name))
			SD.PropertyService.Set(name, value);
	}
}
