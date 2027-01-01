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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.ProGPU;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.SharpDevelop.Startup;
using ICSharpCode.SharpDevelop.WinForms;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Runs workbench initialization.
	/// Is called by ICSharpCode.SharpDevelop.Sda and should not be called manually!
	/// </summary>
	class WorkbenchStartup
	{
		const string workbenchMemento = "WorkbenchMemento";
		const string activeContentState = "Workbench.ActiveContent";
		App app;
		/// <summary>Set by SharpDevelopMain.RunApplication when the startup splash owns the WPF run
		/// loop: the Application already exists (Application.Current) and Run() must leave that loop
		/// running rather than calling app.Run, which can only be called once per process.</summary>
		internal static bool ExternalRunLoop;

		/// <summary>Set by SharpDevelopMain.RunWithSplash; without a start screen it is over from the start.</summary>
		internal static Task SplashClosed = Task.CompletedTask;
		
		public void InitializeWorkbench()
		{
			// LibreWPF does not register the portable text formatter until its native-media
			// services are initialized. Do this before creating any workbench control: otherwise
			// the first TextBlock measured by the portable host can terminate the app with
			// PlatformNotSupportedException about a missing native shaping provider.
			ICSharpCode.SharpDevelop.Startup.PortableTextCompatibility.Initialize();
			app = ExternalRunLoop && System.Windows.Application.Current is App current ? current : new App();
			// WindowsFormsHost.EnableWindowsFormsInterop() removed - no WinForms interop in this MVP build.
			ComponentDispatcher.ThreadIdle -= ComponentDispatcher_ThreadIdle; // ensure we don't register twice
			ComponentDispatcher.ThreadIdle += ComponentDispatcher_ThreadIdle;
			LayoutConfiguration.LoadLayoutConfiguration();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-layout-configuration");
			// SynchronizationContext.Current is captured here before the WPF Dispatcher has ever
			// pumped a message on this thread (that's normally what installs a
			// DispatcherSynchronizationContext as the ambient one) - so it was always null at this
			// point, making SD.MainThread.SynchronizationContext permanently null too (doc/
			// technotes/ilspy.md "Other findings from the test work" - broke SearchManager.
			// FindAllParallel's ObserveOnUIThread path, though nothing in the app used it). Build
			// the sync context explicitly from the dispatcher instead of relying on ambient state.
			SD.Services.AddService(typeof(IMessageLoop), new DispatcherMessageLoop(app.Dispatcher, new DispatcherSynchronizationContext(app.Dispatcher)));
			var messageService = (WpfMessageService)SD.MessageService;
			var workbench = new WpfWorkbench();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-workbench-created");
			var layout = new AvalonDockLayout();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-layout-created");
			InitializeWorkbench(workbench, layout, messageService);
		}
		
		// Separate, so that the Windows Forms types are looked up only when it runs.
		[MethodImpl(MethodImplOptions.NoInlining)]
		static void AddWinFormsService() => SD.Services.AddService(typeof(IWinFormsService), new WinFormsService());

		static void InitializeWorkbench(WpfWorkbench workbench, IWorkbenchLayout layout, WpfMessageService messageService)
		{
			// Dispatcher.NativeInputPump (WindowsBase) lets a NESTED Dispatcher.PushFrame
			// (Window.ShowDialog, DragDrop's portable drag-source loop -
			// System.Windows.PortableDragDropOperation) keep receiving new mouse/keyboard input
			// instead of exiting the instant the managed dispatcher queue is momentarily empty:
			// Silk.NET's mouse/keyboard callbacks only fire as a direct result of pumping a
			// window's native event queue, never asynchronously from another thread, so a nested
			// frame with nothing actively pumping would otherwise never see new input at all.
			// Wired here (not in ProGPU.Wpf itself) because that project only compiles against a
			// minimal WPF-shaped stub (external/ProGPU/src/WindowsBase) that has no
			// System.Windows.Threading namespace at all - this project references the real one.
#if LIBREWPF_CUSTOM_EXTENSIONS
			// Only where the platform has none of its own: on Android the input comes from the platform's
			// loop, and with this one in its place a nested frame (a drag from the toolbox) never ends.
			Dispatcher.NativeInputPump ??= PumpActiveWindowHosts;
#endif
			SD.Services.AddService(typeof(IWorkbench), workbench);
			// Registers SD.WinForms - see IWinFormsService.cs's Compile Remove/re-include comment in
			// ICSharpCode.SharpDevelop.csproj. Needed by FormsDesigner's DesignerViewContent to embed
			// the WinForms designer surface inside a WPF-hosted view (SD.WinForms.CreateWindowsFormsHost).
			// A Keystone Shell product ships without Windows Forms (Startup/WindowsFormsStartup.cs).
			if (ShellProduct.Current == null)
				AddWinFormsService();
			messageService.Attach(workbench.MainWindow.Dispatcher, workbench.MainWindow);
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-services-attached");
			
			UILanguageService.ValidateLanguage();
			
			TaskService.Initialize();
			Project.CustomToolsService.Initialize();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-task-and-custom-tools");
			
			workbench.Initialize();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-workbench-initialize");
			workbench.SetMemento(SD.PropertyService.NestedProperties(workbenchMemento));
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-memento");
			workbench.WorkbenchLayout = layout;
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-layout-attached");

			// The eager-load hack this replaced ("pad services cannot be instantiated from
			// background threads") is no longer needed (doc/technotes/ilspy.md "Docking and layout
			// replacement" item 4, 2026-08-04 OutputPad slice): `workbench.WorkbenchLayout = layout`
			// just above already touches `DockWorkspace.ToolPanes` (binding AnchorablesSource),
			// which constructs every MEF-exported `[Export("ToolPane", ...)] ToolPaneModel` -
			// including `CompilerMessageViewViewModel` - right here on the main thread, before any
			// background build/restore thread could reach it through `SD.OutputPad`. A separate
			// explicit `GetExportedValue<CompilerMessageViewViewModel>()` call here would resolve a
			// *second*, distinct instance under the plain-type contract rather than reusing the one
			// already constructed under the "ToolPane" contract - confirmed live, it throws
			// "duplicate key" on the constructor's own `SD.Services.AddService` calls.

			// The real IMSBuildEngine (Project/Build/MSBuildEngine/*.cs) drives builds through a
			// separate out-of-process WinForms worker that's out of MVP scope (see that folder's
			// <Compile Remove> in SharpDevelop.csproj) - MinimalMSBuildEngine gets real build/
			// reference-resolution results without it, via Microsoft.Build.Execution directly.
			// Without projects (a Keystone Shell product) nothing here runs, so that the method never loads MSBuild.
			if (ShellProduct.SupportsProjects)
				AddProjectServices();
			
			var applicationStateInfoService = SD.GetService<ApplicationStateInfoService>();
			if (applicationStateInfoService != null) {
				applicationStateInfoService.RegisterStateGetter(activeContentState, delegate { return SD.Workbench.ActiveContent; });
			}
			
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-msbuild-engine");
			WorkbenchSingleton.OnWorkbenchCreated();
			PerfTimeline.Mark(PerfTimeline.Startup, "wb-workbench-created-event");
			
			// initialize workbench-dependent services:
			NavigationService.InitializeService();
			
			workbench.ActiveContentChanged += delegate {
				Debug.WriteLine("ActiveContentChanged to " + workbench.ActiveContent);
				LoggingService.Debug("ActiveContentChanged to " + workbench.ActiveContent);
			};
			workbench.ActiveViewContentChanged += delegate {
				Debug.WriteLine("ActiveViewContentChanged to " + workbench.ActiveViewContent);
				LoggingService.Debug("ActiveViewContentChanged to " + workbench.ActiveViewContent);
				if (workbench.ActiveViewContent == null && SD.StatusBar is StatusBarService statusBar)
					statusBar.ClearDocumentPanels();
			};
			workbench.ActiveWorkbenchWindowChanged += delegate {
				Debug.WriteLine("ActiveWorkbenchWindowChanged to " + workbench.ActiveWorkbenchWindow);
				LoggingService.Debug("ActiveWorkbenchWindowChanged to " + workbench.ActiveWorkbenchWindow);
			};
		}
		
		static void AddProjectServices()
		{
			SD.Services.AddService(typeof(IMSBuildEngine), new MinimalMSBuildEngine());
			// Visual Studio-style design-time analysis needs a restored assets graph before Roslyn
			// can load NuGet analyzers. This service does that separately from an explicit build.
			var restoreService = new BackgroundWorkspaceRestoreService();
			SD.Services.AddService(typeof(BackgroundWorkspaceRestoreService), restoreService);
			SD.Services.AddService(typeof(IWorkspaceRestoreService), restoreService);
			SD.Workbench.MainWindow.Activated += new ImportedFilesRefresh().OnWindowActivated;
		}

#if LIBREWPF_CUSTOM_EXTENSIONS
		static void PumpActiveWindowHosts()
		{
			foreach (var host in WpfPortableWindowActivation.GetActiveHosts()) {
				try {
					host.DoEvents();
				} catch (ObjectDisposedException) {
					// GetActiveHosts() snapshots the not-yet-disposed hosts up front, but pumping an
					// earlier host in this same loop can run nested dispatcher work (e.g. closing a
					// modal dialog) that disposes a later host already in the snapshot before this
					// loop reaches it - a TOCTOU race GetActiveHosts' own disposed check cannot close.
					// Skipping it here is safe: a disposed host has nothing left to pump.
				}
			}
		}
#endif

		static void ComponentDispatcher_ThreadIdle(object sender, EventArgs e)
		{
			// Application.RaiseIdle (WinForms) removed - no WinForms message loop to pump in this MVP build.
		}
		
		/// <summary>The files to open once the main window has rendered (decided by <see cref="Run"/>).</summary>
		List<string> startupFiles = new List<string>();

		/// <summary>The startup file is the previous session's solution, not a file named on the command line.</summary>
		bool startupIsPreviousSolution;

		// The startup files' event handler: OpenStartupFilesAsync guards every file and the awaited open never
		// faults (IProjectService reports its own errors), so async void cannot lose an exception.
#pragma warning disable VSTHRD100
		async void OnMainWindowFirstRender(object sender, EventArgs e)
#pragma warning restore VSTHRD100
		{
			SD.Workbench.MainWindow.ContentRendered -= OnMainWindowFirstRender;
			RunExtensionStartup();
			SingleInstanceHelper.Listen(SD.Workbench.MainWindow, OpenStartupFilesAsync);
			UnsavedFiles.Watch(app, () => {
				// The question of an earlier try may still be open. WPF does not take a second Close then.
				if (app.MainWindow is WpfWorkbench { IsClosing: false } workbench)
					workbench.Close();
			});
			if (startupFiles.Count == 0) {
				await UnsavedFiles.OfferAsync(SplashClosed, OpenStartupFilesAsync);
				return;
			}
			await OpenStartupFilesAsync(startupFiles);
			await UnsavedFiles.OfferAsync(SplashClosed, OpenStartupFilesAsync);
			// If the previous solution or the files named on the command line fail to load, the user still gets the start page.
			if (startupIsPreviousSolution ? SD.ProjectService.CurrentSolution == null : !IsAnythingLoaded())
				RunNothingLoadedAutostart();
		}

		static ICSharpCode.SharpDevelop.LanguageServices.CSharpLanguageServiceHost csharpLanguageService;

		static ICSharpCode.SharpDevelop.Project.ProjectFilesMonitor projectFilesMonitor;

		static ICSharpCode.SharpDevelop.LanguageServices.CSharpLanguageServiceHost StartCSharpLanguageService()
		{
			var host = new ICSharpCode.SharpDevelop.LanguageServices.CSharpLanguageServiceHost();
			host.Run();
			return host;
		}

		/// <summary>
		/// The OpenDevelop.Extensibility commands marked RunAtStartup (their extensions' activation). They run once the
		/// main window has rendered, when the extension command factory's main-thread context exists.
		/// </summary>
		static void RunExtensionStartup()
		{
			// C# is built in: its service is up before any extension starts, so they find .cs served.
			if (ShellProduct.SupportsDecompiledProjects)
				StartCSharpSupport();
			if (ShellProduct.SupportsFolders)
				projectFilesMonitor ??= new ICSharpCode.SharpDevelop.Project.ProjectFilesMonitor();
			foreach (ICommand command in AddInTree.BuildItems<ICommand>("/OpenDevelop/Extensibility/Startup", null, false)) {
				try {
					command.Execute(null);
				} catch (Exception ex) {
					SD.MessageService.ShowException(ex);
				}
			}
		}

		static void StartCSharpSupport()
		{
			try {
				csharpLanguageService ??= StartCSharpLanguageService();
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
			}
		}

		/// <summary>The /SharpDevelop/Workbench/AutostartNothingLoaded commands (the start page) and the preload.</summary>
		void RunNothingLoadedAutostart()
		{
			// Most integration tests open their own documents and turn the start page off.
			if (!(TestMode.IsActive && Environment.GetEnvironmentVariable("OD_TEST_NO_START_PAGE") == "1"))
				RunNothingLoadedCommands();
			if (ShellProduct.SupportsProjects)
				StartPreloadThread();
		}

		/// <summary>
		/// An extension's command runs in a process that can take seconds to start. If the user opens a document or a
		/// solution meanwhile, something is loaded after all: the command is cancelled, so the start page does not
		/// cover what the user opened.
		/// </summary>
		static void RunNothingLoadedCommands()
		{
			if (IsAnythingLoaded())
				return;
			var cancellation = new CancellationTokenSource();
			void OnOpened(object sender, EventArgs e)
			{
				if (IsAnythingLoaded())
					cancellation.Cancel();
			}
			SD.Workbench.ViewOpened += OnOpened;
			SD.ProjectService.LoadingSolutionChanged += OnOpened;
			SD.ProjectService.SolutionOpened += OnOpened;
			var running = new List<Task>();
			foreach (ICommand command in AddInTree.BuildItems<ICommand>("/SharpDevelop/Workbench/AutostartNothingLoaded", null, false)) {
				try {
					if (command is Extensibility.ExtensionCommandAdapter extensionCommand)
						running.Add(extensionCommand.ExecuteAsync(null, cancellation.Token));
					else
						command.Execute(null);
				} catch (Exception ex) {
					SD.MessageService.ShowException(ex);
				}
			}
			_ = Task.WhenAll(running).ContinueWith(_ => SD.MainThread.InvokeAsyncAndForget(() => {
				SD.Workbench.ViewOpened -= OnOpened;
				SD.ProjectService.LoadingSolutionChanged -= OnOpened;
				SD.ProjectService.SolutionOpened -= OnOpened;
				cancellation.Dispose();
			}), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
		}

		/// <summary>Whether a document or a solution is open or a solution is loading; an extension's page is neither.</summary>
		static bool IsAnythingLoaded()
			=> SD.ProjectService.CurrentSolution != null || SD.ProjectService.LoadingSolution != null
				|| SD.Workbench.ViewContentCollection.Any(view => view is not Extensibility.ExtensionDocumentView);

		/// <summary>
		/// Opens the files given on the command line (or the previous solution), in order: a solution is
		/// awaited, so files given after it open once it has loaded.
		/// </summary>
		static async Task OpenStartupFilesAsync(IReadOnlyList<string> files)
		{
			NavigationService.SuspendLogging();
			try {
				foreach (string file in files) {
					LoggingService.Info("Open file " + file);
					try {
						var fullFileName = FileName.Create(Path.GetFullPath(file));
						if (ShellProduct.SupportsProjects && SD.ProjectService.IsSolutionOrProjectFile(fullFileName))
							await SD.ProjectService.OpenSolutionOrProjectAsync(fullFileName);
						else if (ShellProduct.SupportsFolders && ICSharpCode.SharpDevelop.Project.FolderWorkspace.CanOpen(fullFileName))
							ICSharpCode.SharpDevelop.Project.FolderWorkspace.Open(fullFileName);
						else
							SD.FileService.OpenFile(FileName.Create(fullFileName));
					} catch (Exception e) {
						SD.MessageService.ShowException(e, StringParser.Format("${res:SharpDevelop.Open.Failed}", file));
					}
				}
			} finally {
				NavigationService.ResumeLogging();
			}
		}

		public void Run(IList<string> fileList)
		{
			// Report the .NET SDK situation before anything is opened. A missing or mismatched SDK
			// otherwise shows up only as SDK-style projects that load with no children/items, and
			// the message belongs next to the build output the user will be looking at anyway.
			// Once per session, and a no-op on a healthy machine.
			if (ShellProduct.SupportsProjects)
				SD.ProjectService.ReportSdkAvailability();

			// What to open is decided now (it also decides whether the "nothing loaded" autostart runs);
			// the opening itself happens once the window is up (OpenStartupFilesAsync, on first render), so
			// a solution loads in the background with its progress visible instead of before the window exists.
			startupFiles = fileList.ToList();
			// The previous solution only if it still exists: a deleted one would only fail to load later.
			if (startupFiles.Count == 0 && SD.PropertyService.Get("SharpDevelop.LoadPrevProjectOnStartup", false)
			    && SD.FileService.RecentOpen.RecentProjects.Count > 0
			    && File.Exists(SD.FileService.RecentOpen.RecentProjects[0])) {
				startupFiles.Add(SD.FileService.RecentOpen.RecentProjects[0].ToString());
				startupIsPreviousSolution = true;
			}
			// Nothing to open: the "nothing loaded" autostart (the start page) runs now. Otherwise it runs once
			// the startup files have been opened, if none of them loaded (OnMainWindowFirstRender).
			if (startupFiles.Count == 0)
				RunNothingLoadedAutostart();
			
			if (SD.ParserService is ParserService parserService)
				parserService.StartParserThread();

			// Background update check (weekly, opt-out via UpdateSettings): never blocks startup and
			// only surfaces the rare "update found" result. Its status-bar Download button avoids an
			// unprompted banner while still making the update directly actionable.
			Task.Run(async () => {
				try {
					var url = await ICSharpCode.SharpDevelop.Updates.UpdateService
						.CheckForUpdatesIfEnabledAsync(new ICSharpCode.SharpDevelop.Updates.UpdateSettings());
					if (url != null) {
						LoggingService.Info("An update is available: " + url);
						SD.MainThread.InvokeAsyncAndForget(() =>
							SD.StatusBar.SetMessage(
								"${res:Updates.StatusBar.UpdateAvailable}",
								highlighted: true,
								actionText: "${res:Updates.StatusBar.Download}",
								action: () => ShellOpener.Current.OpenLink(url)));
					}
				} catch (Exception ex) {
					LoggingService.Warn("Update check failed: " + ex.Message);
				}
			});

			// finally run the workbench window ...
			PerfTimeline.Mark(PerfTimeline.Startup, "main-window-showing");
			EventHandler onFirstRender = null;
			onFirstRender = (sender, e) => {
				SD.Workbench.MainWindow.ContentRendered -= onFirstRender;
				PerfTimeline.Mark(PerfTimeline.Startup, "main-window-rendered");
				// Distribution smoke tests need a process-boundary readiness signal: remaining
				// alive only proves that the CLR started, not that LibreWPF produced a workbench
				// frame. Keep the console protocol opt-in so normal GUI sessions stay silent.
				if (Environment.GetEnvironmentVariable("OPENDEVELOP_STARTUP_MARKER") == "1") {
					Console.Out.WriteLine("startup/main-window-rendered");
					Console.Out.Flush();
				}
				// A machine with no usable .NET SDK cannot load or build any SDK-style project, and
				// the Build pad's report is behind the first failure's dialog (issue #21's
				// follow-up). Say it once, now that there is a visible window to own the dialog, and
				// let the user carry on to Tools > Options > .NET SDK. Idle priority so the startup
				// splash is gone first.
				if (ShellProduct.SupportsProjects) {
					SD.MainThread.InvokeAsyncAndForget(
						SD.ProjectService.ReportMissingSdkAtStartup,
						System.Windows.Threading.DispatcherPriority.ApplicationIdle);
				}
			};
			SD.Workbench.MainWindow.ContentRendered += onFirstRender;
			SD.Workbench.MainWindow.ContentRendered += OnMainWindowFirstRender;
			if (ExternalRunLoop) {
				// The startup splash owns the run loop (SharpDevelopMain.RunApplication started it
				// with the splash as the first window); reveal the workbench and let the caller
				// keep the loop - app.Run can only be called once per process.
				var mainWindow = SD.Workbench.MainWindow;
				app.MainWindow = mainWindow;
				mainWindow.Show();
			} else {
				// As in SharpDevelopMain.RunWithSplash: with the default OnLastWindowClose a window that an
				// add-in created and never showed (ILSpy's stand-in main window) keeps the process alive.
				app.ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose;
				app.Run(SD.Workbench.MainWindow);
			}
		}

		/// <summary>Puts the place and state of the main window into the settings.</summary>
		internal static void StoreWindowPlace(WpfWorkbench workbench)
			=> SD.PropertyService.SetNestedProperties(workbenchMemento, workbench.CreateMemento());
		
		#region Preload-Thread
		void StartPreloadThread()
		{
			// A page has no thread to spare, and MSBuild waits for the SDK there. Setting a thread's priority would even end .NET.
			if (OperatingSystem.IsBrowser())
				return;
			// Wait until UI is responsive and pads are initialized before starting the thread.
			// We don't want to slow down SharpDevelop's startup, we just want to make opening
			// a project more responsive.
			// (and parallelism doesn't really help here; we're mostly waiting for the disk to load the code)
			// So we do our work in the background while the user decides which project to open.
			SD.MainThread.InvokeAsyncAndForget(
				() => Task.Factory.StartNew(PreloadThread, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default),
				DispatcherPriority.ApplicationIdle
			);
		}
		
		void PreloadThread()
		{
			// Pre-load some stuff to make SharpDevelop more responsive once it is started.
			Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
			LoggingService.Debug("Preload-Thread started.");

			// Warm up MSBuild. This is a pure JIT/responsiveness optimization (not required for
			// correctness), so failures here must never crash startup - wrapped in try/catch.
			// ToolsVersion "4.0" (and the old 2003 xmlns) is rejected by modern MSBuild ("Available
			// tools versions are \"Current\""), so the dummy project omits it and lets MSBuild pick
			// its own default tools version.
			//
			// MUST run MSBuildInternals.InitializeMSBuildEnvironment() first: this warm-up is the
			// first thing in the process to touch Microsoft.Build.Evaluation.ProjectCollection, and
			// MSBuild resolves/caches its toolset location (MSBuildToolsPath) once, process-wide, the
			// first time it's touched - falling back to the currently-running entry assembly's own
			// directory (SharpDevelop's own bin folder) if the environment variable isn't set yet.
			// That resolution is permanent for the process; calling InitializeMSBuildEnvironment()
			// later (e.g. from LanguageServiceProjectSnapshot.TryEvaluateForTargetFramework when a
			// real project is opened) no longer has any effect once MSBuild has already cached the
			// wrong path here. The symptom was every per-TFM project evaluation failing with
			// "Microsoft.CSharp.targets was not found" at .../SharpDevelop/bin/.../ - which starves
			// Roslyn parse info for every file, which is why the class/member dropdown bar above the
			// code editor never appeared.
			MSBuildInternals.InitializeMSBuildEnvironment();
			try {
				string projectCode = @"
<Project DefaultTargets=""Build"">
  <PropertyGroup>
    <Configuration>Debug</Configuration>
    <Platform>AnyCPU</Platform>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include=""System"" />
  </ItemGroup>
  <Import Project=""$(MSBuildToolsPath)\Microsoft.CSharp.targets"" />
</Project>";
				var project = new Microsoft.Build.Evaluation.Project(
					new System.Xml.XmlTextReader(new System.IO.StringReader(projectCode)), null, null,
					new Microsoft.Build.Evaluation.ProjectCollection());
			} catch (Exception ex) {
				LoggingService.Debug("Preload-Thread MSBuild warm-up failed (non-fatal): " + ex.Message);
			}

			// Note: the real NRefactory.CSharp parser/resolver/RedundantUsingDirectiveIssue warm-up
			// (JIT preloading for responsiveness) was removed - this is a pure performance optimization
			// depending on the real NRefactory.CSharp parser, which is out of MVP scope
			// (ICSharpCode.TypeSystem.Abstractions is type-system-only, no AST/parser).
			// warm up AvalonEdit (must be done on main thread)
			SD.MainThread.InvokeAsyncAndForget(
				delegate {
					object editor;
					SD.EditorControlService.CreateEditor(out editor);
					LoggingService.Debug("Preload-Thread finished.");
				}, DispatcherPriority.ApplicationIdle);
		}
		#endregion
	}
}
