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
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Commands;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Logging;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;

namespace ICSharpCode.SharpDevelop.Sda
{
	internal sealed class CallHelper : MarshalByRefObject
	{
		SharpDevelopHost.CallbackHelper callback;
		bool useSharpDevelopErrorHandler;
		
		[Obsolete]
		public override object InitializeLifetimeService()
		{
			return null;
		}
		
		#region Initialize Core
		public void InitSharpDevelopCore(SharpDevelopHost.CallbackHelper callback, StartupSettings properties)
		{
			// Initialize the most important services:
			var container = new SharpDevelopServiceContainer();
			container.AddFallbackProvider(ServiceSingleton.FallbackServiceProvider);
			// Register the real UI message service once. WorkbenchStartup attaches the WPF
			// Dispatcher and owner after the workbench window has been constructed.
			container.AddService(typeof(IMessageService), new WpfMessageService());
			container.AddService(typeof(ILoggingService), new log4netLoggingService());
			container.AddService(typeof(ITaskListService), new TaskListService());
			ServiceSingleton.ServiceProvider = container;
			
			LoggingService.Info("InitSharpDevelop...");
			this.callback = callback;
			CoreStartup startup = new CoreStartup(properties.ApplicationName);
			if (properties.UseSharpDevelopErrorHandler) {
				this.useSharpDevelopErrorHandler = true;
			}
			string configDirectory = properties.ConfigDirectory;
			string dataDirectory = properties.DataDirectory;
			string propertiesName;
			if (properties.PropertiesName != null) {
				propertiesName = properties.PropertiesName;
			} else {
				propertiesName = properties.ApplicationName + "Properties";
			}
			
			if (properties.ApplicationRootPath != null) {
				FileUtility.ApplicationRootPath = properties.ApplicationRootPath;
			}
			
			if (configDirectory == null)
				configDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
				                               properties.ApplicationName);
			var propertyService = new PropertyService(
				DirectoryName.Create(configDirectory),
				DirectoryName.Create(dataDirectory ?? Path.Combine(FileUtility.ApplicationRootPath, "data")),
				propertiesName);
			
			startup.StartCoreServices(propertyService);

			// Before MSBuild is set up below: the platform may bring the .NET SDK (BundledDotNetSdk).
			properties.RegisterServices?.Invoke(SD.Services);

			// MUST run here: before startup.RunInitialization() below (which runs every addin's
			// Autostart command - Git, Package Management, etc - any of which could touch project
			// loading), but after StartCoreServices so PropertyService (which DotNetSdkService reads)
			// is actually registered. MSBuild resolves and caches its toolset location
			// (MSBuildToolsPath) once, process-wide, the first time ANY
			// Microsoft.Build.Evaluation.ProjectCollection is constructed anywhere in the process -
			// falling back to the currently-running entry assembly's own directory (SharpDevelop's own
			// bin folder) if the environment variable isn't set yet. That resolution is permanent for
			// the process; calling MSBuildInternals.InitializeMSBuildEnvironment() later (e.g. from
			// WorkbenchStartup's preload thread, or Solution.CreateProjectCollection() when a solution
			// opens) no longer has any effect once MSBuild has already cached the wrong path. Multiple
			// call sites construct a ProjectCollection during ordinary startup/solution-load, so
			// reordering just one of them isn't enough - this must run before all of them, here.
			// Symptom when it doesn't: every per-TFM project evaluation fails with "Microsoft.CSharp
			// .targets was not found" at .../SharpDevelop/bin/.../, which starves Roslyn parse info for
			// every file, which is why the class/member dropdown bar above the code editor never
			// appears.
			if (ShellProduct.SupportsProjects)
				MSBuildInternals.InitializeMSBuildEnvironment();

			Assembly exe = Assembly.Load(properties.ResourceAssemblyName);
			// RegisterStrings, not RegisterNeutralStrings: only the former creates the ResourceAssembly
			// that resolves the chosen UI language. The neutral call left the English manager in place
			// and the language option had nothing to switch to, which is why it always stayed English.
			SD.ResourceService.RegisterStrings("ICSharpCode.SharpDevelop.Resources.StringResources", exe);

			
			CommandWrapper.LinkCommandCreator = (link => new LinkCommand(link));
			CommandWrapper.WellKnownCommandCreator = name => name.StartsWith(Core.Presentation.CommandKey.PadPrefix, StringComparison.Ordinal)
				? new ShowPadCommand(name) : Core.Presentation.MenuService.GetKnownCommand(name);
			var extensionCommandFactory = new Lazy<ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory>(
				ICSharpCode.SharpDevelop.Extensibility.SDExtensibilityHost.CreateCommandFactory);
			// Asked for every non-ICommand type a menu item or Class codon names (layout templates are built before the
			// main thread's message loop exists): the factory is created only for an extension command.
			CommandWrapper.AddInTypeCommandCreator = type => ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory.IsCommand(type)
				|| OpenDevelop.Extensibility.Hosting.ExtensibilityHosting.IsActivatedAtStartup(type)
				? extensionCommandFactory.Value.Create(type) : null;
			// A menu that first shows an in-process extension command's item loads that extension, whose commands then set
			// their states before any of them is clicked.
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandStateConditionEvaluator.CommandShown = type => {
				if (ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory.IsCommand(type))
					extensionCommandFactory.Value.ActivateInProcess(type);
			};
			ICSharpCode.Core.Presentation.MenuService.AddInTypeBuilderCreator = type => ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory.IsDynamicCommandAnchor(type)
				? extensionCommandFactory.Value.CreateDynamicCommandBuilder(type) : null;
			ICSharpCode.SharpDevelop.PadDescriptor.AddInTypePadCreator = type => ICSharpCode.SharpDevelop.Extensibility.ExtensionCommandFactory.IsToolWindow(type)
				? new ICSharpCode.SharpDevelop.Extensibility.ExtensionToolWindowPad(type, cancellationToken => extensionCommandFactory.Value.CreateToolWindowAsync(type, cancellationToken))
				: null;
			// Extension document editors are display bindings whose views render the editor like a document window.
			ICSharpCode.SharpDevelop.Workbench.DisplayBindingDescriptor.AddInTypeBindingCreator = type => ICSharpCode.SharpDevelop.Extensibility.ExtensionDisplayBinding.IsDocumentEditor(type)
				? new ICSharpCode.SharpDevelop.Extensibility.ExtensionDisplayBinding(type, (editorType, cancellationToken) => extensionCommandFactory.Value.CreateToolWindowAsync(editorType, cancellationToken))
				: null;
			ICSharpCode.SharpDevelop.Project.CustomToolsService.AddInTypeToolCreator = type => ICSharpCode.SharpDevelop.Extensibility.ExtensionCustomTool.IsCustomTool(type)
				? new ICSharpCode.SharpDevelop.Extensibility.ExtensionCustomTool(type, (toolType, input, cancellationToken) => extensionCommandFactory.Value.RunCustomToolAsync(toolType, input, cancellationToken))
				: null;
			ICSharpCode.SharpDevelop.Extensibility.LegacySettingMigration.Run(SD.PropertyService.MainPropertiesContainer);
			// The Search Results pad's view of matches is the IDE's: Find References and Find in Files both report to it.
			ICSharpCode.SharpDevelop.Editor.Search.SearchResultFactory.Register(new ICSharpCode.SharpDevelop.Editor.Search.DefaultSearchResultFactory());
			ICSharpCode.SharpDevelop.Extensibility.ExtensionDocumentView.SessionFactory =
				(type, cancellationToken) => extensionCommandFactory.Value.CreateToolWindowAsync(type, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionDebuggerVisualizer.SessionFactory =
				(type, target, objectSourceId, cancellationToken) => extensionCommandFactory.Value.CreateDebuggerVisualizerAsync(type, target, objectSourceId, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.SessionFactory =
				(type, target, cancellationToken) => extensionCommandFactory.Value.CreateTextViewMarginAsync(type, target, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCompletionBinding.CompletionsFactory =
				(type, request, cancellationToken) => extensionCommandFactory.Value.GetCompletionsAsync(type, request, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCompletionBinding.InsertTextFactory =
				(type, listId, index, cancellationToken) => extensionCommandFactory.Value.GetCompletionInsertTextAsync(type, listId, index, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionQuickInfoProvider.QuickInfoFactory =
				(type, document, position, cancellationToken) => extensionCommandFactory.Value.GetQuickInfoAsync(type, document, position, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionInlineCompletionSource.CompletionFactory =
				(type, document, position, cancellationToken) => extensionCommandFactory.Value.GetInlineCompletionAsync(type, document, position, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionProjectLauncher.LaunchFactory =
				(type, context, cancellationToken) => extensionCommandFactory.Value.LaunchProjectAsync(type, context, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTestProvider.DiscoverFactory =
				(type, context, cancellationToken) => extensionCommandFactory.Value.DiscoverTestsAsync(type, context, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTestProvider.RunFactory =
				(type, runId, projectPath, testIds, debug, cancellationToken) => extensionCommandFactory.Value.RunTestsAsync(type, runId, projectPath, testIds, debug, cancellationToken);
			ICSharpCode.SharpDevelop.Debugging.ExtensionDebugConfigurationProvider.LaunchFactory =
				(type, context, cancellationToken) => extensionCommandFactory.Value.LaunchDebugConfigurationAsync(type, context, cancellationToken);
			ICSharpCode.SharpDevelop.Project.ExtensionFileRunner.StartFactory =
				(type, context, cancellationToken) => extensionCommandFactory.Value.StartFileAsync(type, context, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewTagger.TagsFactory =
				(type, target, cancellationToken) => extensionCommandFactory.Value.GetTextViewTagsAsync(type, target, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewTagger.SessionFactory =
				(type, view, update) => extensionCommandFactory.Value.OpenTextViewTaggerAsync(type, view, update);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider.ProvideFactory =
				(type, filePath, text, elements, keepOthers, cancellationToken) => extensionCommandFactory.Value.ProvideCodeLensesAsync(type, filePath, text, elements, cancellationToken, keepOthers);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider.ExecuteFactory =
				(type, lensId, menuItem, cancellationToken) => extensionCommandFactory.Value.ExecuteCodeLensAsync(type, lensId, cancellationToken, menuItem);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionCodeLensProvider.ReleaseFactory =
				(type, filePath) => extensionCommandFactory.Value.ReleaseCodeLensesAsync(type, filePath);
			ICSharpCode.SharpDevelop.Extensibility.ExternalSettingsPage.ReadFactory =
				(type, cancellationToken) => extensionCommandFactory.Value.ReadExternalSettingsAsync(type, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExternalSettingsPage.WriteFactory =
				(type, values, cancellationToken) => extensionCommandFactory.Value.WriteExternalSettingsAsync(type, values, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExternalSettingsPage.OpenBackingStoreFactory =
				type => extensionCommandFactory.Value.OpenExternalBackingStoreAsync(type, CancellationToken.None);
			ICSharpCode.SharpDevelop.Extensibility.ExternalSettingsPage.ItemActionFactory =
				(type, settingId, index, item) => extensionCommandFactory.Value.RunExternalItemActionAsync(type, settingId, index, item, CancellationToken.None);
			ICSharpCode.SharpDevelop.Extensibility.ExternalSettingsPage.ItemActionEnabledFactory =
				(type, settingId, index, item) => extensionCommandFactory.Value.IsExternalItemActionEnabledAsync(type, settingId, index, item, CancellationToken.None);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionSettingsPanel.PreviewFactory =
				(type, property, categoryId, cancellationToken) => extensionCommandFactory.Value.CreateSettingPreviewAsync(type, property, categoryId, cancellationToken);
			ICSharpCode.SharpDevelop.Extensibility.ExtensionSettingsPanel.InvokeActionFactory =
				(type, property, categoryId, index) => extensionCommandFactory.Value.InvokeSettingActionAsync(type, property, categoryId, index, CancellationToken.None);
			CommandWrapper.RegisterConditionRequerySuggestedHandler = (eh => CommandManager.RequerySuggested += eh);
			CommandWrapper.UnregisterConditionRequerySuggestedHandler = (eh => CommandManager.RequerySuggested -= eh);
			StringParser.RegisterStringTagProvider(new SharpDevelopStringTagProvider());
			StringParser.RegisterStringTagProvider(ICSharpCode.Core.Presentation.ShortcutTagProvider.Prefix, new ICSharpCode.Core.Presentation.ShortcutTagProvider());
			
			// Must be registered before startup.RunInitialization() below: that call runs every
			// addin's Autostart command (e.g. GitAddIn's RegisterEventsCommand), and
			// RegisterEventsCommand.Run() looks this service up via SD.GetService<...>() to
			// register its Project Browser overlay provider. Registering it after
			// RunInitialization() (as the other core services below still are) meant
			// SD.GetService<IProjectBrowserOverlayService>() always returned null during
			// autostart, so the Git overlay provider silently never got registered and Project
			// Browser file status icons never appeared, no matter what GitStatusCache reported.
			if (SD.Services.GetService(typeof(IProjectBrowserOverlayService)) == null) {
				SD.Services.AddService(typeof(IProjectBrowserOverlayService), new ProjectBrowserOverlayService());
			}
			if (SD.Services.GetService(typeof(IFontService)) == null) {
				SD.Services.AddService(typeof(IFontService), new FontService());
			}

			LoggingService.Info("Looking for AddIns...");
			ICSharpCode.Core.StartupProgress.Report("Looking for add-ins\u2026");
			foreach (string file in properties.addInFiles) {
				startup.AddAddInFile(file);
			}
			foreach (string dir in properties.addInDirectories) {
				startup.AddAddInsFromDirectory(dir);
			}
			
			if (properties.AllowAddInConfigurationAndExternalAddIns) {
				startup.ConfigureExternalAddIns(Path.Combine(configDirectory, "AddIns.xml"));
			}
			if (properties.AllowUserAddIns) {
				startup.ConfigureUserAddIns(Path.Combine(configDirectory, "AddInInstallTemp"),
					Path.Combine(configDirectory, "AddIns"));
			}
			
			LoggingService.Info("Loading AddInTree...");
			ICSharpCode.Core.StartupProgress.Report("Loading add-in tree\u2026");
			startup.RunInitialization();
			// Before any solution opens: MSBuild SDKs the add-ins ship (Sdks/<Name>/Sdk beside a manifest).
			if (ShellProduct.SupportsProjects)
				ICSharpCode.SharpDevelop.Project.AddInMSBuildSdks.Publish(SD.AddInTree.AddIns);
			ICSharpCode.SharpDevelop.NuGet.NuGetSignatureCheck.Apply();

			if (SD.Services.GetService(typeof(IParserService)) == null) {
				SD.Services.AddService(typeof(IParserService), new LanguageServiceParserAdapter());
			}
			if (SD.Services.GetService(typeof(IProjectService)) == null) {
				SD.Services.AddService(typeof(IProjectService), new SDProjectService());
			}
			if (SD.Services.GetService(typeof(IDisplayBindingService)) == null) {
				SD.Services.AddService(typeof(IDisplayBindingService), new DisplayBindingService());
			}
			if (SD.Services.GetService(typeof(IFileService)) == null) {
				SD.Services.AddService(typeof(IFileService), new Workbench.FileService());
			}
			if (SD.Services.GetService(typeof(IBuildService)) == null) {
				SD.Services.AddService(typeof(IBuildService), new BuildService());
			}
			if (SD.Services.GetService(typeof(IBookmarkManager)) == null) {
				SD.Services.AddService(typeof(IBookmarkManager), new BookmarkManager());
			}
			if (SD.Services.GetService(typeof(IUIService)) == null) {
				SD.Services.AddService(typeof(IUIService), new UIService());
			}
			if (SD.Services.GetService(typeof(IShutdownService)) == null) {
				SD.Services.AddService(typeof(IShutdownService), new ShutdownService());
			}
			if (SD.Services.GetService(typeof(IClipboard)) == null) {
				SD.Services.AddService(typeof(IClipboard), new ClipboardWrapper());
			}
			if (SD.Services.GetService(typeof(IProjectBrowserController)) == null) {
				SD.Services.AddService(typeof(IProjectBrowserController), new ProjectBrowserController());
			}

			// AssemblyParserService (real Mono.Cecil-based assembly parsing) is out of MVP scope
			// (MVP policy 1: no Mono.Cecil submodule) - DomPersistencePath is simply not configured here.

			// Register events to marshal back
			SD.BuildService.BuildStarted   += delegate { this.callback.StartBuild(); };
			SD.BuildService.BuildFinished  += delegate { this.callback.EndBuild(); };
			MessageBus<SolutionOpenedMessageEventArgs>.Subscribers += OnSolutionOpenedMessage;
			MessageBus<SolutionClosedMessageEventArgs>.Subscribers += OnSolutionClosedMessage;
			FileUtility.FileLoaded += delegate(object sender, FileNameEventArgs e) { this.callback.FileLoaded(e.FileName); };
			FileUtility.FileSaved  += delegate(object sender, FileNameEventArgs e) { this.callback.FileSaved(e.FileName); };
			
			LoggingService.Info("InitSharpDevelop finished");
			PerfTimeline.Mark(PerfTimeline.Startup, "core-initialized");
			ICSharpCode.Core.StartupProgress.Report(ShellProduct.DisplayName + " core ready");
		}
		#endregion
		
		#region Initialize and run Workbench
		// The message bus holds subscribers weakly, so the target has to be a long-lived object;
		// these are instance methods on CallHelper for exactly that reason.
		void OnSolutionOpenedMessage(object? sender, SolutionOpenedMessageEventArgs e)
			=> this.callback.SolutionLoaded();

		void OnSolutionClosedMessage(object? sender, SolutionClosedMessageEventArgs e)
			=> this.callback.SolutionClosed();

		public void RunWorkbench(WorkbenchSettings settings)
		{
			if (settings.RunOnNewThread) {
				Thread t = new Thread(RunWorkbenchInternal);
				t.SetApartmentState(ApartmentState.STA);
				t.Name = "SDmain";
				t.Start(settings);
			} else {
				RunWorkbenchInternal(settings);
			}
		}
		
		[SuppressMessage("Microsoft.Design", "CA1031:DoNotCatchGeneralExceptionTypes")]
		void RunWorkbenchInternal(object settings)
		{
			WorkbenchSettings wbSettings = (WorkbenchSettings)settings;
			
			WorkbenchStartup wbc = new WorkbenchStartup();
			LoggingService.Info("Initializing workbench...");
			PerfTimeline.Mark(PerfTimeline.Startup, "workbench-initializing");
			wbc.InitializeWorkbench();
			PerfTimeline.Mark(PerfTimeline.Startup, "workbench-initialized");
			
			RunWorkbenchInitializedCommands();
			PerfTimeline.Mark(PerfTimeline.Startup, "workbench-initialized-commands-done");
			
			LoggingService.Info("Starting workbench...");
			Exception exception = null;
			bool unloaded = false;
			void Unload()
			{
				if (unloaded) return;
				unloaded = true;
				LoggingService.Info("Unloading services...");
				try {
					// Here, after the window has closed: with a loop that somebody else owns, WorkbenchStartup.Run returned long ago.
					WorkbenchStartup.StoreWindowPlace((WpfWorkbench)SD.Workbench);
				} catch (Exception ex) {
					LoggingService.Warn("Could not store the place of the main window.", ex);
				}
				try {
					// see IShutdownService.Shutdown for a description of the shut down procedure
					WorkbenchSingleton.OnWorkbenchUnloaded();
					var propertyService = SD.PropertyService;
					var shutdownService = (ShutdownService)SD.ShutdownService;
					shutdownService.WaitForBackgroundTasks();
					((IDisposable)SD.Services).Dispose(); // dispose all services
					propertyService.Save();
				} catch (Exception ex) {
					LoggingService.Warn("Exception during unloading", ex);
					if (exception == null) {
						exception = ex;
					}
				}
			}
			// finally start the workbench.
			try {
				callback.BeforeRunWorkbench();
				((ShutdownService)SD.ShutdownService).WatchSettings();
				if (WorkbenchStartup.ExternalRunLoop) {
					// The startup splash owns the run loop: WorkbenchStartup.Run only reveals the
					// workbench window and returns (app.Run can only be called once), so the unload
					// and the closed notification belong to that loop's exit instead of the finally.
					if (System.Windows.Application.Current != null)
						System.Windows.Application.Current.Exit += (_, _) => {
							Unload();
							LoggingService.Info("Finished running workbench.");
							callback.WorkbenchClosed();
						};
					wbc.Run(wbSettings.InitialFileList);
				} else if (Debugger.IsAttached) {
					wbc.Run(wbSettings.InitialFileList);
				} else {
					try {
						wbc.Run(wbSettings.InitialFileList);
					} catch (Exception ex) {
						exception = ex;
					}
				}
			} finally {
				if (!WorkbenchStartup.ExternalRunLoop)
					Unload();
			}
			if (WorkbenchStartup.ExternalRunLoop)
				return; // reported from the loop owner's exit handler above
			LoggingService.Info("Finished running workbench.");
			callback.WorkbenchClosed();
			if (exception != null) {
				const string errorText = "Unhandled exception terminated the workbench";
				LoggingService.Fatal(exception);
				if (useSharpDevelopErrorHandler) {
					ExceptionBox.ShowErrorBox(exception, errorText);
				} else {
					throw new RunWorkbenchException(errorText, exception);
				}
			}
		}
		
		void RunWorkbenchInitializedCommands()
		{
			foreach (ICommand command in AddInTree.BuildItems<ICommand>("/SharpDevelop/Workbench/AutostartAfterWorkbenchInitialized", null, false)) {
				try {
					command.Execute(null);
				} catch (Exception ex) {
					// allow startup to continue if some commands fail
					SD.MessageService.ShowException(ex);
				}
			}
		}
		#endregion
		
		public List<Document> OpenDocuments {
			get {
				List<Document> l = new List<Document>();
				SD.MainThread.InvokeIfRequired(() => GetOpenDocuments(l));
				return l;
			}
		}
		void GetOpenDocuments(List<Document> l)
		{
			foreach (IViewContent vc in SD.Workbench.ViewContentCollection) {
				Document d = Document.FromWindow(vc);
				if (d != null) {
					l.Add(d);
				}
			}
		}
		
		/// <summary>
		/// Opens the document with the specified file name.
		/// </summary>
		public Document OpenDocument(string fileName)
		{
			return SD.MainThread.InvokeIfRequired(() => OpenDocumentInternal(fileName));
		}
		
		Document OpenDocumentInternal(string fileName)
		{
			return Document.FromWindow(SD.FileService.OpenFile(FileName.Create(fileName)));
		}
		
		public void OpenProject(string fileName)
		{
			SD.MainThread.InvokeIfRequired(() => SD.ProjectService.OpenSolutionOrProject(FileName.Create(fileName)));
		}
		
		public bool IsSolutionOrProject(string fileName)
		{
			return SD.ProjectService.IsSolutionOrProjectFile(FileName.Create(fileName));
		}
		
		public bool CloseWorkbench(bool force)
		{
			return SD.MainThread.InvokeIfRequired(() => CloseWorkbenchInternal(force));
		}
		bool CloseWorkbenchInternal(bool force)
		{
			foreach (IWorkbenchWindow window in SD.Workbench.WorkbenchWindowCollection.ToArray()) {
				if (!window.CloseWindow(force))
					return false;
			}
			SD.Workbench.MainWindow.Close();
			return true;
		}
		
		[SuppressMessage("Microsoft.Performance", "CA1822:MarkMembersAsStatic", Justification = "needs to be run in correct AppDomain")]
		public void KillWorkbench()
		{
			Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
		}
		
		public bool WorkbenchVisible {
			get {
				return SD.MainThread.InvokeIfRequired<bool>(GetWorkbenchVisibleInternal);
			}
			set {
				SD.MainThread.InvokeIfRequired(() => SetWorkbenchVisibleInternal(value));
			}
		}
		bool GetWorkbenchVisibleInternal()
		{
			return SD.Workbench.MainWindow.Visibility == Visibility.Visible;
		}
		void SetWorkbenchVisibleInternal(bool value)
		{
			SD.Workbench.MainWindow.Visibility = value ? Visibility.Visible : Visibility.Hidden;
		}
	}
}
