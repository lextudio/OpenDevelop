// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Startup;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Logging;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Sda;

namespace ICSharpCode.SharpDevelop.Startup
{
	/// <summary>
	/// This Class is the Core main class, it starts the program.
	/// </summary>
	static class SharpDevelopMain
	{
		static string[] commandLineArgs = null;
		
		public static string[] CommandLineArgs {
			get {
				return commandLineArgs;
			}
		}
		
		static bool UseExceptionBox {
			get {
				#if DEBUG
				if (Debugger.IsAttached) return false;
				#endif
				foreach(string arg in commandLineArgs) {
					if (arg.Contains("noExceptionBox")) return false;
				}
				return true;
			}
		}
		
		/// <summary>
		/// Starts the core of SharpDevelop.
		/// </summary>
		[STAThread()]
		public static void Main(string[] args)
		{
			mainEnteredTimestamp = Stopwatch.GetTimestamp();
#if LIBREWPF_CUSTOM_EXTENSIONS
			// Set the Linux default before the first compositor, including the splash screen.
			if (OperatingSystem.IsLinux()) {
				const string nativeText = System.Windows.Media.ProGPU.ProGpuWpfTextRendering.NativeGlyphRasterizationSwitchName;
				if (!AppContext.TryGetSwitch(nativeText, out _))
					AppContext.SetSwitch(nativeText, true);
			}
#endif
			try {
				mainEnteredSinceProcessStart = (long)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
			} catch { }
			commandLineArgs = args; // Needed by UseExceptionBox
			
			// Do not use LoggingService here (see comment in Run(string[]))
			if (UseExceptionBox) {
				try {
					Run();
				} catch (Exception ex) {
					try {
						HandleMainException(ex);
					} catch (Exception loadError) {
						// HandleMainException can throw error when log4net is not found
						System.Windows.MessageBox.Show(loadError.ToString(), "Critical error (Logging service defect?)");
					}
				}
			} else {
				Run();
			}
		}

		static void HandleMainException(Exception ex)
		{
			LoggingService.Fatal(ex);
			ExceptionBox.ShowErrorBox(ex, "Unhandled exception terminated " + ShellProduct.DisplayName);
		}
		
		static void Run()
		{
			// DO NOT USE LoggingService HERE!
			// LoggingService requires ICSharpCode.Core.dll and log4net.dll
			// When a method containing a call to LoggingService is JITted, the
			// libraries are loaded.
			// We want to show the SplashScreen while those libraries are loading, so
			// don't call LoggingService.
			
			SplashScreenForm.SetCommandLineArgs(commandLineArgs);

			if (!CheckEnvironment())
				return;

			// The splash (SplashScreenForm, the WPF rewrite of the old WinForms one) is shown by
			// RunApplication, which also decides - via SplashScreenForm.IsLogoSuppressed() - whether
			// to use the splash-first startup path at all.
			RunApplication();
		}

		static bool CheckEnvironment()
		{
			// Safety check: our setup already checks that .NET 4 is installed, but we manually check the .NET version in case SharpDevelop is
			// used on another machine than it was installed on (e.g. "SharpDevelop on USB stick")
			if (!DotnetDetection.IsDotnet45Installed()) {
				System.Windows.MessageBox.Show("This version of SharpDevelop requires .NET 4.5. You are using: " + Environment.Version, "SharpDevelop");
				return false;
			}
			// Work around a WPF issue when %WINDIR% is set to an incorrect path
			string windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows, Environment.SpecialFolderOption.DoNotVerify);
			if (Environment.GetEnvironmentVariable("WINDIR") != windir) {
				Environment.SetEnvironmentVariable("WINDIR", windir);
			}
			// No MSBuild server for any dotnet process the IDE starts, directly or through an add-in
			// (builds, restores, scaffolding, test hosts, ...): issue #38. The server (/nodemode:8) is built
			// to outlive its client and keeps its caches, so one started from the IDE outlived the IDE too
			// (4 GB after dotnet/aspire). Set for the whole process because those launches are spread over
			// many add-ins; every child inherits it. It only affects the dotnet CLI; reusable worker nodes,
			// which exit on their own once idle, are untouched.
			Environment.SetEnvironmentVariable("DOTNET_CLI_USE_MSBUILD_SERVER", "0");
			return true;
		}

		/// <summary>What <see cref="HostedStartup"/> needs of the desktop's start: no command line, the same process environment.</summary>
		internal static void PrepareHosted()
		{
			commandLineArgs = Array.Empty<string>();
			SplashScreenForm.SetCommandLineArgs(commandLineArgs);
			CheckEnvironment();
		}
		
		static long mainEnteredTimestamp;
		static long mainEnteredSinceProcessStart = -1;

		static void RunApplication()
		{
			// The output encoding differs based on whether SharpDevelop is a console app (debug mode)
			// or Windows app (release mode). Because this flag also affects the default encoding
			// when reading from other processes' standard output, we explicitly set the encoding to get
			// consistent behaviour in debug and release builds of SharpDevelop.
			
			#if DEBUG
			// Console apps use the system's OEM codepage, windows apps the ANSI codepage.
			// We'll always use the Windows (ANSI) codepage.
			try {
				Console.OutputEncoding = System.Text.Encoding.Default;
			} catch (IOException) {
				// can happen if SharpDevelop doesn't have a console
			}
			#endif
			
			LoggingService.Info("Starting SharpDevelop...");
			PerfTimeline.Begin(PerfTimeline.Startup, mainEnteredTimestamp);
			PerfTimeline.Mark(PerfTimeline.Startup, "main-entered",
			                  mainEnteredSinceProcessStart >= 0 ? mainEnteredSinceProcessStart + "ms after the process started" : null);
			try {
				StartupSettings startup = new StartupSettings();
				#if DEBUG
				startup.UseSharpDevelopErrorHandler = UseExceptionBox;
				#endif
				
				Assembly exe = typeof(SharpDevelopMain).Assembly;
				startup.ResourceAssemblyName = exe.GetName().Name;
				startup.ApplicationRootPath = FindApplicationRootPath(Path.GetDirectoryName(exe.Location));
				// Before the splash warms the font collection: the bundled families must be in the
				// default lookup before the first FontFamily is measured.
				FontService.RegisterApplicationFonts(startup.ApplicationRootPath);
				// A Keystone Shell product (product.json) decides its own name, settings folder and add-ins.
				ShellProduct.Initialize(startup.ApplicationRootPath);
				ShellProduct product = ShellProduct.Current;
				startup.AllowUserAddIns = product == null || product.UserExtensions;
				startup.AllowAddInConfigurationAndExternalAddIns = startup.AllowUserAddIns;
				
				// DoNotVerify: without it a folder that does not exist yet (a new macOS or Linux account) is "", and the settings
				// would go below the working directory, which can be inside the application.
				string configDirectory = ConfigurationManager.AppSettings["settingsPath"];
				if (product != null) {
					startup.ConfigDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify), product.Id);
				} else if (String.IsNullOrEmpty(configDirectory)) {
					startup.ConfigDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
					                                       "ICSharpCode/SharpDevelop" + RevisionClass.Major);
				} else {
					startup.ConfigDirectory = Path.Combine(Path.GetDirectoryName(exe.Location), configDirectory);
				}
				
				startup.DomPersistencePath = ConfigurationManager.AppSettings["domPersistencePath"];
				if (string.IsNullOrEmpty(startup.DomPersistencePath)) {
					startup.DomPersistencePath = Path.Combine(ICSharpCode.SharpDevelop.Util.UserTempFolder.Location, "SharpDevelop" + RevisionClass.Major + "." + RevisionClass.Minor);
					#if DEBUG
					startup.DomPersistencePath = Path.Combine(startup.DomPersistencePath, "Debug");
					#endif
				} else if (startup.DomPersistencePath == "none") {
					startup.DomPersistencePath = null;
				}
				if (product != null)
					startup.DomPersistencePath = null; // no projects, so nothing to cache
				
				// An experimental instance launched to test an in-development addin must not write
				// into the developer's own settings, layout, recent files or code-completion cache
				// - so -configdir: overrides the config directory chosen above, and the DOM cache
				// follows it. User add-ins stay enabled: they are installed under the config directory
				// (AddIns, AddInInstallTemp), so an isolated instance neither loads nor changes the
				// developer's real ones, and the AddIn Manager can still install into it - which is how
				// an automated journey or a tester checks a released add-in without touching a profile.
				foreach (string parameter in SplashScreenForm.GetParameterList()) {
					if (parameter.StartsWith("configdir:", StringComparison.OrdinalIgnoreCase)) {
						startup.ConfigDirectory = Path.GetFullPath(parameter.Substring("configdir:".Length));
						startup.DomPersistencePath = Path.Combine(startup.ConfigDirectory, "dom");
					}
				}
				
				if (product != null) {
					startup.PropertiesName = "Properties";
					// In OpenDevelop the user add-in folders create it; without them nothing does before the settings are saved.
					Directory.CreateDirectory(startup.ConfigDirectory);
				}

				string hostAddInDirectory = Path.Combine(startup.ApplicationRootPath, "AddIns");
				startup.AddAddInsFromDirectory(hostAddInDirectory);
				
				// allows testing addins without having to install them
				//
				// Deliberately skips a directory the host already scans (AddIns is scanned
				// recursively): AddInTree.Load treats the same addin identity appearing twice as a
				// conflict, shows a modal error and DISABLES the addin. An in-repo addin whose
				// OutputPath is inside AddIns/ would hit that on every launch, which looks exactly
				// like "my addin is broken" rather than "it was listed twice".
				var addInDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				addInDirectories.Add(NormalizeDirectory(hostAddInDirectory));
				foreach (string parameter in SplashScreenForm.GetParameterList()) {
					if (parameter.StartsWith("addindir:", StringComparison.OrdinalIgnoreCase)) {
						string directory = NormalizeDirectory(parameter.Substring("addindir:".Length));
						if (IsSameOrBelow(directory, NormalizeDirectory(hostAddInDirectory))) {
							LoggingService.Info("Ignoring -addindir:" + directory + " - already covered by " + hostAddInDirectory);
							continue;
						}
						if (addInDirectories.Add(directory))
							startup.AddAddInsFromDirectory(directory);
					}
				}
				
				string[] fileList = SplashScreenForm.GetRequestedFileList();
				
				WorkbenchSettings workbenchSettings = new WorkbenchSettings();
				workbenchSettings.RunOnNewThread = false;
				for (int i = 0; i < fileList.Length; i++) {
					workbenchSettings.InitialFileList.Add(fileList[i]);
				}
				SDTraceListener.Install();
				// A product has windows of its own kind, and a test its own process.
				SingleInstanceHelper.IsEnabled = product == null && !TestMode.IsActive;

				// The splash shows OpenDevelop's artwork, so a product starts without one.
				if (product != null || SplashScreenForm.IsLogoSuppressed()) {
					// No splash (-nologo, or the integration-test harness with OD_TEST_MODE=1): keep
					// the original single-pass startup - build the host and workbench here, then let
					// RunWorkbench block in app.Run until shutdown.
					SharpDevelopHost host = new SharpDevelopHost(AppDomain.CurrentDomain, startup);
					if (fileList.Length > 0 && LoadFilesInPreviousInstance(fileList)) {
						LoggingService.Info("Aborting startup, arguments will be handled by previous instance");
						return;
					}
					host.RunWorkbench(workbenchSettings);
				} else {
					RunWithSplash(startup, fileList, workbenchSettings);
				}
			} finally {
				LoggingService.Info("Leaving RunApplication()");
			}
		}

		/// <summary>
		/// Splash-first startup. The splash has to be the WPF application's FIRST window: LibreWPF
		/// only maps a window while the run loop is running, so starting the loop with the splash
		/// and building the host/addin tree/workbench from inside it is what makes the splash
		/// actually visible during the (long) core + addin load - a Show() before app.Run creates
		/// the window but never puts it on screen. <see cref="WorkbenchStartup.ExternalRunLoop"/>
		/// makes the workbench reuse this loop instead of starting its own, and CallHelper moves its
		/// unload cleanup to application exit.
		/// </summary>
		static void RunWithSplash(StartupSettings startup, string[] fileList, WorkbenchSettings workbenchSettings)
		{
			// The splash is the first source-built WPF window in this startup path. Register
			// LibreWPF's portable text formatter before constructing the App or splash so its
			// first layout pass cannot hit the unregistered native-shaping fallback.
			PortableTextCompatibility.Initialize();
			var app = new App();
			var splash = new SplashScreenForm();
			WorkbenchStartup.ExternalRunLoop = true;
			var splashClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			splash.Closed += (_, _) => splashClosed.TrySetResult();
			WorkbenchStartup.SplashClosed = splashClosed.Task;
			LoggingService.Info("Startup splash: starting the run loop with the splash as the first window");
			// The splash is the only window until the workbench is up; the default
			// OnLastWindowClose would exit the process the moment the splash closes.
			app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
			app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(async () => {
				try {
					await splash.PrepareTextAsync();
				} catch (Exception ex) {
					LoggingService.Warn("The text of the splash could not be prepared", ex);
				}
				// The start sets the UI language of this thread, and a culture set after an await is lost when the async method
				// ends: mouse and key events would then read the texts of WPF in the language of the system. So the start is an
				// operation of its own.
				_ = app.Dispatcher.BeginInvoke(new Action(Start));
			}));
			app.Run(splash);

			void Start()
			{
				try {
					ICSharpCode.Core.StartupProgress.Report("Starting OpenDevelop core…");
					SharpDevelopHost host = new SharpDevelopHost(AppDomain.CurrentDomain, startup);
					if (fileList.Length > 0 && LoadFilesInPreviousInstance(fileList)) {
						LoggingService.Info("Aborting startup, arguments will be handled by previous instance");
						return;
					}
					host.RunWorkbench(workbenchSettings);
				} catch (Exception ex) {
					HandleMainException(ex);
				} finally {
					// SD.Workbench throws while there is none: the start failed, or a running instance took the files.
					var mainWindow = (ServiceSingleton.ServiceProvider.GetService(typeof(IWorkbench)) as IWorkbench)?.MainWindow;
					if (mainWindow == null) {
						app.Shutdown();
					} else {
						app.MainWindow = mainWindow;
						app.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
					}
					// Keep the splash up until the workbench has really settled on screen. RunWorkbench
					// returns once the main window is shown, but its layout, docking panes and first
					// render are still queued; closing the splash then shows a half-built workbench.
					// Closing after the dispatcher has gone idle twice (queued work drained) leaves
					// no window-less gap and no half-drawn window. A timer bounds the wait.
					bool splashClosed = false;
					void CloseSplash()
					{
						if (splashClosed) return;
						splashClosed = true;
						try { splash.Close(); } catch { /* the splash must never affect startup */ }
					}
					if (mainWindow == null) {
						CloseSplash();
					} else {
						var fallback = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
						fallback.Tick += (s, e) => { fallback.Stop(); CloseSplash(); };
						fallback.Start();
						void WaitForIdle(int remaining)
						{
							app.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => {
								if (remaining > 1 || !mainWindow.IsVisible) {
									WaitForIdle(remaining > 1 ? remaining - 1 : 1);
								} else {
									fallback.Stop();
									CloseSplash();
								}
							}));
						}
						WaitForIdle(2);
					}
				}
			}
		}

		/// <summary>Full path with any trailing separator removed, for comparing directories.</summary>
		static string NormalizeDirectory(string path)
		{
			if (string.IsNullOrEmpty(path))
				return path;
			// SplashScreenForm.SetCommandLineArgs rewrites a trailing quote into a backslash, so a
			// quoted directory argument can arrive as "...\dir\" even on macOS.
			return Path.GetFullPath(path.TrimEnd('\\', '/'));
		}
		
		/// <summary>True when <paramref name="candidate"/> is <paramref name="root"/> or inside it.</summary>
		static bool IsSameOrBelow(string candidate, string root)
		{
			if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
				return true;
			return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
		}
		
		static string FindApplicationRootPath(string startDirectory)
		{
			DirectoryInfo directory = new DirectoryInfo(startDirectory);
			while (directory != null) {
				string languageDefinition = Path.Combine(directory.FullName, "data", "resources", "languages", "LanguageDefinition.xml");
				if (File.Exists(languageDefinition))
					return directory.FullName;
				directory = directory.Parent;
			}
			throw new DirectoryNotFoundException("Cannot find OpenDevelop's data/resources/languages/LanguageDefinition.xml starting at '" + startDirectory + "'. The application payload may be incomplete.");
		}
		
		static bool LoadFilesInPreviousInstance(string[] fileList)
		{
			try {
				foreach (string file in fileList) {
					if (SD.ProjectService.IsSolutionOrProjectFile(FileName.Create(file))) {
						return false;
					}
				}
				// A folder opens like a solution. Parameters such as -addindir are meant for this process.
				if (Array.Exists(fileList, Directory.Exists) || Array.Exists(SplashScreenForm.GetParameterList(), parameter => !string.Equals(parameter, "nologo", StringComparison.OrdinalIgnoreCase)))
					return false;
				return SingleInstanceHelper.OpenFilesInPreviousInstance(fileList);
			} catch (Exception ex) {
				LoggingService.Error(ex);
				return false;
			}
		}
	}
}
