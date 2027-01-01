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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Platform.MacOS;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Startup;
using ICSharpCode.SharpDevelop.WinForms;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Workbench implementation using WPF and AvalonDock.
	/// </summary>
	sealed partial class WpfWorkbench : FullScreenEnabledWindow, IWorkbench
	{
		const string mainMenuPath    = "/SharpDevelop/Workbench/MainMenu";
		const string viewContentPath = "/SharpDevelop/Workbench/Pads";
		
		public event EventHandler ActiveWorkbenchWindowChanged;
		public event EventHandler ActiveViewContentChanged;
		public event EventHandler ActiveContentChanged;
		public event EventHandler<ViewContentEventArgs> ViewOpened;
		
		internal void OnViewOpened(ViewContentEventArgs e)
		{
			if (ViewOpened != null) {
				ViewOpened(this, e);
			}
		}
		
		public event EventHandler<ViewContentEventArgs> ViewClosed;
		
		internal void OnViewClosed(ViewContentEventArgs e)
		{
			if (ViewClosed != null) {
				ViewClosed(this, e);
			}
		}
		
		public Window MainWindow { get { return this; } }


		List<PadDescriptor> padDescriptorCollection = new List<PadDescriptor>();
		SDStatusBar statusBar = new SDStatusBar();
		ToolBar[] toolBars;
		readonly ToolBarTray toolBarTray = new ToolBarTray();
		readonly ViewModels.NotificationBannerViewModel notificationBanner = new ViewModels.NotificationBannerViewModel();

		// The user's order, rows and hidden strips, kept by CommandBarCustomization and restored over the
		// preferred order at startup.
		ToolBarRows toolBarRows;
		
		public WpfWorkbench()
		{
			WindowsTitleBar.Connect();
			TextBoxMenuStyles.FollowLanguage();
			KeyboardMenuPlace.Register();
			// Integration-test runs (OpenDevelopAppFixture sets OD_TEST_MODE=1) must not steal
			// focus from the user's active app: ShowActivated=false keeps the window fully
			// rendered and the DevFlow agent fully functional, but never activates it on macOS.
			if (TestMode.IsActive)
				this.ShowActivated = false;
			SD.Services.AddService(typeof(IStatusBarService), new StatusBarService(statusBar));
			SD.Services.AddService(typeof(ViewModels.INotificationHost), notificationBanner);
			InitializeComponent();
			if (ShellProduct.Current is ShellProduct product) {
				Title = product.Name;
				if (File.Exists(product.Icon))
					Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(product.Icon));
			}
			administratorBadge.Visibility = IsRunningAsAdministrator()
				? Visibility.Visible : Visibility.Collapsed;
			languagePlace.Child = new LanguageButton();
			notificationBar.DataContext = notificationBanner;
			InitFocusTrackingEvents();
			InitWorkbenchWindowCommandBindings();
		}

		static bool IsRunningAsAdministrator()
		{
			if (!OperatingSystem.IsWindows())
				return false;

			try {
				using WindowsIdentity identity = WindowsIdentity.GetCurrent();
				return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
			} catch (Exception ex) {
				// An unavailable token must never prevent the workbench from opening.  The badge is
				// informational, so absence is safer than presenting an incorrect elevation state.
				LoggingService.Warn("Could not determine whether OpenDevelop is running as administrator.", ex);
				return false;
			}
		}

		/// <summary>
		/// Window-level ApplicationCommands routing so standard shortcuts (Ctrl+Z/Ctrl+Y) reach
		/// the active view content's <see cref="IUndoHandler"/> no matter where keyboard focus
		/// currently sits (e.g. a tool pad like the Properties pad after editing a value there).
		/// Focused controls that handle the command themselves (AvalonEdit, TextBox) consume it
		/// first, so these bindings only fire when nothing lower in the focus path handled it -
		/// the classic WorkbenchWindow behavior, restored for the WPF-only workbench.
		/// </summary>
		void InitWorkbenchWindowCommandBindings()
		{
			this.CommandBindings.Add(new CommandBinding(ApplicationCommands.Undo, ExecuteUndo, CanExecuteUndo));
			this.CommandBindings.Add(new CommandBinding(ApplicationCommands.Redo, ExecuteRedo, CanExecuteRedo));
		}

		static IUndoHandler ActiveUndoHandler()
		{
			var viewContent = SD.Workbench.ActiveViewContent;
			return viewContent == null ? null : viewContent.GetService<IUndoHandler>();
		}

		void CanExecuteUndo(object sender, CanExecuteRoutedEventArgs e)
		{
			e.CanExecute = ActiveUndoHandler()?.EnableUndo ?? false;
		}

		void ExecuteUndo(object sender, ExecutedRoutedEventArgs e)
		{
			ActiveUndoHandler()?.Undo();
		}

		void CanExecuteRedo(object sender, CanExecuteRoutedEventArgs e)
		{
			e.CanExecute = ActiveUndoHandler()?.EnableRedo ?? false;
		}

		void ExecuteRedo(object sender, ExecutedRoutedEventArgs e)
		{
			ActiveUndoHandler()?.Redo();
		}
		
		protected override void OnSourceInitialized(EventArgs e)
		{
			base.OnSourceInitialized(e);
			// validate after PresentationSource is initialized
			FormLocationHelper.Place(this, new Rect(Left, Top, Width, Height), resize: true);
			// Set WindowState after PresentationSource is initialized, because now bounds and location are properly set.
			this.WindowState = lastNonMinimizedWindowState;
		}
		
		void SetBounds(Rect bounds)
		{
			this.Left = bounds.Left;
			this.Top = bounds.Top;
			this.Width = bounds.Width;
			this.Height = bounds.Height;
		}
		
		bool macWindowIntegrationHooked;
		bool macMenuExpanded;

		/// <summary>
		/// Applies the macOS deep integration (Tools &gt; Options): a fused title bar with the traffic lights over the
		/// window content, and AppKit's native menu bar with the in-window menu collapsed. Both come from LibreWPF's
		/// MacWindow/MacMenu attached properties, so this only mirrors the persisted choice onto the window and menu,
		/// and re-applies it when the option changes. No-op off macOS.
		/// </summary>
		void ApplyMacWindowIntegration()
		{
			if (!MacWindowIntegration.IsSupported)
				return;

			MacWindowIntegration.ApplyNativeText();
			bool enabled = MacWindowIntegration.IsEnabled;
			MacWindow.SetExtendsContentIntoTitleBar(this, enabled);
			MacWindow.SetTitleBarHeight(this, enabled ? MacTitleBarHeight : double.NaN);
			// The application menu is titled with this instead of the entry assembly's name.
			MacMenu.ApplicationName = ShellProduct.DisplayName;
			if (enabled && !macMenuExpanded) {
				// Submenus are built when they first open; the native bar has no WPF popup to open, so the
				// whole tree has to exist before it is mapped or every menu would be empty. Once is enough:
				// expanding again would rebuild the items (and their key bindings) on every toggle, and the
				// per-open rebuild keeps them current afterwards.
				ICSharpCode.Core.Presentation.MenuService.ExpandSubmenus(mainMenu);
				macMenuExpanded = true;
			}
			MacMenu.SetUsesNativeMenuBar(mainMenu, enabled);
			// MacMenu collapses the in-window menu only once the native bar is installed, which is after the first
			// frame: collapse it now so it does not flash, and bring it back if the install turns out to fail.
			if (enabled) {
				mainMenu.SetCurrentValue(VisibilityProperty, Visibility.Collapsed);
				if (IsLoaded)
					Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(RestoreMainMenuWithoutNativeBar));
			} else {
				mainMenu.InvalidateProperty(VisibilityProperty);
			}
			// A fused window has no system title bar, so the window title is drawn in the strip.
			fusedTitle.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

			if (enabled)
				topStrip.Height = MacTitleBarHeight;
			else
				topStrip.ClearValue(HeightProperty);
			UpdateMacWindowCaptionInsets();

			// The material behind the window. The host adds it only to a window created with it, so this first
			// call (before the window is shown) decides whether it can appear at all; the chrome turns
			// translucent only while the host reports a material (ActualBackdrop), never on a request alone.
			MacWindow.SetBackdrop(this, MacWindowIntegration.IsBackdropEnabled ? MacBackdropFor(MacWindowIntegration.BackdropMaterial) : MacBackdrop.None);
			UpdateMacWindowAppearance();
			MacWindowGlass.AttachWindow(this, topStrip, toolBarTray, statusBar);
			UpdateMacWindowGlass();

			if (macWindowIntegrationHooked)
				return;
			macWindowIntegrationHooked = true;
			System.ComponentModel.DependencyPropertyDescriptor
				.FromProperty(MacWindow.ActualBackdropProperty, typeof(Window))
				.AddValueChanged(this, (_, _) => UpdateMacWindowGlass());
			IdeThemeService.ThemeChanged += (_, _) => UpdateMacWindowAppearance();
			// The traffic-light inset follows full screen, appearance and the style mask, and arrives after the
			// window exists; the strip must move with it or the first toolbar sits under the buttons.
			System.ComponentModel.DependencyPropertyDescriptor
				.FromProperty(MacWindow.CaptionInsetsProperty, typeof(Window))
				.AddValueChanged(this, (_, _) => UpdateMacWindowCaptionInsets());
			SD.PropertyService.PropertyChanged += (_, e) => {
				if (e.PropertyName == MacWindowIntegration.PropertyName || e.PropertyName == MacWindowIntegration.BackdropPropertyName
					|| e.PropertyName == MacWindowIntegration.BackdropMaterialPropertyName)
					ApplyMacWindowIntegration();
				else if (e.PropertyName == MacWindowIntegration.NativeTextPropertyName)
					MacWindowIntegration.ApplyNativeText();
			};
			// The bar is installed asynchronously after the window is loaded, so report once the dispatcher is idle.
			Loaded += (_, _) => Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => {
				RestoreMainMenuWithoutNativeBar();
				LoggingService.Info(
					"macOS window integration: enabled=" + MacWindowIntegration.IsEnabled
					+ " fused=" + MacWindow.GetExtendsContentIntoTitleBar(this)
					+ " nativeMenuBarActive=" + MacMenu.GetIsNativeMenuBarActive(mainMenu));
			}));
		}

		// The material follows the window's appearance, not the IDE theme: keep them the same, or a dark IDE
		// would sit on a light material under a light system appearance.
		void UpdateMacWindowAppearance()
		{
			MacWindow.SetAppearance(this, IdeThemeService.CurrentTheme == IdeThemeService.Dark ? MacAppearance.Dark : MacAppearance.Light);
		}

		// The stored names are MacBackdrop's own names for the four Windows materials.
		static MacBackdrop MacBackdropFor(string material)
		{
			return Enum.TryParse(material, out MacBackdrop backdrop) ? backdrop : MacBackdrop.MicaAlt;
		}

		void UpdateMacWindowGlass()
		{
			MacWindowGlass.SetActive(MacWindowIntegration.IsBackdropEnabled && MacWindow.GetActualBackdrop(this) != MacBackdrop.None);
		}

		void RestoreMainMenuWithoutNativeBar()
		{
			if (!MacMenu.GetIsNativeMenuBarActive(mainMenu))
				mainMenu.InvalidateProperty(VisibilityProperty);
		}

		// The standard macOS title bar height; it is also the drag strip above the toolbars when fused.
		const double MacTitleBarHeight = 28;

		/// <summary>What the macOS integration currently does to this window; read by the DevFlow action that verifies it.</summary>
		internal object DescribeMacWindowIntegration()
		{
			if (!MacWindowIntegration.IsSupported)
				return new { supported = false };
			return new {
				supported = true,
				enabled = MacWindowIntegration.IsEnabled,
				fused = MacWindow.GetExtendsContentIntoTitleBar(this),
				nativeMenuBarActive = MacMenu.GetIsNativeMenuBarActive(mainMenu),
				inWindowMenuVisible = mainMenu.Visibility == Visibility.Visible && mainMenu.IsVisible,
				fusedTitleVisible = fusedTitle.Visibility == Visibility.Visible,
				fusedTitleText = fusedTitle.Text,
				// Height is NaN (auto) when the strip is not sized, and JSON cannot carry that.
				stripHeight = double.IsNaN(topStrip.Height) ? (double?)null : topStrip.Height,
				stripLeftInset = topStrip.Margin.Left,
				captionInsetsLeft = MacWindow.GetCaptionInsets(this).Left,
				backdropRequested = MacWindow.GetBackdrop(this).ToString(),
				actualBackdrop = MacWindow.GetActualBackdrop(this).ToString(),
				glassActive = MacWindowGlass.IsActive,
				// What each surface paints now: a cleared surface reports #00FFFFFF (Transparent).
				windowBackground = DescribeBrush(Background),
				toolBarTrayBackground = DescribeBrush(toolBarTray.Background),
				toolBarStripBackgrounds = toolBarTray.ToolBars.Where(t => t.IsVisible).Select(t => DescribeBrush(t.Background)).Distinct().ToArray(),
				dockingFrameBackgrounds = FindVisuals<AvalonDock.DockingManager>(mainContent)
					.Select(m => DescribeBrush(m.Background)).Distinct().ToArray(),
				// The splitter's template paints its brush on a border of its own, not through Background.
				splitterBackgrounds = FindVisuals<AvalonDock.Controls.LayoutGridResizerControl>(mainContent)
					.SelectMany(FindVisuals<Border>).Select(b => DescribeBrush(b.Background)).Distinct().ToArray(),
				paneBackgrounds = FindVisuals<AvalonDock.Controls.LayoutAnchorablePaneControl>(mainContent)
					.Select(p => DescribeBrush(p.Background)).Distinct().ToArray(),
				documentPaneBackgrounds = FindVisuals<AvalonDock.Controls.LayoutDocumentPaneControl>(mainContent)
					.Select(p => DescribeBrush(p.Background)).Distinct().ToArray(),
			};
		}

		static string DescribeBrush(System.Windows.Media.Brush brush)
		{
			return brush is System.Windows.Media.SolidColorBrush solid ? solid.Color.ToString() : brush?.GetType().Name ?? "null";
		}

		static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
		{
			if (root == null)
				yield break;
			int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
			for (int i = 0; i < count; i++) {
				var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
				if (child is T match)
					yield return match;
				foreach (var nested in FindVisuals<T>(child))
					yield return nested;
			}
		}

		void UpdateMacWindowCaptionInsets()
		{
			double left = MacWindowIntegration.IsEnabled ? MacWindow.GetCaptionInsets(this).Left : 0;
			topStrip.Margin = new Thickness(left, 0, 0, 0);
			// The strip is inset past the traffic lights; the same inset on the right centres the title on the
			// whole window and keeps a long one (trimmed) clear of the buttons.
			fusedTitle.Margin = new Thickness(0, 0, left, 0);
		}

		public void Initialize()
		{
			UpdateFlowDirection();
			
			var padDescriptors = AddInTree.BuildItems<PadDescriptor>(viewContentPath, this, false);
			((SharpDevelopServiceContainer)SD.Services).AddFallbackProvider(new PadServiceProvider(padDescriptors));
			foreach (PadDescriptor content in padDescriptors) {
				ShowPad(content);
			}
			if (padDescriptors.Any(p => p.VisibleWhen != null)) {
				// Extension tool windows with VisibleWhen follow the active document, project and solution.
				ActiveContentChanged += (_, _) => UpdateConstrainedPads();
				SD.ProjectService.CurrentSolutionChanged += (_, _) => UpdateConstrainedPads();
				SD.ProjectService.CurrentProjectChanged += (_, _) => UpdateConstrainedPads();
				UpdateConstrainedPads();
			}
			
			BuildMainMenu();
			InitEditorShortcuts();
			InitAddShortcuts();
			ApplyMacWindowIntegration();
			
			// A strip whose items a Keystone Shell product leaves all out would show as a bare drag grip.
			toolBars = ToolBarService.CreateToolBars(this, this, CommandBarCustomization.ToolBarPath)
				.Where(tb => tb.Items.Count > 0 || CommandBarCustomization.IsEmptied(ToolBarPath(ToolBarId(tb)), this)).ToArray();
			// VS-style: several category strips (Standard/Edit/Build/Debug/...), each contributed
			// as its own /SharpDevelop/Workbench/ToolBar/<Category> path, stacked in a ToolBarTray
			// under the main menu. The tray carries a right-click menu to show/hide strips, and
			// the strips can be dragged to reorder/regroup (ToolBarTray handles the drag chrome;
			// CreateToolBar locks strips by default, so explicitly unlock the main ones here).
			// The strip chrome (grey background, drag grip) comes from the implicit ToolBar style
			// in the semantic theme dictionary (Themes/Theme.Light.xaml / Theme.Dark.xaml);
			// CoreToolBar pins it onto itself since LibreWPF's implicit-style lookup does not
			// walk base types.
			foreach (ToolBar tb in toolBars) {
				ToolBarTray.SetIsLocked(tb, false);
			}
			foreach (ToolBar tb in toolBars)
				toolBarTray.ToolBars.Add(tb);
			ReadToolBarRows();
			// A right click on an entry of an open menu closes the menu before the context menu is asked for at what lies below, so the place of the
			// press decides. It is routed through the menu row, but is not one on it. The keyboard asks with the position -1.
			FrameworkElement[] strips = [topStrip, toolBarTray];
			FrameworkElement pressedStrip = null;
			AddHandler(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler((_, e) =>
				pressedStrip = e.OriginalSource is System.Windows.Media.Visual visual ? strips.FirstOrDefault(strip => strip.IsAncestorOf(visual)) : null), true);
			foreach (var strip in strips)
				strip.ContextMenuOpening += (_, e) => e.Handled = e.CursorLeft >= 0 && pressedStrip != strip;
			// The keys for it do nothing in the menu bar otherwise: WPF leaves the menu bar at any F10, and the menu bar holds the mouse
			// capture, which a context menu needs. The Apps key counts when it is released, as everywhere.
			topStrip.PreviewKeyDown += (_, e) => {
				if ((e.Key == Key.System ? e.SystemKey : e.Key) == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)
					e.Handled = OpenToolBarMenuFromMenuBar();
			};
			topStrip.PreviewKeyUp += (_, e) => {
				if (e.Key == Key.Apps) // while a menu is open WPF would open the list itself, over the menu
					e.Handled = OpenToolBarMenuFromMenuBar() || IsMenuOfMenuBarOpen;
			};
			toolBarTray.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(OnToolBarDragged), true);
			// ToolBarTray puts every strip on band 0 unless told otherwise, so all strips compete for
			// a single row's width and whatever doesn't fit disappears into each strip's overflow
			// popup. Measured on a 1024px-wide window: eight strips wanted ~1010px, leaving the last
			// one (ILSpy) squeezed to 69px - it showed 2 of its 7 buttons and hid the rest. Wrap
			// strips onto additional bands instead, which is what makes a strip's buttons actually
			// visible rather than silently overflowed.
			toolBarTray.SizeChanged += (_, e) => {
				if (e.WidthChanged)
					AssignToolBarBands();
			};
			DockPanel.SetDock(toolBarTray, Dock.Top);
			dockPanel.Children.Insert(1, toolBarTray);
			DockPanel.SetDock(statusBar, Dock.Bottom);
			dockPanel.Children.Insert(dockPanel.Children.Count - 2, statusBar);
			
			Core.WinForms.MenuService.ExecuteCommand = ExecuteCommand;
			Core.WinForms.MenuService.CanExecuteCommand = CanExecuteCommand;
			UpdateMenu();
			
			AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler(OnRequestNavigate));
			MessageBus<ActiveProjectChangedMessageEventArgs>.Subscribers += (_, args) => SetTitle(args.NewProject);
			MessageBus<SolutionOpenedMessageEventArgs>.Subscribers += (_, _) => SetTitle(SD.ProjectService.CurrentProject);
			MessageBus<SolutionClosedMessageEventArgs>.Subscribers += (_, _) => SetTitle(SD.ProjectService.CurrentProject);
			FolderWorkspace.Changed += (_, _) => SetTitle(SD.ProjectService.CurrentProject);
			// Opening a solution surfaces the Projects pad (doc/technotes/ilspy.md, 2026-08-09):
			// the tree the user just asked to inspect lives there, and nothing else in the shell
			// moves focus to it. BringPadToFront routes through AvalonDockLayout.ActivatePad's
			// LegacyPadClass match, so the migrated ToolPaneModel (ProjectBrowserViewModel) is the
			// one that actually gets selected, not a second never-shown pad instance.
			MessageBus<SolutionOpenedMessageEventArgs>.Subscribers += (sender, args) => BringProjectBrowserToFront("SolutionOpened");
			// A solution loading in the background is not opened yet, but the Projects pad shows its loading
			// placeholder meanwhile - bring it forward when the load starts, not only once it has finished.
			SD.ProjectService.LoadingSolutionChanged += (sender, args) => {
				if (SD.ProjectService.LoadingSolution != null)
					BringProjectBrowserToFront("LoadingSolution");
			};
			FolderWorkspace.Changed += (sender, args) => {
				if (!ShellProduct.SupportsProjects && FolderWorkspace.Current != null)
					BringProjectBrowserToFront("FolderOpened");
			};
			void BringProjectBrowserToFront(string reason) {
				// typeof(...) must name the MEF-migrated pad registered in the AddInTree
				// (ICSharpCode.SharpDevelop.Services.ProjectBrowserPad), not the legacy
				// ICSharpCode.SharpDevelop.Project.ProjectBrowserPad stub - GetPad matches on the
				// descriptor's Class string, and the legacy name is not registered anywhere
				// (measured: GetPad returned null and the pad never came to front).
				var descriptor = GetPad(typeof(Services.ProjectBrowserPad));
				LoggingService.Debug(reason + ": ProjectBrowserPad descriptor=" + (descriptor?.Class ?? "<null>"));
				if (descriptor != null)
					descriptor.BringPadToFront();
			}
			
			SD.FileService.FileRemoved += CheckRemovedOrReplacedFile;
			SD.FileService.FileReplaced += CheckRemovedOrReplacedFile;
			SD.FileService.FileRenamed += CheckRenamedFile;
			
			SD.FileService.FileRemoved += ((RecentOpen)SD.FileService.RecentOpen).FileRemoved;
			SD.FileService.FileRenamed += ((RecentOpen)SD.FileService.RecentOpen).FileRenamed;
			
			requerySuggestedEventHandler = new EventHandler(CommandManager_RequerySuggested);
			CommandManager.RequerySuggested += requerySuggestedEventHandler;
			SD.ResourceService.LanguageChanged += OnLanguageChanged;
			// The Run, Continue, Step and Stop commands depend on these, which change without any input to the window.
			Debugging.ExternalDebugSessions.Changed += () => SD.MainThread.InvokeAsyncAndForget(CommandManager.InvalidateRequerySuggested);
			FolderWorkspace.Changed += (_, _) => CommandManager.InvalidateRequerySuggested();
			
			SD.StatusBar.SetMessage("${res:MainWindow.StatusBar.ReadyMessage}");
		}
		
		void ExecuteCommand(ICommand command, object caller)
		{
			ServiceSingleton.GetRequiredService<IAnalyticsMonitor>()
				.TrackFeature(command.GetType().FullName, "Menu");
			var routedCommand = command as RoutedCommand;
			if (routedCommand != null) {
				var target = FocusManager.GetFocusedElement(this);
				if (routedCommand.CanExecute(caller, target))
					routedCommand.Execute(caller, target);
			} else {
				if (command.CanExecute(caller))
					command.Execute(caller);
			}
		}
		
		bool CanExecuteCommand(ICommand command, object caller)
		{
			var routedCommand = command as RoutedCommand;
			if (routedCommand != null) {
				var target = FocusManager.GetFocusedElement(this);
				return routedCommand.CanExecute(caller, target);
			} else {
				return command.CanExecute(caller);
			}
		}
		
		// keep a reference to the event handler to prevent it from being garbage collected
		// (CommandManager.RequerySuggested only keeps weak references to the event handlers)
		EventHandler requerySuggestedEventHandler;
		
		void CommandManager_RequerySuggested(object sender, EventArgs e)
		{
			UpdateMenu();
		}
		
		void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
		{
			e.Handled = true;
			if (e.Uri.Scheme == "mailto") {
				try {
					Process.Start(e.Uri.ToString());
				} catch {
					// catch exceptions - e.g. incorrectly installed mail client
				}
			} else {
				SD.FileService.OpenFile(FileName.Create(e.Uri.ToString()));
			}
		}
		
		static string ProductTitle => ShellProduct.Current?.Name ?? ResourceService.GetString("MainWindow.DialogName");

		void SetTitle(IProject project)
			=> Title = GetTitle(project?.Name, SD.ProjectService.CurrentSolution?.Name, FolderWorkspace.Root, ProductTitle);

		/// <summary>The title of the main window: the current project, else the open solution or folder, before the product.</summary>
		public static string GetTitle(string project, string solution, string folder, string product)
		{
			string open = project ?? solution ?? (folder == null ? null : Path.GetFileName(folder));
			return string.IsNullOrEmpty(open) ? product : open + " - " + product;
		}
		
		void CheckRemovedOrReplacedFile(object sender, FileEventArgs e)
		{
			foreach (OpenedFile file in SD.FileService.OpenedFiles) {
				if (FileUtility.IsBaseDirectory(e.FileName, file.FileName)) {
					foreach (IViewContent content in file.RegisteredViewContents.ToArray()) {
						// content.WorkbenchWindow can be null if multiple view contents
						// were in the same WorkbenchWindow and both should be closed
						// (e.g. Windows Forms Designer, Subversion History View)
						if (content.WorkbenchWindow != null) {
							content.WorkbenchWindow.CloseWindow(true);
						}
					}
				}
			}
			Editor.PermanentAnchorService.FileDeleted(e);
		}
		
		void CheckRenamedFile(object sender, FileRenameEventArgs e)
		{
			if (e.IsDirectory) {
				foreach (OpenedFile file in SD.FileService.OpenedFiles) {
					if (file.FileName != null && FileUtility.IsBaseDirectory(e.SourceFile, file.FileName)) {
						file.FileName = new FileName(FileUtility.RenameBaseDirectory(file.FileName, e.SourceFile, e.TargetFile));
					}
				}
			} else {
				OpenedFile file = SD.FileService.GetOpenedFile(e.SourceFile);
				if (file != null) {
					file.FileName = new FileName(e.TargetFile);
				}
			}
			Editor.PermanentAnchorService.FileRenamed(e);
		}
		
		void UpdateMenu()
		{
			MenuService.UpdateStatus(mainMenu.Items);
			foreach (ToolBar tb in toolBars) {
				ToolBarService.UpdateStatus(tb.ItemsSource);
			}
		}

		// Preferred strip order (VS-style): anything not listed sorts alphabetically afterwards.
		static readonly string[] PreferredToolBarOrder = {
			"Standard", "Edit", "Build", "Debug", "Search", "Bookmarks", "Navigation", "ILSpy"
		};

		static int ToolBarOrderIndex(string category)
		{
			for (int i = 0; i < PreferredToolBarOrder.Length; i++) {
				if (string.Equals(PreferredToolBarOrder[i], category, StringComparison.OrdinalIgnoreCase))
					return i;
			}
			return int.MaxValue;
		}

		static string ToolBarId(ToolBar tb) => tb.Tag as string ?? tb.Name;

		/// <summary>
		/// Distributes the toolbar strips across as many <see cref="ToolBarTray"/> bands (rows) as it
		/// takes for each strip to get its full desired width, so no strip's buttons end up hidden in
		/// its overflow popup just because the strips ahead of it used up the row. Deliberately
		/// generic rather than special-casing any one strip: the constraint is the tray's width, and
		/// every strip is subject to it. The rows the user made stay.
		/// </summary>
		void AssignToolBarBands()
		{
			double available = toolBarTray.ActualWidth;
			if (available <= 0)
				return;

			SetToolBarRows(toolBarRows.Wrap(available, FullToolBarWidth));
		}

		double FullToolBarWidth(string id)
		{
			ToolBar tb = toolBars.First(t => string.Equals(ToolBarId(t), id, StringComparison.OrdinalIgnoreCase));
			// Measure unconstrained: a ToolBar asked to fit a narrow slot reports the *clipped*
			// width it settled for, which is the very thing being corrected here.
			tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return tb.DesiredSize.Width;
		}

		void SetToolBarRows(IReadOnlyList<IReadOnlyList<string>> rows)
		{
			var byId = toolBars.ToDictionary(ToolBarId, StringComparer.OrdinalIgnoreCase);
			for (int band = 0; band < rows.Count; band++) {
				for (int index = 0; index < rows[band].Count; index++) {
					byId[rows[band][index]].Band = band;
					byId[rows[band][index]].BandIndex = index;
				}
			}
		}

		// The tray moves a dragged strip by Band and BandIndex only; the order of its ToolBars stays.
		void OnToolBarDragged(object sender, DragCompletedEventArgs e)
		{
			if (e.OriginalSource is not Thumb { TemplatedParent: ToolBar dragged } || !toolBarTray.ToolBars.Contains(dragged))
				return;
			toolBarTray.UpdateLayout();
			double place = dragged.TranslatePoint(new Point(), toolBarTray).X;
			// The tray gave the strips on the way a smaller width.
			foreach (ToolBar tb in toolBars)
				tb.ClearValue(WidthProperty);
			string id = ToolBarId(dragged);
			var rows = toolBarTray.ToolBars.GroupBy(tb => tb.Band).OrderBy(row => row.Key).Select(row => {
				var ids = row.OrderBy(tb => tb.BandIndex).Select(ToolBarId);
				return row.Contains(dragged) ? ToolBarRows.Drop(ids, id, place, FullToolBarWidth) : ids;
			}).ToList();
			if (toolBarRows.Moved(id, rows))
				CommandBarCustomization.Change(file => file.Strips = toolBarRows.SaveRows(file.Strips));
			AssignToolBarBands();
		}


		bool IsMenuOfMenuBarOpen => mainMenu.Items.OfType<MenuItem>().Any(item => item.IsSubmenuOpen);

		/// <summary>The list of the tool bars by the keyboard, below the menu bar that has the focus; not while one of its menus is open.</summary>
		bool OpenToolBarMenuFromMenuBar()
		{
			if (!mainMenu.IsKeyboardFocusWithin || IsMenuOfMenuBarOpen || topStrip.ContextMenu is not { } menu)
				return false;
			Mouse.Capture(null); // ends the menu mode and gives the focus back
			Dispatcher.BeginInvoke(DispatcherPriority.Input, () => {
				menu.PlacementTarget = mainMenu;
				menu.Placement = PlacementMode.Bottom;
				menu.Closed += Closed;
				menu.IsOpen = true;
			});
			return true;

			// The mouse opens the same menu where it points.
			void Closed(object sender, RoutedEventArgs e)
			{
				menu.Closed -= Closed;
				menu.ClearValue(ContextMenu.PlacementTargetProperty);
				menu.ClearValue(ContextMenu.PlacementProperty);
			}
		}

		// VS-style right-click on the toolbar area: toggle each registered strip on/off.
		void BuildToolBarContextMenu()
		{
			var menu = new ContextMenu();
			foreach (ToolBar tb in toolBars) {
				string id = ToolBarId(tb);
				var item = new MenuItem {
					Header = GetToolBarName(id).Replace("_", "__"),
					IsCheckable = true,
					IsChecked = toolBarRows.IsVisible(id)
				};
				item.Click += delegate { SetToolBarVisible(id, item.IsChecked); };
				menu.Items.Add(item);
			}
			if (CanCustomize) {
				menu.Items.Add(new Separator());
				menu.Items.Add(CreateCustomizeItem());
				foreach (ToolBar tb in toolBars)
					ToolBarOverflow.SetFooter(tb, CreateAddRemoveButton(tb));
			}
			// The menu row too, as in Visual Studio: it is the way back when all strips are hidden and the menus are emptied.
			topStrip.ContextMenu = toolBarTray.ContextMenu = menu;
		}
		
		void OnLanguageChanged(object sender, EventArgs e)
		{
			ThreadLanguage.Keep(Dispatcher);
			MenuService.UpdateText(mainMenu.Items);
			BuildToolBarContextMenu();
			SetTitle(SD.ProjectService.CurrentProject);
			UpdateFlowDirection();
		}
		
		void UpdateFlowDirection()
		{
			UILanguage language = UILanguageService.GetLanguage(ResourceService.Language);
			// Core.WinForms.RightToLeftConverter.IsRightToLeft removed - that flag only affected WinForms
			// control mirroring, which no longer exists in this MVP build.
			this.FlowDirection = language.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
			App.Current.Resources[GlobalStyles.FlowDirectionKey] = this.FlowDirection;
		}
		
		public ICollection<IViewContent> ViewContentCollection {
			get {
				SD.MainThread.VerifyAccess();
				return WorkbenchWindowCollection.SelectMany(w => w.ViewContents).ToList().AsReadOnly();
			}
		}
		
		public ICollection<IViewContent> PrimaryViewContents {
			get {
				SD.MainThread.VerifyAccess();
				return (from window in WorkbenchWindowCollection
					where window.ViewContents.Count > 0
					select window.ViewContents[0]
				).ToList().AsReadOnly();
			}
		}
		
		public IList<IWorkbenchWindow> WorkbenchWindowCollection {
			get {
				SD.MainThread.VerifyAccess();
				if (workbenchLayout != null)
					return workbenchLayout.WorkbenchWindows;
				else
					return new IWorkbenchWindow[0];
			}
		}
		
		public IList<PadDescriptor> PadContentCollection {
			get {
				SD.MainThread.VerifyAccess();
				return padDescriptorCollection.AsReadOnly();
			}
		}
		
		IWorkbenchWindow activeWorkbenchWindow;
		object lastPublishedDockContent;
		IWorkbenchWindow lastPublishedWorkbenchWindow;
		IViewContent lastPublishedViewContent;
		IServiceProvider lastPublishedContent;
		long workbenchContextRevision;
		
		public IWorkbenchWindow ActiveWorkbenchWindow {
			get {
				SD.MainThread.VerifyAccess();
				return activeWorkbenchWindow;
			}
			private set {
				if (activeWorkbenchWindow != value) {
					if (activeWorkbenchWindow != null) {
						activeWorkbenchWindow.ActiveViewContentChanged -= WorkbenchWindowActiveViewContentChanged;
					}
					
					activeWorkbenchWindow = value;
					
					if (value != null) {
						value.ActiveViewContentChanged += WorkbenchWindowActiveViewContentChanged;
					}
					
					if (ActiveWorkbenchWindowChanged != null) {
						ActiveWorkbenchWindowChanged(this, EventArgs.Empty);
					}
					WorkbenchWindowActiveViewContentChanged(null, null);
				}
			}
		}
		
		void WorkbenchWindowActiveViewContentChanged(object sender, EventArgs e)
		{
			if (workbenchLayout != null) {
				// update ActiveViewContent
				IWorkbenchWindow window = this.ActiveWorkbenchWindow;
				if (window != null)
					this.ActiveViewContent = window.ActiveViewContent;
				else
					this.ActiveViewContent = null;
				
				// update ActiveContent
				this.ActiveContent = workbenchLayout.ActiveContent;
				PublishWorkbenchContextIfChanged(workbenchLayout.ActiveDockContent,
					WorkbenchContextChangeReason.ViewActivation);
			}
		}
		
		void OnActiveWindowChanged(object sender, EventArgs e)
		{
			// Update the cached ActiveContent/ActiveWorkbenchWindow from the layout's live state
			// both synchronously (the event fires after the dock's active content already changed,
			// so the read is final) and once more on the next dispatcher tick. The old
			// deferred-only design used a reentrancy guard that DROPPED events arriving while a
			// dispatcher update was still pending - measured (OpenAssembly test): events can fire
			// back-to-back faster than the dispatcher runs the deferred read, the final dock state
			// update got dropped, and SD.Workbench.ActiveViewContent stayed stuck on an older
			// document for the rest of the test while the dock itself was correct. The trailing
			// re-read makes the eventual value converge regardless of event ordering.
			UpdateActiveTracking(WorkbenchContextChangeReason.DockActivation);
			_ = Dispatcher.BeginInvoke(new Action(() => UpdateActiveTracking(WorkbenchContextChangeReason.DockActivation)));
		}

		void UpdateActiveTracking(WorkbenchContextChangeReason reason)
		{
			if (workbenchLayout == null) {
				this.ActiveContent = null;
				this.ActiveWorkbenchWindow = null;
				PublishWorkbenchContextIfChanged(null, reason);
				return;
			}
			// Only a *window* (document) activation updates the tracked active workbench window.
			// When the dock's ActiveContent is a tool pad (e.g. the ILSpy pads right after a
			// layout restore activates them), ActiveWorkbenchWindow is null - clearing the
			// tracking then would make SD.Workbench.ActiveViewContent null (measured: od.active-
			// view reported "active:false" for a fully-open document right after the ILSpy layout
			// activated its pads), so keep the last tracked window/view in that case.
			var doc = workbenchLayout.ActiveWorkbenchWindow;
			if (doc != null) {
				this.ActiveContent = workbenchLayout.ActiveContent;
				this.ActiveWorkbenchWindow = doc;
			}
			PublishWorkbenchContextIfChanged(workbenchLayout.ActiveDockContent, reason);
		}

		/// <summary>The commands must not go to a window that has closed. False when another one is the active window.</summary>
		internal bool ForgetClosedWindow(IWorkbenchWindow window)
		{
			if (activeWorkbenchWindow != window)
				return false;
			this.ActiveWorkbenchWindow = null;
			return true;
		}

		/// <summary>Makes a window the one for the commands, without the keyboard, unless there is one by now.</summary>
		internal void FollowWindow(IWorkbenchWindow window)
		{
			if (activeWorkbenchWindow == null)
				this.ActiveWorkbenchWindow = window;
		}

		void PublishWorkbenchContextIfChanged(object activeDockContent, WorkbenchContextChangeReason reason)
		{
			if (ReferenceEquals(lastPublishedDockContent, activeDockContent)
				&& ReferenceEquals(lastPublishedWorkbenchWindow, activeWorkbenchWindow)
				&& ReferenceEquals(lastPublishedViewContent, activeViewContent)
				&& ReferenceEquals(lastPublishedContent, activeContent))
				return;

			lastPublishedDockContent = activeDockContent;
			lastPublishedWorkbenchWindow = activeWorkbenchWindow;
			lastPublishedViewContent = activeViewContent;
			lastPublishedContent = activeContent;
			MessageBus.Send(this, new WorkbenchContextChangedEventArgs(
				activeWorkbenchWindow, activeViewContent, activeContent, activeDockContent,
				reason, ++workbenchContextRevision));
		}
		
		IViewContent activeViewContent;
		
		public IViewContent ActiveViewContent {
			get {
				SD.MainThread.VerifyAccess();
				return activeViewContent;
			}
			private set {
				if (activeViewContent != value) {
					activeViewContent = value;
					
					if (ActiveViewContentChanged != null) {
						ActiveViewContentChanged(this, EventArgs.Empty);
					}
				}
			}
		}
		
		IServiceProvider activeContent;
		
		public IServiceProvider ActiveContent {
			get {
				SD.MainThread.VerifyAccess();
				return activeContent;
			}
			private set {
				if (activeContent != value) {
					activeContent = value;
					
					if (ActiveContentChanged != null) {
						ActiveContentChanged(this, EventArgs.Empty);
					}
				}
			}
		}

		public object ActiveDockContent {
			get {
				SD.MainThread.VerifyAccess();
				return workbenchLayout?.ActiveDockContent;
			}
		}
		
		IWorkbenchLayout workbenchLayout;
		
		public IWorkbenchLayout WorkbenchLayout {
			get {
				return workbenchLayout;
			}
			set {
				SD.MainThread.VerifyAccess();
				
				if (workbenchLayout != null) {
					workbenchLayout.ActiveContentChanged -= OnActiveWindowChanged;
					workbenchLayout.Detach();
				}
				if (value != null) {
					value.Attach(this);
					value.ActiveContentChanged += OnActiveWindowChanged;
				}
				workbenchLayout = value;
				UpdateActiveTracking(WorkbenchContextChangeReason.LayoutAttached);
			}
		}
		
		public bool IsActiveWindow {
			get {
				return IsActive;
			}
		}
		
		public void ShowView(IViewContent content)
		{
			ShowView(content, true);
		}
		
		public void ShowView(IViewContent content, bool switchToOpenedView)
		{
			SD.MainThread.VerifyAccess();
			if (content == null)
				throw new ArgumentNullException("content");
			if (ViewContentCollection.Contains(content))
				throw new ArgumentException("ViewContent was already shown");
			System.Diagnostics.Debug.Assert(WorkbenchLayout != null);
			
			LoadViewContentMemento(content);
			
			WorkbenchLayout.ShowView(content, switchToOpenedView);
		}
		
		public void ShowPad(PadDescriptor content)
		{
			SD.MainThread.VerifyAccess();
			if (content == null)
				throw new ArgumentNullException("content");
			if (padDescriptorCollection.Contains(content))
				throw new ArgumentException("Pad is already loaded");
			
			padDescriptorCollection.Add(content);
			
			if (WorkbenchLayout != null) {
				WorkbenchLayout.ShowPad(content);
			}
		}
		
		readonly HashSet<PadDescriptor> padsHiddenByConstraint = new HashSet<PadDescriptor>();

		/// <summary>
		/// Hides each pad whose VisibleWhen conditions stopped holding, and shows again the pads this hid once
		/// they hold. A pad the user closed stays closed.
		/// </summary>
		internal void UpdateConstrainedPads()
		{
			if (WorkbenchLayout == null)
				return;
			foreach (PadDescriptor pad in padDescriptorCollection.Where(p => p.VisibleWhen != null).ToArray()) {
				bool holds = pad.IsVisibleNow(this);
				if (!holds && WorkbenchLayout.IsVisible(pad)) {
					WorkbenchLayout.HidePad(pad);
					padsHiddenByConstraint.Add(pad);
				} else if (holds && padsHiddenByConstraint.Remove(pad)) {
					WorkbenchLayout.ShowPad(pad);
				}
			}
		}

		public PadDescriptor GetPad(Type type)
		{
			if (type == null)
				throw new ArgumentNullException("type");
			return GetPad(type.FullName);
		}

		public PadDescriptor GetPad(string className)
		{
			SD.MainThread.VerifyAccess();
			if (className == null)
				throw new ArgumentNullException("className");
			foreach (PadDescriptor pad in PadContentCollection) {
				if (pad.Class == className) {
					return pad;
				}
			}
			return null;
		}
		
		public void CloseAllViews()
		{
			SD.MainThread.VerifyAccess();
			foreach (IWorkbenchWindow window in this.WorkbenchWindowCollection.ToArray()) {
				window.CloseWindow(false);
			}
		}
		
		public bool CloseAllSolutionViews(bool force)
		{
			bool result = true;
			var windows = ChangedOnesFirst().Where(window => window.ActiveViewContent != null && window.ActiveViewContent.CloseWithSolution).ToArray();
			if (!force && !SettleChanges(windows))
				return false;
			foreach (IWorkbenchWindow window in windows) {
				result &= window.CloseWindow(force);
				if (!result && !force) {
					ForgetSettledChanges();
					return false;
				}
			}
			return result;
		}

		/// <summary>Asks for each changed document before the first one is closed. After Cancel for one all stay open, with their changes.</summary>
		bool SettleChanges(IEnumerable<IWorkbenchWindow> windows)
		{
			if (windows.OfType<AvalonWorkbenchWindow>().All(window => window.SettleChanges()))
				return true;
			ForgetSettledChanges();
			return false;
		}

		void ForgetSettledChanges()
		{
			foreach (var window in this.WorkbenchWindowCollection.OfType<AvalonWorkbenchWindow>())
				window.ForgetSettledChanges();
		}

		/// <summary>The documents in the order in which they are closed: those that ask to be saved come first. When the user answers Cancel
		/// there, the closing ends and the others are still open.</summary>
		IWorkbenchWindow[] ChangedOnesFirst()
			=> this.WorkbenchWindowCollection.OrderBy(window => !window.ViewContents.Any(content => content.IsDirty)).ToArray();
		
		#region ViewContent Memento Handling
		FileName viewContentMementosFileName;
		
		FileName ViewContentMementosFileName {
			get {
				if (viewContentMementosFileName == null) {
					viewContentMementosFileName = SD.PropertyService.ConfigDirectory.CombineFile("LastViewStates.xml");
				}
				return viewContentMementosFileName;
			}
		}
		
		Properties LoadOrCreateViewContentMementos()
		{
			if (!File.Exists(this.ViewContentMementosFileName)) {
				return new Properties();
			}
			try {
				return Properties.Load(this.ViewContentMementosFileName) ?? new Properties();
			} catch (Exception ex) {
				LoggingService.Warn("Error while loading the view content memento file. Discarding any saved view states.", ex);
				return new Properties();
			}
		}
		
		static string GetMementoKeyName(IViewContent viewContent)
		{
			return String.Concat(viewContent.GetType().FullName.GetHashCode().ToString("x", CultureInfo.InvariantCulture), ":", FileUtility.NormalizePath(viewContent.PrimaryFileName).ToUpperInvariant());
		}
		
		public static bool LoadDocumentProperties {
			get { return SD.PropertyService.Get("SharpDevelop.LoadDocumentProperties", true); }
			set { SD.PropertyService.Set("SharpDevelop.LoadDocumentProperties", value); }
		}
		
		/// <summary>
		/// Stores the memento for the view content.
		/// Such mementos are automatically loaded in ShowView().
		/// </summary>
		public void StoreMemento(IViewContent viewContent)
		{
			IMementoCapable mementoCapable = viewContent.GetService<IMementoCapable>();
			if (mementoCapable != null && LoadDocumentProperties) {
				if (viewContent.PrimaryFileName == null)
					return;
				
				string key = GetMementoKeyName(viewContent);
				LoggingService.Debug("Saving memento of '" + viewContent.ToString() + "' to key '" + key + "'");
				
				Properties memento = mementoCapable.CreateMemento();
				Properties p = this.LoadOrCreateViewContentMementos();
				p.SetNestedProperties(key, memento);
				FileUtility.ObservedSave(new NamedFileOperationDelegate(p.Save), this.ViewContentMementosFileName, FileErrorPolicy.Inform);
			}
		}
		
		void LoadViewContentMemento(IViewContent viewContent)
		{
			IMementoCapable mementoCapable = viewContent.GetService<IMementoCapable>();
			if (mementoCapable != null && LoadDocumentProperties) {
				if (viewContent.PrimaryFileName == null)
					return;
				
				try {
					string key = GetMementoKeyName(viewContent);
					LoggingService.Debug("Trying to restore memento of '" + viewContent.ToString() + "' from key '" + key + "'");
					
					mementoCapable.SetMemento(this.LoadOrCreateViewContentMementos().NestedProperties(key));
				} catch (Exception e) {
					SD.MessageService.ShowException(e, "Can't get/set memento");
				}
			}
		}
		#endregion
		
		System.Windows.WindowState lastNonMinimizedWindowState = System.Windows.WindowState.Normal;
		Rect restoreBoundsBeforeClosing;
		
		protected override void OnStateChanged(EventArgs e)
		{
			base.OnStateChanged(e);
			if (this.WindowState != System.Windows.WindowState.Minimized)
				lastNonMinimizedWindowState = this.WindowState;
		}
		
		public Properties CreateMemento()
		{
			Properties prop = new Properties();
			prop.Set("WindowState", lastNonMinimizedWindowState);
			var bounds = this.RestoreBounds;
			if (bounds.IsEmpty) bounds = restoreBoundsBeforeClosing;
			if (bounds.Width > 0 && bounds.Height > 0) { // a platform without windows of a size of their own reports none
				prop.Set("Bounds", bounds);
			}
			return prop;
		}
		
		public void SetMemento(Properties memento)
		{
			Rect bounds = memento.Get("Bounds", new Rect(10, 10, 1024, 768));
			// bounds are validated after PresentationSource is initialized (see OnSourceInitialized)
			lastNonMinimizedWindowState = memento.Get("WindowState", System.Windows.WindowState.Normal);
			SetBounds(bounds);
		}
		
		/// <summary>True while <see cref="OnClosing"/> runs. It may wait for a designer or ask the user, in a nested dispatcher frame.</summary>
		internal bool IsClosing { get; private set; }

		protected override void OnClosing(CancelEventArgs e)
		{
			if (IsClosing) {
				e.Cancel = true; // the first request is still under way and closes the window, or not
				return;
			}
			IsClosing = true;
			try {
				CloseWorkbench(e);
			} finally {
				IsClosing = false;
			}
		}

		/// <summary>
		/// Closes the documents that no solution has closed, asking about unsaved changes. False when one stays open.
		/// </summary>
		bool CloseRemainingWindows()
		{
			foreach (IWorkbenchWindow window in ChangedOnesFirst()) {
				if (!window.CloseWindow(false))
					return false;
			}
			return true;
		}

		void CloseWorkbench(CancelEventArgs e)
		{
			base.OnClosing(e);
			if (!e.Cancel) {
				// see IShutdownService.Shutdown() for a description of the shutdown procedure
				
				var shutdownService = (ShutdownService)SD.ShutdownService;
				if (shutdownService.CurrentReasonPreventingShutdown != null) {
					SD.MessageService.ShowMessage(shutdownService.CurrentReasonPreventingShutdown);
					e.Cancel = true;
					return;
				}
				
				// For all documents, those of the solution and the others.
				if (!SettleChanges(ChangedOnesFirst()) || !SD.ProjectService.CloseSolution() || !CloseRemainingWindows()) {
					ForgetSettledChanges();
					e.Cancel = true;
					return;
				}
				// The user has answered for every changed document.
				UnsavedFiles.Forget();
				
				if (SD.ParserService is ParserService parserService)
					parserService.StopParserThread();
				((WpfWorkbench)SD.Workbench).WorkbenchLayout.StoreConfiguration();
				restoreBoundsBeforeClosing = this.RestoreBounds;
				
				this.WorkbenchLayout = null;
				
				shutdownService.SignalShutdownToken();
				foreach (PadDescriptor padDescriptor in this.PadContentCollection) {
					padDescriptor.Dispose();
				}
			}
		}
		
		protected override void OnDragEnter(DragEventArgs e)
		{
			try {
				base.OnDragEnter(e);
				if (!e.Handled) {
					e.Effects = GetEffect(e.Data);
					e.Handled = true;
				}
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
			}
		}
		
		protected override void OnDragOver(DragEventArgs e)
		{
			try {
				base.OnDragOver(e);
				if (!e.Handled) {
					e.Effects = GetEffect(e.Data);
					e.Handled = true;
				}
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
			}
		}
		
		DragDropEffects GetEffect(IDataObject data)
		{
			try {
				if (data != null && data.GetDataPresent(DataFormats.FileDrop)) {
					string[] files = (string[])data.GetData(DataFormats.FileDrop);
					if (files != null) {
						foreach (string file in files) {
							if (File.Exists(file)) {
								return DragDropEffects.Link;
							}
						}
					}
				}
			} catch (COMException) {
				// Ignore errors getting the data (e.g. happens when dragging attachments out of Thunderbird)
			}
			return DragDropEffects.None;
		}
		
		// An input override is this window's drop event handler: the whole body is guarded and the awaited
		// open never faults (IProjectService reports its own errors), so async void cannot lose an exception.
#pragma warning disable VSTHRD100
		protected override async void OnDrop(DragEventArgs e)
#pragma warning restore VSTHRD100
		{
			try {
				base.OnDrop(e);
				if (e.Handled || e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
					return;
				e.Handled = true;
				string[] files = DroppedFiles.Get(e.Data);
				if (files == null)
					return;
				// Open the files after the drop event has returned, so that the drag source doesn't think the
				// operation is still in progress while we're showing a "file cannot be opened" error message.
				await Dispatcher.Yield(DispatcherPriority.Normal);
				foreach (string file in files) {
					if (!File.Exists(file))
						continue;
					var fileName = FileName.Create(file);
					if (SD.ProjectService.IsSolutionOrProjectFile(fileName))
						await SD.ProjectService.OpenSolutionOrProjectAsync(fileName); // files dropped with it open afterwards
					else
						SD.FileService.OpenFile(fileName);
				}
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
			}
		}
		
		void InitFocusTrackingEvents()
		{
			#if DEBUG
			this.PreviewLostKeyboardFocus += new KeyboardFocusChangedEventHandler(WpfWorkbench_PreviewLostKeyboardFocus);
			this.PreviewGotKeyboardFocus += new KeyboardFocusChangedEventHandler(WpfWorkbench_PreviewGotKeyboardFocus);
			#endif
		}
		
		[Conditional("DEBUG")]
		internal static void FocusDebug(string format, params object[] args)
		{
			#if DEBUG
			if (enableFocusDebugOutput)
			LoggingService.DebugFormatted(format, args);
			#endif
		}
		
		#if DEBUG
		static bool enableFocusDebugOutput;
		
		void WpfWorkbench_PreviewGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
		FocusDebug("GotKeyboardFocus: oldFocus={0}, newFocus={1}", e.OldFocus, e.NewFocus);
		}
		
		void WpfWorkbench_PreviewLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
		FocusDebug("LostKeyboardFocus: oldFocus={0}, newFocus={1}", e.OldFocus, e.NewFocus);
		}
		
		protected override void OnPreviewKeyDown(KeyEventArgs e)
		{
		base.OnPreviewKeyDown(e);
		// LibreWPF's portable native host forwards ordinary text shortcuts to the
		// window InputBindings, but function-key gestures can arrive here without
		// ever consulting them. Keep the regular menu bindings as the primary path;
		// this only restores the same commands when that path left the event
		// unhandled. It makes the Visual Studio F5 / Ctrl+F5 / Shift+F5 journey
		// available on the portable hosts as well as Windows MIL.
		// The portable host reports synthetic function keys as Key.System with the
		// physical function key in SystemKey (instead of Key.F5 directly).
		var physicalKey = e.Key == Key.System ? e.SystemKey : e.Key;
		if (!e.Handled && physicalKey == Key.F5) {
			// Not when the scheme or the user gave the command another key.
			bool HasKey(string command) => KeyBindingService.Default.Matches("class:ICSharpCode.SharpDevelop.Project.Commands." + command, null, Key.F5, e.KeyboardDevice.Modifiers);
			if (e.KeyboardDevice.Modifiers == ModifierKeys.None && (HasKey("ContinueDebuggingCommand") || HasKey("StartDebuggingCommand"))) {
#pragma warning disable OD0001 // The IDE's own menu command.
				// F5 is Continue while something is debugged, and Run when nothing is.
				if (SD.Debugger.IsDebugging || ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current != null
				    || ICSharpCode.SharpDevelop.Project.Commands.Execute.KeyMayStart)
#pragma warning restore OD0001
					new ICSharpCode.SharpDevelop.Project.Commands.ContinueDebuggingCommand().Run();
				e.Handled = true;
				return;
			}
			if (e.KeyboardDevice.Modifiers == ModifierKeys.Control && HasKey("ExecuteWithoutDebugger")) {
#pragma warning disable OD0001 // The IDE's own menu command.
				if (ICSharpCode.SharpDevelop.Project.Commands.Execute.KeyMayStart)
					new ICSharpCode.SharpDevelop.Project.Commands.ExecuteWithoutDebugger().Run();
#pragma warning restore OD0001
				e.Handled = true;
				return;
			}
			if (e.KeyboardDevice.Modifiers == ModifierKeys.Shift && HasKey("StopDebuggingCommand") && (SD.Debugger.IsDebugging || ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current != null)) {
				new ICSharpCode.SharpDevelop.Project.Commands.StopDebuggingCommand().Run();
				e.Handled = true;
				return;
			}
		}
		// Save, restored explicitly the same way as the F5 family above. Note for anyone driving
		// this from a test on macOS: the gesture that reaches here is Cmd+S, not Ctrl+S. The
		// portable host maps the macOS Command key onto ModifierKeys.Control, while a literal
		// Ctrl+S never arrives at all - macOS consumes it as a system shortcut (it opens Siri),
		// so an automated "Ctrl+S" looks like a silently ignored save rather than a swallowed key.
		if (!e.Handled && e.Key == Key.S && e.KeyboardDevice.Modifiers == ModifierKeys.Control
		    && KeyBindingService.Default.Matches("class:ICSharpCode.SharpDevelop.Commands.SaveFile", null, Key.S, ModifierKeys.Control)) {
			new ICSharpCode.SharpDevelop.Commands.SaveFile().Run();
			e.Handled = true;
			return;
		}
		if (!e.Handled && e.Key == Key.D && e.KeyboardDevice.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) {
		enableFocusDebugOutput = !enableFocusDebugOutput;
				
		StringWriter output = new StringWriter();
		output.WriteLine("Keyboard.FocusedElement = " + GetElementName(Keyboard.FocusedElement));
		output.WriteLine("ActiveContent = " + GetElementName(this.ActiveContent));
		output.WriteLine("ActiveViewContent = " + GetElementName(this.ActiveViewContent));
		output.WriteLine("ActiveWorkbenchWindow = " + GetElementName(this.ActiveWorkbenchWindow));
		((AvalonDockLayout)workbenchLayout).WriteState(output);
		LoggingService.Debug(output.ToString());
		e.Handled = true;
		}
		if (!e.Handled && e.Key == Key.F && e.KeyboardDevice.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) {
		if (TextOptions.GetTextFormattingMode(this) == TextFormattingMode.Display)
		TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
		else
		TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
		SD.StatusBar.SetMessage("TextFormattingMode=" + TextOptions.GetTextFormattingMode(this));
		}
		if (!e.Handled && e.Key == Key.R && e.KeyboardDevice.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) {
		switch (TextOptions.GetTextRenderingMode(this)) {
		case TextRenderingMode.Auto:
		case TextRenderingMode.ClearType:
		TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
		break;
		case TextRenderingMode.Grayscale:
		TextOptions.SetTextRenderingMode(this, TextRenderingMode.Aliased);
		break;
		default:
		TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
		break;
		}
		SD.StatusBar.SetMessage("TextRenderingMode=" + TextOptions.GetTextRenderingMode(this));
		}
		if (!e.Handled && e.Key == Key.G && e.KeyboardDevice.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) {
		GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
		SD.StatusBar.SetMessage("Total memory = " + (GC.GetTotalMemory(true) / 1024 / 1024f).ToString("f1") + " MB");
		}
		}
		#endif
		
		internal static string GetElementName(object element)
		{
			if (element == null)
				return "<null>";
			else
				return element.GetType().FullName + ": " + element.ToString();
		}
		
		public string CurrentLayoutConfiguration {
			get {
				return LayoutConfiguration.CurrentLayoutName;
			}
			set {
				LayoutConfiguration.CurrentLayoutName = value;
			}
		}
		
		public void ActivatePad(PadDescriptor content)
		{
			if (workbenchLayout != null)
				workbenchLayout.ActivatePad(content);
		}

		public void BringPadForward(PadDescriptor content) => workbenchLayout?.BringPadForward(content);

		public void HidePad(PadDescriptor content)
		{
			SD.MainThread.VerifyAccess();
			if (content == null)
				throw new ArgumentNullException("content");
			if (workbenchLayout != null && workbenchLayout.IsVisible(content))
				workbenchLayout.HidePad(content);
			// A pad the extension hid is not one a VisibleWhen constraint should bring back.
			padsHiddenByConstraint.Remove(content);
		}
	}
}
