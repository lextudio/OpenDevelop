using System.ComponentModel.Design;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Threading;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using ICSharpCode.SharpDevelop.Startup;

namespace OpenDevelop.Launchers.Ide;

/// <summary>Starts the IDE on a tablet through <see cref="HostedStartup"/>, with its language services in this process.</summary>
public static class IdeStart
{
	static readonly Stopwatch clock = Stopwatch.StartNew();
	// The console of the start: a build in this process puts its own output in its place.
	static readonly TextWriter console = Console.Out;
	static LastSession? session;

	/// <summary>Gets the lines of the launcher too, where the console is not kept.</summary>
	internal static TextWriter? LogFile { get; set; }

	internal static void Log(string text)
	{
		string line = $"[launcher] {clock.ElapsedMilliseconds} ms: {text}";
		console.WriteLine(line);
		LogFile?.WriteLine(line);
	}

	/// <summary>Loads the IDE's program, whose types may be touched only afterwards. The environment has to be complete before.</summary>
	/// <param name="launcher">The assembly of the package.</param>
	internal static void Prepare(string ide, Assembly launcher)
	{
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled: " + e.ExceptionObject);
		AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", ide + "/");
		var program = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(ide, "OpenDevelop.dll"));
		// With the launcher as the entry assembly, of which Android has none, the IDE's module initializers leave the platform alone.
		Assembly.SetEntryAssembly(launcher);
		RuntimeHelpers.RunModuleConstructor(program.ManifestModule.ModuleHandle);
		// Resource addresses like "/Resources/x.png" mean the entry assembly.
		Assembly.SetEntryAssembly(program);
	}

	/// <param name="home">The folder of the user's files, which the file dialogs show.</param>
	/// <param name="otherFiles">The way to files outside of it.</param>
	/// <param name="coreStarted">Called when the add-ins are loaded and no window is there yet.</param>
	/// <param name="workbenchShown">Called when the window is there.</param>
	/// <param name="allowUserAddIns">Whether add-ins from the settings folder are loaded.</param>
	[MethodImpl(MethodImplOptions.NoInlining)] // For the types of the IDE's program, see Prepare.
	internal static Application Create(string ide, string config, string home, FileDialogs.Outside? otherFiles, Action<IServiceContainer> registerServices, Action? coreStarted = null, Action? workbenchShown = null, bool allowUserAddIns = true)
	{
		Directory.CreateDirectory(home);
		FileDialogs.Register(home, home, otherFiles);
		DesignerHostProcessClient.DefaultStarter = new HostStarter(ide, Log);
		XamlLanguageServers.StartInProcess = XamlServer.Start;
		// It is there only if the system ended the IDE, or an error did.
		session = new LastSession(Path.Combine(config, "session"), home, SessionPart.All);
		var start = HostedStartup.Create(new HostedStartupOptions {
			ApplicationRootPath = ide,
			ConfigDirectory = config,
			AllowUserAddIns = allowUserAddIns,
			InitialFiles = session.InitialFiles,
			RegisterServices = registerServices,
		});
		// In steps, each in a turn of its own, so that the system's events (focus, touch) get theirs in between: without an answer for
		// five seconds Android calls the application "not responding".
		start.Application.Startup += (_, _) => Later(() => {
			start.StartCore();
			coreStarted?.Invoke();
			Log("core started");
			Later(() => {
				start.ShowWorkbench();
				session.Start();
				workbenchShown?.Invoke();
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

	/// <summary>Whether the start has brought back the solution and the files of the last session.</summary>
	public static bool IsLastSessionOpen => session?.IsBack != false;

	/// <summary>The application leaves the screen.</summary>
	public static void SaveState()
	{
		if (Application.Current != null && SD.Workbench != null)
			SD.ShutdownService.SaveState();
		session?.Save();
	}
}
