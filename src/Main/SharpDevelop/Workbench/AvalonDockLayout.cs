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
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using AvalonDock;
using AvalonDock.Controls;
using AvalonDock.Layout;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.ViewModels;
using ICSharpCode.ILSpy.ViewModels;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Workbench layout using the AvalonDock library.
	/// </summary>
	sealed class AvalonDockLayout : IWorkbenchLayout
	{
		WpfWorkbench workbench;
		DockingManager dockingManager = new DockingManager();
		DockWorkspace dockWorkspace;
		List<IWorkbenchWindow> workbenchWindows = new List<IWorkbenchWindow>();
		internal bool Busy;
		
		public WpfWorkbench Workbench {
			get { return workbench; }
		}
		
		public DockingManager DockingManager {
			get { return dockingManager; }
		}
		
		public AvalonDockLayout()
		{
			IdeThemeService.Attach(dockingManager);
			MacWindowGlass.AttachDockingManager(dockingManager);
			dockWorkspace = new DockWorkspace(dockingManager);
			ConfigureDockingManagerForWorkspace();
			ApplyDocumentTabOptions();
			SD.PropertyService.PropertyChanged += OnPropertyServicePropertyChanged;
			dockingManager.ActiveContentChanged += dockingManager_ActiveContentChanged;
			dockingManager.DocumentClosing += dockingManager_DocumentClosing;
			dockingManager.Loaded += dockingManager_Loaded;
		}
		
		// A close the docking layout starts on its own (it closes the previous preview tab when another document
		// becomes the preview) does not go through the tab's bound CloseCommand: it would remove the tab while the
		// workbench window, its view contents and the open file lived on. Close the window the workbench's way
		// instead; if that is refused the tab stays, and the layout keeps it as an ordinary tab.
		void dockingManager_DocumentClosing(object sender, DocumentClosingEventArgs e)
		{
			if (e.Document.Content is AvalonWorkbenchWindow window) {
				e.Cancel = true;
				window.CloseWindow(false);
			}
		}

		void OnPropertyServicePropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName != null && e.PropertyName.StartsWith(DocumentTabOptions.PropertyPrefix, StringComparison.Ordinal))
				ApplyDocumentTabOptions();
		}

		// The tab options of Tools > Options > General > Visual Style; they apply to open tabs at once.
		void ApplyDocumentTabOptions()
		{
			dockingManager.DocumentTabsPlacement = DocumentTabOptions.Placement;
			dockingManager.DocumentPinnedTabsInSeparateRow = DocumentTabOptions.PinnedTabsInSeparateRow;
			dockingManager.ShowPinButtonOnUnpinnedDocumentTabs = DocumentTabOptions.ShowPinButtonOnUnpinnedTabs;
			dockingManager.DocumentTabsWrap = DocumentTabOptions.WrapTabs;
			dockingManager.ShowCloseButtonOnDocumentTabs = DocumentTabOptions.ShowCloseButton;
			dockingManager.BoldSelectedDocumentTabs = DocumentTabOptions.BoldSelectedTab;
			int minWidth = DocumentTabOptions.MinTabWidth, maxWidth = DocumentTabOptions.MaxTabWidth;
			// The maximum first, without a limit, so that no order of the two assignments has the minimum above it.
			dockingManager.DocumentTabMaxWidth = double.PositiveInfinity;
			dockingManager.DocumentTabMinWidth = minWidth;
			if (maxWidth > 0 && maxWidth >= minWidth)
				dockingManager.DocumentTabMaxWidth = maxWidth;
			dockingManager.DocumentTabListSort = DocumentTabOptions.SortTabListByName ? DocumentTabListSort.Alphabetical : DocumentTabListSort.None;
			dockingManager.GroupDocumentTabList = DocumentTabOptions.GroupTabListByProject;
			UpdateDocumentTabMarks();
		}

		// Which project a document belongs to decides its tab's group and, by option, its color.
		void UpdateDocumentTabMarks()
		{
			if (workbench == null)
				return;
			foreach (AvalonWorkbenchWindow window in workbench.WorkbenchWindowCollection.OfType<AvalonWorkbenchWindow>())
				window.UpdateTabMarks();
		}

		void OnProjectsChanged(object sender, EventArgs e)
		{
			UpdateDocumentTabMarks();
		}

		// Raised on the thread that opened or closed the project.
		void OnReadOnlyProjectsChanged(object sender, EventArgs e)
		{
			SD.MainThread.InvokeAsyncAndForget(UpdateDocumentTabMarks);
		}

		void OnThemeChanged(object sender, string theme)
		{
			UpdateDocumentTabMarks();
		}

		#if DEBUG
		internal void WriteState(TextWriter output)
		{
			output.WriteLine("AvalonDock: ActiveContent = " + WpfWorkbench.GetElementName(dockingManager.ActiveContent));
		}
		#endif
		
		void dockingManager_Loaded(object sender, RoutedEventArgs e)
		{
			PerfTimeline.Mark(PerfTimeline.Startup, "layout-loaded");
			// LoadConfiguration doesn't do anything until the docking manager is loaded,
			// so we have to load the configuration now
			LoggingService.Info("dockingManager_Loaded");
			LoadConfiguration();
			EnsureFloatingWindowsLocations();
		}
		
		void EnsureFloatingWindowsLocations()
		{
			foreach (var window in dockingManager.FloatingWindows) {
				FormLocationHelper.Place(window, new Rect(window.Left, window.Top, window.Width, window.Height), resize: false);
			}
		}
		
		void dockingManager_ActiveContentChanged(object sender, EventArgs e)
		{
			WpfWorkbench.FocusDebug("AvalonDock: ActiveContent changed to {0}", WpfWorkbench.GetElementName(dockingManager.ActiveContent));
			if (ActiveContentChanged != null)
				ActiveContentChanged(this, e);
			if (ActiveWorkbenchWindowChanged != null)
				ActiveWorkbenchWindowChanged(this, e);
			CommandManager.InvalidateRequerySuggested();
		}
		
		public event EventHandler ActiveWorkbenchWindowChanged;
		
		public IWorkbenchWindow ActiveWorkbenchWindow {
			get {
				return dockWorkspace.ActiveDocument;
			}
		}
		
		public event EventHandler ActiveContentChanged;
		
		public IServiceProvider ActiveContent {
			get {
				object activeContent = dockingManager.ActiveContent;
				if (activeContent is PadPaneModel pane)
					return pane.Pad;
				AvalonWorkbenchWindow window = activeContent as AvalonWorkbenchWindow;
				if (window != null)
					return window.ActiveViewContent;
				return null;
			}
		}

		public object ActiveDockContent {
			get {
				return dockingManager.ActiveContent;
			}
		}
		
		public IList<IWorkbenchWindow> WorkbenchWindows {
			get {
				return workbenchWindows.AsReadOnly();
			}
		}
		
		public void Attach(IWorkbench workbench)
		{
			if (this.workbench != null)
				throw new InvalidOperationException("Can attach only once!");
			this.workbench = (WpfWorkbench)workbench;
			this.workbench.mainContent.Content = dockingManager;
			CommandManager.AddCanExecuteHandler(this.workbench, OnCanExecuteRoutedCommand);
			CommandManager.AddExecutedHandler(this.workbench, OnExecuteRoutedCommand);
			Busy = true;
			try {
				// The panes are docked when the workspace is bound below; one beside another pad after that pad.
				foreach (PadDescriptor pd in workbench.PadContentCollection.OrderBy(pd => pd.DockedTo != null))
					FindToolPane(pd);
			} finally {
				Busy = false;
			}
			PerfTimeline.Mark(PerfTimeline.Startup, "attach-pads-shown");
			dockWorkspace.InitializeLayout();
			PerfTimeline.Mark(PerfTimeline.Startup, "attach-layout-initialized");
			LoadConfiguration();
			PerfTimeline.Mark(PerfTimeline.Startup, "attach-configuration-loaded");
			dockWorkspace.BindSources();
			PerfTimeline.Mark(PerfTimeline.Startup, "attach-sources-bound");
			EnsureFloatingWindowsLocations();
			SD.ResourceService.LanguageChanged += OnLanguageChanged;
			SD.ProjectService.CurrentSolutionChanged += OnProjectsChanged;
			SD.ProjectService.ProjectItemAdded += OnProjectsChanged;
			SD.ProjectService.ProjectItemRemoved += OnProjectsChanged;
			ReadOnlyProjects.Changed += OnReadOnlyProjectsChanged;
			IdeThemeService.ThemeChanged += OnThemeChanged;
		}

		// Migrated pads are ToolPaneModels whose Title (bound to the tab header) is resolved once in
		// each model's constructor. Re-resolve it from the pad's codon title (a ${res:...} string)
		// so pad headers follow a UI language switch instead of waiting for a restart.
		void OnLanguageChanged(object sender, EventArgs e)
		{
			dockWorkspace.LocalizeMenus();
			foreach (var pane in dockWorkspace.ToolPanes) {
				if (pane.LegacyPadClass == null)
					continue;
				if (pane is PadPaneModel pad) {
					pad.UpdateTitle();
					continue;
				}
				if (pane.TitleResourceKey != null) {
					pane.Title = ResourceService.GetString(pane.TitleResourceKey);
					continue;
				}
				var descriptor = workbench.PadContentCollection.FirstOrDefault(pd => pd.Class == pane.LegacyPadClass);
				if (descriptor != null)
					pane.Title = descriptor.Title;
			}
		}

		public void Detach()
		{
			SD.ResourceService.LanguageChanged -= OnLanguageChanged;
			SD.ProjectService.CurrentSolutionChanged -= OnProjectsChanged;
			SD.ProjectService.ProjectItemAdded -= OnProjectsChanged;
			SD.ProjectService.ProjectItemRemoved -= OnProjectsChanged;
			ReadOnlyProjects.Changed -= OnReadOnlyProjectsChanged;
			IdeThemeService.ThemeChanged -= OnThemeChanged;
			SD.PropertyService.PropertyChanged -= OnPropertyServicePropertyChanged;
			StoreConfiguration();
			this.workbench.mainContent.Content = null;
			CommandManager.RemoveCanExecuteHandler(this.workbench, OnCanExecuteRoutedCommand);
			CommandManager.RemoveExecutedHandler(this.workbench, OnExecuteRoutedCommand);
		}

		bool isInNestedCanExecute;

		// Custom command routing:
		// if the command isn't handled on the current focus, try to execute it on the focus inside the active workbench window
		void OnCanExecuteRoutedCommand(object sender, CanExecuteRoutedEventArgs e)
		{
			workbench.VerifyAccess();
			RoutedCommand routedCommand = e.Command as RoutedCommand;
			AvalonWorkbenchWindow workbenchWindow = ActiveWorkbenchWindow as AvalonWorkbenchWindow;
			if (!e.Handled && routedCommand != null && workbenchWindow != null && !isInNestedCanExecute) {
				IInputElement target = workbenchWindow.GetCommandTarget();
				if (target != null && target != e.OriginalSource) {
					isInNestedCanExecute = true;
					try {
						e.CanExecute = routedCommand.CanExecute(e.Parameter, target);
					} finally {
						isInNestedCanExecute = false;
					}
					e.Handled = true;
				}
			}
		}

		bool isInNestedExecute;
		
		void OnExecuteRoutedCommand(object sender, ExecutedRoutedEventArgs e)
		{
			workbench.VerifyAccess();
			RoutedCommand routedCommand = e.Command as RoutedCommand;
			AvalonWorkbenchWindow workbenchWindow = ActiveWorkbenchWindow as AvalonWorkbenchWindow;
			if (!e.Handled && routedCommand != null && workbenchWindow != null && !isInNestedExecute) {
				IInputElement target = workbenchWindow.GetCommandTarget();
				if (target != null && target != e.OriginalSource) {
					isInNestedExecute = true;
					try {
						routedCommand.Execute(e.Parameter, target);
					} finally {
						isInNestedExecute = false;
					}
					e.Handled = true;
				}
			}
		}
		
		/// <summary>Whether the pad's anchorable is in a floating window; null when the layout has none for it.</summary>
		internal bool? IsPadFloating(PadDescriptor padDescriptor) => dockWorkspace.FindAnchorable(FindToolPane(padDescriptor))?.IsFloating;

		/// <summary>The size of the floating window that shows the pad; null when it is not in one.</summary>
		internal Size? PadFloatingSize(PadDescriptor padDescriptor)
		{
			var floatingWindow = dockWorkspace.FindAnchorable(FindToolPane(padDescriptor))?.FindParent<LayoutFloatingWindow>();
			var window = floatingWindow == null ? null : dockingManager.FloatingWindows.FirstOrDefault(w => w.Model == floatingWindow);
			return window == null ? null : new Size(window.ActualWidth, window.ActualHeight);
		}

		/// <summary>Shows the pad; one that was just added is docked as its default position says, which may be hidden.</summary>
		public void ShowPad(PadDescriptor padDescriptor)
		{
			bool isNew = dockWorkspace.ToolPanes.All(p => p.LegacyPadClass != padDescriptor.Class);
			ToolPaneModel pane = FindToolPane(padDescriptor);
			if (!isNew || pane is not PadPaneModel)
				dockWorkspace.ShowToolPane(pane.ContentId);
		}

		public void ActivatePad(PadDescriptor padDescriptor) => dockWorkspace.ShowToolPane(FindToolPane(padDescriptor).ContentId);

		public void BringPadForward(PadDescriptor padDescriptor) => dockWorkspace.BringForward(FindToolPane(padDescriptor));

		public void HidePad(PadDescriptor padDescriptor) => dockWorkspace.Remove(FindToolPane(padDescriptor));

		public void UnloadPad(PadDescriptor padDescriptor)
		{
			ToolPaneModel pane = FindToolPane(padDescriptor);
			dockWorkspace.RemoveToolPane(pane);
			(pane as IDisposable)?.Dispose();
		}

		public bool IsVisible(PadDescriptor padDescriptor) => FindToolPane(padDescriptor).IsVisible;

		public IWorkbenchWindow ShowView(IViewContent content, bool switchToOpenedView)
		{
			AvalonWorkbenchWindow window = new AvalonWorkbenchWindow(this);
			workbenchWindows.Add(window);
			window.ViewContents.Add(content);
			window.ViewContents.AddRange(content.SecondaryViewContents);
			dockWorkspace.AddDocument(window, switchToOpenedView);
			window.Closed += window_Closed;
			return window;
		}
		
		/// <summary>After a document was opened, closed or got another name: others of the same name show their folder, or no longer.</summary>
		internal void UpdateDocumentTitles()
		{
			var windows = workbenchWindows.OfType<AvalonWorkbenchWindow>().Where(window => window.Document.Name != null).ToList();
			var titles = DocumentTitles.Of(windows.Select(window => window.Document).ToList());
			for (int i = 0; i < windows.Count; i++)
				windows[i].ShowTitle(titles[i]);
		}

		void window_Closed(object sender, EventArgs e)
		{
			workbenchWindows.Remove((IWorkbenchWindow)sender);
			UpdateDocumentTitles();
			// While a pad is active the docking layer has nothing to tell: the pad stays the active one.
			if (workbench.ForgetClosedWindow((IWorkbenchWindow)sender))
				// Later, because several windows can close one after the other.
				_ = dockingManager.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => workbench?.FollowWindow(DocumentAfterClosing.InFront(dockingManager) as IWorkbenchWindow)));
		}

		internal void RemoveDocument(AvalonWorkbenchWindow window)
		{
			dockWorkspace.RemoveDocument(window);
		}
		
		public void LoadSwitchedConfiguration(bool keepOpenPads)
		{
			var open = dockWorkspace.ToolPanes.Where(pane => pane.IsVisible).ToList();
			ToolPaneModel walkthroughs = FrontWalkthroughs();
			LoadConfiguration();
			if (!dockingManager.IsLoaded)
				return;
			if (keepOpenPads)
				dockWorkspace.ReopenToolPanes(open);
			if (walkthroughs != null)
				dockWorkspace.BringForward(walkthroughs);
		}

		/// <summary>The Walkthroughs pad when the user reads it: a step can be to change the layout.</summary>
		ToolPaneModel FrontWalkthroughs() => dockWorkspace.ToolPanes.FirstOrDefault(pane => pane.IsVisible && pane.LegacyPadClass == typeof(WalkthroughPad).FullName
			&& dockWorkspace.FindAnchorable(pane) is { IsHidden: false, IsSelected: true });

		void ReplaceLayout(Action load, bool keepWalkthroughs)
		{
			ToolPaneModel walkthroughs = keepWalkthroughs ? FrontWalkthroughs() : null;
			LoadLayouts(load);
			if (walkthroughs != null && dockingManager.IsLoaded) {
				dockWorkspace.ReopenToolPanes([walkthroughs]);
				dockWorkspace.BringForward(walkthroughs);
			}
			StoreConfiguration();
		}

		public void SaveLayout(string fileName) => dockWorkspace.SaveLayout(fileName);

		static ReplacedArrangements Replaced => new ReplacedArrangements(Path.Combine(LayoutConfiguration.ConfigLayoutPath, "replaced"));

		public void ApplyLayout(string fileName, bool keepWalkthroughs)
		{
			// The Debug layout cannot be chosen, so nothing could bring its arrangement back.
			if (dockingManager.IsLoaded && LayoutConfiguration.CurrentLayout is { IsDebugLayout: false } current) {
				try {
					Replaced.Keep(current.FileName, dockWorkspace.SaveLayout);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					LoggingService.Warn("Could not keep the arrangement of the layout " + current.Name, ex);
				}
			}
			ReplaceLayout(() => dockWorkspace.RestoreLayout(fileName, _ => false), keepWalkthroughs);
		}

		public void BringBackReplacedLayout()
		{
			if (!dockingManager.IsLoaded || LayoutConfiguration.CurrentLayout is not { } current || Replaced.Find(current.FileName) is not { } fileName)
				return;
			ReplaceLayout(() => dockWorkspace.RestoreLayout(fileName, dockWorkspace.IsVisibleByDefault), keepWalkthroughs: true);
			ForgetReplacedLayout();
		}

		public void ResetLayout()
		{
			ReplaceLayout(() => dockWorkspace.RestoreLayout(LayoutConfiguration.CurrentLayoutTemplateFileName, dockWorkspace.IsVisibleByDefault, keepDocuments: false), keepWalkthroughs: true);
			ForgetReplacedLayout();
		}

		static void ForgetReplacedLayout()
		{
			try {
				if (LayoutConfiguration.CurrentLayout is { } current)
					Replaced.Forget(current.FileName);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				LoggingService.Warn("Could not delete the replaced arrangement", ex);
			}
		}

		public void LoadConfiguration() => LoadLayouts(TryLoadConfiguration);

		void LoadLayouts(Action load)
		{
			if (!dockingManager.IsLoaded)
				return;
			Busy = true;
			try {
				load();
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
				// ignore errors loading configuration
			} finally {
				Busy = false;
			}
			foreach (PadPaneModel pane in dockWorkspace.ToolPanes.OfType<PadPaneModel>().ToList()) {
				if (pane.IsVisible && dockWorkspace.FindAnchorable(pane) is { } anchorable)
					pane.Place(anchorable);
				pane.LoadPadIfVisible();
			}
		}
		
		void TryLoadConfiguration()
		{
			if (File.Exists(LayoutConfiguration.CurrentLayoutFileName)) {
				try {
					// It names every pane there was when it was saved, hidden ones too. A pane it does not name came later: an
					// add-in that was installed since may show its pad, but a pane another layout opened (ILSpy's) stays there.
					LoadLayout(LayoutConfiguration.CurrentLayoutFileName, dockWorkspace.IsVisibleByDefault);
					return;
				} catch (Exception ex) {
					// Written by another version of AvalonDock, or damaged: load the template instead.
					LoggingService.Warn("Could not load the layout file " + LayoutConfiguration.CurrentLayoutFileName, ex);
				}
			}
			if (File.Exists(LayoutConfiguration.CurrentLayoutTemplateFileName)) {
				LoadLayout(LayoutConfiguration.CurrentLayoutTemplateFileName, null);
			}
		}
		
		void LoadLayout(string fileName, Func<ToolPaneModel, bool> visibleWhenAbsent)
		{
			LoggingService.Info("Loading layout file: " + fileName);
			// Re-enabled (doc/technotes/ilspy.md "Phased implementation plan" Phase 2, 2026-08-02).
			// DockWorkspace.RestoreLayout's LayoutSerializationCallback already skips (Cancel=true,
			// no exception) any serialized LayoutAnchorable whose ContentId isn't a pane of the workspace. The real reason this was disabled is that the shipped
			// data/layouts/*.xml template files were stale AvalonDock 1.x-schema XML, incompatible
			// with XmlLayoutSerializer's modern schema - regenerated as part of this change (see
			// the templates themselves for provenance).

			dockWorkspace.RestoreLayout(fileName, visibleWhenAbsent);

			// Showing a layout for the first time, from its template, is an INCREMENTAL operation (doc/technotes/ilspy.md "Legacy pad
			// migration", 2026-08-09): it must open and surface the panes the layout names, but
			// must NOT close panes that were already open (e.g. switching to the "Debug" layout
			// for a debug session shouldn't evict pads the user had open). Panes not named in the
			// restored layout are re-docked by the AnchorablesSource import that follows
			// RestoreLayout - DockWorkspace.BeforeInsertAnchorable sends them to their
			// ToolPaneModel.PreferredDockSide (and into the Hidden area when IsVisible is false),
			// the same "initial dock" treatment a freshly-enabled pad gets, instead of the
			// default "land in front of whatever is active" placement the eviction used to be
			// there to undo.
			// NOTE: the previous behavior ("a named layout shows exactly the panes it contains")
			// evicted non-layout panes from ToolPanes entirely, which is what made a debug
			// session's layout switch *close* pads the user had open (the reported bug this
			// change fixes).
		}

		// ReadAnchorableContentIds removed with the eviction it served (2026-08-09): a layout
		// switch is incremental - panes not named in the restored layout stay docked at their
		// PreferredDockSide instead of being removed from ToolPanes.

		
		public void StoreConfiguration()
		{
			// Symmetric with LoadConfiguration's own "doesn't do anything until the docking
			// manager is loaded" guard (see dockingManager_Loaded) - without it, switching layouts
			// (LayoutConfiguration.CurrentLayoutName's setter) before the docking
			// manager's first Loaded event has fired persists whatever ad-hoc arrangement
			// AvalonDock's default insertion strategy produced for the newly-registered panes
			// (e.g. an addin's onActivating adding its panes reactively via the AnchorablesSource
			// binding) - not the layout's real template. Once that gets written to disk, it's
			// self-reinforcing: the *next* LoadConfiguration (the one dockingManager_Loaded
			// actually runs once IsLoaded becomes true) faithfully restores exactly that broken
			// file instead of ever reaching the addin's clean template, and every later save just
			// re-persists it (doc/technotes/ilspy.md, "the layout gets lost" - measured directly:
			// opening an assembly right after startup, before the docking manager had rendered
			// once, permanently corrupted the saved "ILSpy" layout to tab all three ILSpy pads
			// into the pre-existing Properties/Projects pane instead of their own LeftPane/
			// TopPane/BottomPane groups).
			if (!dockingManager.IsLoaded)
				return;
			try {
				LayoutConfiguration current = LayoutConfiguration.CurrentLayout;
				if (current != null && !current.ReadOnly) {
					string configPath = LayoutConfiguration.ConfigLayoutPath;
					Directory.CreateDirectory(configPath);
					string fileName = Path.Combine(configPath, current.FileName);
					LoggingService.Info("Saving layout file: " + fileName);
					dockWorkspace.SaveLayout(fileName);
				}
			} catch (Exception e) {
				SD.MessageService.ShowException(e);
			}
		}
		
		public void SwitchLayout(string layoutName)
		{
			StoreConfiguration();
			LayoutConfiguration.CurrentLayoutName = layoutName;
		}

		void ConfigureDockingManagerForWorkspace()
		{
			dockingManager.LayoutItemContainerStyleSelector = new PaneStyleSelector {
				ToolPaneStyle = CreateToolPaneStyle(),
				TabPageStyle = CreateDocumentPaneStyle()
			};

			var toolPaneTemplate = new DataTemplate(typeof(ToolPaneModel));
			var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
			presenter.SetBinding(ContentPresenter.ContentProperty, new Binding(nameof(ToolPaneModel.Content)));
			toolPaneTemplate.VisualTree = presenter;
			dockingManager.Resources.Add(new DataTemplateKey(typeof(ToolPaneModel)), toolPaneTemplate);

			dockingManager.DocumentHeaderTemplate = CreateDocumentHeaderTemplate();

			var documentTemplate = new DataTemplate(typeof(AvalonWorkbenchWindow));
			var documentPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
			documentPresenter.SetBinding(ContentPresenter.ContentProperty, new Binding(nameof(AvalonWorkbenchWindow.Content)));
			documentTemplate.VisualTree = documentPresenter;
			dockingManager.Resources.Add(new DataTemplateKey(typeof(AvalonWorkbenchWindow)), documentTemplate);
		}

		// The theme's own template shows the title alone; this one puts the icon before it when the tab has one, and a long name is cut before
		// a "[decompiled]" behind it, not that. The icon is drawn in the color of the text, which differs between a selected tab and the others.
		static DataTemplate CreateDocumentHeaderTemplate()
		{
			var icon = new FrameworkElementFactory(typeof(Image), "icon");
			icon.SetValue(FrameworkElement.WidthProperty, 14.0);
			icon.SetValue(FrameworkElement.HeightProperty, 14.0);
			icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
			icon.SetValue(DockPanel.DockProperty, Dock.Left);
			icon.SetBinding(Image.SourceProperty, new MultiBinding {
				Converter = new IconInTextColorConverter(),
				Bindings = {
					new Binding(nameof(LayoutContent.IconSource)),
					new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self },
				},
			});
			var title = new FrameworkElementFactory(typeof(TextBlock));
			title.SetBinding(TextBlock.TextProperty, new Binding(nameof(LayoutContent.Title)) { Converter = new TitlePartConverter() });
			title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			var suffix = new FrameworkElementFactory(typeof(TextBlock));
			suffix.SetBinding(TextBlock.TextProperty, new Binding(nameof(LayoutContent.Title)) { Converter = new TitlePartConverter { Suffix = true } });
			suffix.SetValue(DockPanel.DockProperty, Dock.Right);
			var panel = new FrameworkElementFactory(typeof(DockPanel));
			// In a tab that is wider than its title the suffix stays beside the name.
			panel.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
			panel.AppendChild(icon);
			panel.AppendChild(suffix);
			panel.AppendChild(title);
			var template = new DataTemplate { VisualTree = panel };
			var withoutIcon = new DataTrigger { Binding = new Binding(nameof(LayoutContent.IconSource)), Value = null };
			withoutIcon.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "icon"));
			template.Triggers.Add(withoutIcon);
			return template;
		}

		/// <summary>An icon of one color and the brush of the text beside it. Not an opacity mask: OpenAvalon does not apply one to a shape.</summary>
		sealed class IconInTextColorConverter : IMultiValueConverter
		{
			public object Convert(object[] values, Type targetType, object parameter, System.Globalization.CultureInfo culture)
				=> values is [DrawingImage { Drawing: { } drawing }, SolidColorBrush text] ? new DrawingImage(Paint(drawing, text)) : values[0] as ImageSource;

			static Drawing Paint(Drawing drawing, SolidColorBrush text)
			{
				switch (drawing) {
					case DrawingGroup group:
						var painted = new DrawingGroup { Transform = group.Transform, Opacity = group.Opacity, ClipGeometry = group.ClipGeometry };
						foreach (var child in group.Children)
							painted.Children.Add(Paint(child, text));
						return painted;
					// What is transparent only gives the icon its size.
					case GeometryDrawing { Brush: SolidColorBrush { Color.A: > 0 } brush } shape:
						return new GeometryDrawing(new SolidColorBrush(text.Color) { Opacity = brush.Opacity * brush.Color.A / 255 }, null, shape.Geometry);
					default:
						return drawing;
				}
			}

			public object[] ConvertBack(object value, Type[] targetTypes, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
		}

		sealed class TitlePartConverter : IValueConverter
		{
			public bool Suffix { get; init; }

			public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
			{
				var (name, suffix) = DecompiledDocument.SplitTitle(value as string ?? "");
				return Suffix ? suffix : name;
			}

			public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
		}

		static Style CreateToolPaneStyle()
		{
			var style = new Style(typeof(LayoutAnchorableItem));
			style.Setters.Add(new Setter(LayoutItem.TitleProperty, new Binding("Model.Title")));
			style.Setters.Add(new Setter(LayoutItem.ContentIdProperty, new Binding("Model.ContentId")));
			style.Setters.Add(new Setter(LayoutItem.IsSelectedProperty, new Binding("Model.IsSelected") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.IsActiveProperty, new Binding("Model.IsActive") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutAnchorableItem.CanHideProperty, new Binding("Model.IsCloseable")));
			style.Setters.Add(new Setter(LayoutAnchorableItem.HideCommandProperty, new Binding("Model.CloseCommand")));
			style.Setters.Add(new Setter(LayoutItem.CanCloseProperty, new Binding("Model.IsCloseable")));
			style.Setters.Add(new Setter(LayoutItem.CloseCommandProperty, new Binding("Model.CloseCommand")));
			return style;
		}

		static Style CreateDocumentPaneStyle()
		{
			var style = new Style(typeof(LayoutItem));
			style.Setters.Add(new Setter(LayoutItem.TitleProperty, new Binding("Model.Title")));
			style.Setters.Add(new Setter(LayoutItem.ContentIdProperty, new Binding("Model.ContentId")));
			style.Setters.Add(new Setter(LayoutItem.IsSelectedProperty, new Binding("Model.IsSelected") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.IsActiveProperty, new Binding("Model.IsActive") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.CloseCommandProperty, new Binding("Model.CloseCommand")));
			style.Setters.Add(new Setter(LayoutItem.CanCloseProperty, new Binding("Model.IsCloseable") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.IsPinnedProperty, new Binding("Model.IsPinned") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.IsPreviewProperty, new Binding("Model.IsPreview") { Mode = BindingMode.TwoWay }));
			style.Setters.Add(new Setter(LayoutItem.TabColorProperty, new Binding("Model.TabColor")));
			style.Setters.Add(new Setter(LayoutItem.IconSourceProperty, new Binding("Model.Icon")));
			style.Setters.Add(new Setter(LayoutItem.TabGroupProperty, new Binding("Model.TabGroup")));
			return style;
		}

		/// <summary>
		/// The docked pane that shows the pad of class <paramref name="padClass"/>; null when the pad is not docked in the layout.
		/// </summary>
		internal LayoutAnchorablePane FindPadPane(string padClass)
		{
			string mefContentId = dockWorkspace.ToolPanes.FirstOrDefault(p => p.LegacyPadClass == padClass)?.ContentId;
			return dockWorkspace.Layout.Descendents().OfType<LayoutAnchorable>()
				.Where(a => mefContentId != null && a.ContentId == mefContentId)
				.Select(a => a.Parent as LayoutAnchorablePane)
				.FirstOrDefault(p => p != null && p.FindParent<LayoutFloatingWindow>() == null);
		}

		// Generalized (doc/technotes/ilspy.md "Docking and layout replacement" item 4/item 1
		// consolidation, 2026-08-03) from a single hardcoded `padDescriptor.Class ==
		// typeof(ProjectBrowserPad).FullName -> "ProjectBrowser"` comparison into a lookup driven
		// by ToolPaneModel.LegacyPadClass, so migrating another legacy Pad to the modern model
		// needs no change here at all - just setting LegacyPadClass in the new model's
		// constructor, the same way ProjectBrowserViewModel and (now) OutlineViewModel do.
		//
		// AddIns can't be MEF parts of the App assembly (OpenDevelopMefHost.BindExports only
		// scans the App assembly), so an AddIn's migrated pad registers through
		// PadToolPaneProvider instead (doc/technotes/ilspy.md "Legacy pad migration"): resolve the
		// model lazily on first miss and register it with the workspace. The first ShowPad runs
		// inside Attach, before InitializeLayout/BindSources, so the pane is already in
		// ToolPanes when the AnchorablesSource binding attaches - exactly like a built-in pane.
		//
		// Any other pad - an extension's tool window, an old pad class - gets a PadPaneModel, so every pad is a pane of
		// the workspace and saved with the layout.
		ToolPaneModel FindToolPane(PadDescriptor padDescriptor)
		{
			var pane = dockWorkspace.ToolPanes
				.FirstOrDefault(pane => pane.LegacyPadClass == padDescriptor.Class);
			if (pane == null) {
				pane = PadToolPaneProvider.Resolve(padDescriptor.Class);
				// An extension's pad names its tool pane in its manifest (HostContribution.Pad's toolPane): registered here, on
				// first layout, since the extension's own startup runs after the layout is attached.
				if (pane == null && padDescriptor.CreateToolPane() is ToolPaneModel declared) {
					PadToolPaneProvider.Register(padDescriptor.Class, () => declared);
					pane = PadToolPaneProvider.Resolve(padDescriptor.Class);
				}
				pane ??= new PadPaneModel(this, padDescriptor);
				dockWorkspace.AddToolPane(pane);
			}
			return pane;
		}
	}
}
