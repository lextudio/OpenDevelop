using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using ICSharpCode.SharpDevelop.Project.Sdk;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using OpenDevelop.Launchers.Browser;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>Prepares the process for the IDE and starts it.</summary>
public static class Starter
{
	// As it is at the start, see SeparateLog.
	static readonly TextWriter console = Console.Out;

	/// <summary>/private/var for /var, as the compiler writes it into the symbols. The debugger compares paths.</summary>
	static string GetRealPath(string folder)
	{
		string before = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(folder);
		string path = Directory.GetCurrentDirectory();
		Directory.SetCurrentDirectory(before);
		return path;
	}

	/// <param name="bundle">The application's bundle.</param>
	/// <param name="data">The folder with Documents and Library.</param>
	/// <param name="launcher">The assembly of the application.</param>
	/// <param name="openLink">Opens a web address in the browser.</param>
	/// <param name="pickFolder">Shows the picker of the Files app.</param>
	/// <param name="isPicked">Whether a path is in a picked folder.</param>
	/// <param name="movedFolders">The old and the new paths of picked folders that were moved since the last run.</param>
	/// <param name="shown">Called when the window of the IDE is there and does not change any more.</param>
	public static Application Create(string bundle, string data, Assembly launcher, Action<string> openLink, Func<string?> pickFolder, Func<string, bool> isPicked, (string Old, string New)[] movedFolders, Action shown)
	{
		data = GetRealPath(data);
		string ide = Path.Combine(bundle, "ide"), dotnet = Path.Combine(bundle, "dotnet"), home = Path.Combine(data, "Documents"), config = Path.Combine(data, "Library", "OpenDevelop");
		IdeStart.LogFile = OpenLog(Path.Combine(home, "Logs"));
		IdeStart.Log($"starting {typeof(SD).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} on iPadOS {Environment.OSVersion.Version}");
		MemoryUse.Watch();
		bool hasSdk = Directory.Exists(dotnet);
		Environment.SetEnvironmentVariable("HOME", home);
		// It would look for changes by another process with a file watcher, which .NET for iOS does not have.
		Environment.SetEnvironmentVariable("TEMPLATE_ENGINE_DISABLE_FILEWATCHER", "1");
		if (hasSdk) {
			Environment.SetEnvironmentVariable("DOTNET_ROOT", dotnet);
			// The XAML service looks for it, although nothing starts it.
			Environment.SetEnvironmentVariable("DOTNET_HOST_PATH", Path.Combine(dotnet, "dotnet"));
			XamlServer.RunDotnet = DotnetInProcess.Run;
			// The packed packages are in the bundle, where NuGet cannot write.
			Environment.SetEnvironmentVariable("NUGET_PACKAGES", Path.Combine(data, "Library", "nuget"));
			Environment.SetEnvironmentVariable("NUGET_FALLBACK_PACKAGES", Path.Combine(dotnet, "packages"));
			// MSBuild reads these once, and here the IDE uses it before the first build does. Its folder has to be the SDK's: the IDE's has no
			// NuGet.targets, and a restore would do nothing.
			Environment.SetEnvironmentVariable("MSBUILD_EXE_PATH", Path.Combine(Directory.GetDirectories(Path.Combine(dotnet, "sdk")).Single(), "MSBuild.dll"));
			Environment.SetEnvironmentVariable("MSBUILDSINGLELOADCONTEXT", "1");
		}
		IdeStart.Prepare(ide, launcher);
		if (hasSdk)
			Dotnet.InstallGit(); // Without the SDK there is no terminal, and nothing that would start it.
		ConnectInMemory();
		DebugSession.Prepare(ide);
		MovedFolders.Update(config, data, movedFolders);
		// A picked file would come without the folder that its project needs.
		var otherFiles = new FileDialogs.Outside(_ => "Folders of the Files app...", _ => Task.FromResult<string[]?>(pickFolder() is { } folder ? [folder] : null), isPicked);
		return IdeStart.Create(ide, config, home, otherFiles, services => {
			services.AddService(typeof(ISystemOpener), new LinkOpener(address => OpenLink(address, Path.Combine(bundle, "licenses", "THIRD-PARTY-NOTICES.md"), openLink), "the iPad"));
			services.AddService(typeof(IFileWatcherSource), new FileWatcherSource());
			if (hasSdk) {
				services.AddService(typeof(BundledDotNetSdk), new BundledDotNetSdk(dotnet));
				services.AddService(typeof(IProgramProcessStarter), new DotnetInProcess(dotnet, bundle));
				services.AddService(typeof(ITerminalProcessStarter), new TerminalStarter());
			}
		}, () => {
			SeparateLog();
			SetProjectsFolder(Path.Combine(home, "OpenDevelop Projects"));
			LeaveFrameworkAlone();
			// It needs its own code in the program from the start. The option for it is hidden.
			SD.PropertyService.Set("Debugger.HotReload.Enabled", false);
			ShowProgramsInTerminal();
		}, () => {
			WhenReady(shown);
			MemoryUse.Connect();
			DesignerNotice.Connect("on the iPad", alsoXaml: true);
		}, allowUserAddIns: false);
	}

	/// <summary>
	/// After its window is there, the IDE still arranges it, and opens the files of the last run. An idle priority would never get its turn, and
	/// layout never ends: the caret blinks.
	/// </summary>
	[MethodImpl(MethodImplOptions.NoInlining)] // See ConnectInMemory.
	static void WhenReady(Action action)
	{
		const int interval = 100, quietTicks = 6, longest = 15_000;
		var window = SD.Workbench.MainWindow;
		var clock = Stopwatch.StartNew();
		long lastTick = 0;
		int layouts = 0, quiet = 0;
		void OnLayout(object? sender, EventArgs e) => layouts++;
		window.LayoutUpdated += OnLayout;
		var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(interval) };
		timer.Tick += (_, _) => {
			long now = clock.ElapsedMilliseconds;
			quiet = layouts <= 1 && now - lastTick < 2 * interval && IdeStart.IsLastSessionOpen ? quiet + 1 : 0;
			layouts = 0;
			lastTick = now;
			if (quiet < quietTicks && now < longest && !ComponentDispatcher.IsThreadModal)
				return;
			timer.Stop();
			window.LayoutUpdated -= OnLayout;
			action();
			IdeStart.Log("ready");
		};
		timer.Start();
	}

	/// <summary>In a folder that the Files app shows, so that a user can send it: of this run, and of the one before, which may have ended with an error.</summary>
	static TextWriter? OpenLog(string folder)
	{
		string file = Path.Combine(folder, "OpenDevelop.log");
		try {
			Directory.CreateDirectory(folder);
			if (File.Exists(file))
				File.Move(file, Path.Combine(folder, "OpenDevelop (before).log"), overwrite: true);
			return TextWriter.Synchronized(new StreamWriter(file) { AutoFlush = true });
		} catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
			console.WriteLine("[launcher] no log file: " + e.Message);
			return null;
		}
	}

	/// <summary>The notices are part of the application.</summary>
	static void OpenLink(string address, string notices, Action<string> openInBrowser)
	{
		if (address.EndsWith("/THIRD-PARTY-NOTICES.md", StringComparison.Ordinal) && File.Exists(notices))
			SD.FileService.OpenFile(FileName.Create(notices));
		else {
			if (Uri.TryCreate(address, UriKind.Absolute, out var page) && page.IsLoopback)
				SD.MainThread.InvokeAsyncAndForget(() => SD.StatusBar.SetMessage("Keep Safari beside OpenDevelop, or iPadOS stops the web server", highlighted: true));
			openInBrowser(address);
		}
	}

	/// <summary>For new projects. The IDE would ask .NET for the documents, and get the path with the link; a stored path ends with an update of the application.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)] // See ConnectInMemory.
	static void SetProjectsFolder(string folder)
	{
		if (!Directory.Exists(ProjectAndSolutionOptions.DefaultProjectCreationPath) || ProjectAndSolutionOptions.DefaultProjectCreationPath.StartsWith("/var/", StringComparison.Ordinal))
			ProjectAndSolutionOptions.DefaultProjectCreationPath = folder;
	}

	/// <summary>An exception stops in the framework, and the debugger would wait minutes for its code: the decompiler is interpreted. The user can
	/// switch it on in the options.</summary>
	static void LeaveFrameworkAlone()
	{
		const string setting = "DecompileWhileDebugging";
		var decompiler = SD.PropertyService.NestedProperties("DecompilerOptions");
		if (!decompiler.Contains(setting))
			decompiler.Set(setting, false);
	}

	/// <summary>There is no console window.</summary>
	static void ShowProgramsInTerminal()
	{
		const string setting = "Debugger.RunConsoleProgramsInTerminal";
		if (!SD.PropertyService.Contains(setting))
			SD.PropertyService.Set(setting, true);
	}

	/// <summary>.NET for iOS has no named pipes.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)] // For the types of the IDE's program, see IdeStart.Prepare.
	static void ConnectInMemory() => InMemoryLanguageServers.Enabled = true;

	/// <summary>Sends the IDE's log to the console of the start. A build in this process takes the console's place, and a line of the IDE in its
	/// output would make a list of properties unreadable.</summary>
	static void SeparateLog()
	{
		foreach (var logger in LogManager.GetAllRepositories().OfType<Hierarchy>().SelectMany(hierarchy => hierarchy.GetCurrentLoggers().OfType<Logger>().Append(hierarchy.Root)))
			foreach (var appender in logger.Appenders.ToArray().OfType<AppenderSkeleton>().Where(appender => appender.GetType().Name.Contains("Console"))) {
				var separate = new TextWriterAppender { Writer = console, ImmediateFlush = true, Layout = appender.Layout };
				separate.ActivateOptions();
				logger.RemoveAppender(appender);
				logger.AddAppender(separate);
				if (IdeStart.LogFile is { } file) {
					var kept = new TextWriterAppender { Writer = file, ImmediateFlush = true, Layout = appender.Layout, Threshold = Level.Info };
					kept.ActivateOptions();
					logger.AddAppender(kept);
				}
			}
	}
}
