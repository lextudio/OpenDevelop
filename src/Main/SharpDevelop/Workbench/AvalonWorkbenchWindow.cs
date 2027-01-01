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
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.ILSpy.ViewModels;

namespace ICSharpCode.SharpDevelop.Workbench
{
	sealed class AvalonWorkbenchWindow : PaneModel, IWorkbenchWindow, IOwnerState
	{
		AvalonDockLayout dockLayout;
		ImageSource icon;
		object content;
		object toolTip;

		public AvalonWorkbenchWindow(AvalonDockLayout dockLayout)
		{
			if (dockLayout == null)
				throw new ArgumentNullException("dockLayout");

			this.dockLayout = dockLayout;
			viewContents = new ViewContentCollection(this);

			SD.ResourceService.LanguageChanged += OnTabPageTextChanged;

			PropertyChanged += AvalonWorkbenchWindow_PropertyChanged;
		}

		void AvalonWorkbenchWindow_PropertyChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(IsActive))
				OnIsActiveChanged();
		}

		/// <summary>
		/// Set while the window is only shown: should the docking layout activate it, it does not take the keyboard.
		/// Selecting the window ends that.
		/// </summary>
		internal bool LeavesKeyboard { get; set; }

		void OnIsActiveChanged()
		{
			if (!IsActive)
				return;
			IViewContent vc = ActiveViewContent;
			if (vc != null)
				SetFocus(() => vc.InitiallyFocusedControl as IInputElement);
		}

		void SetFocus(Func<IInputElement> activeChildFunc)
		{
			_ = Dispatcher.CurrentDispatcher.BeginInvoke(
				DispatcherPriority.Loaded,
				new Action(
					delegate {
						// The user may have gone on to a pad or another document meanwhile.
						if (!IsActive || LeavesKeyboard || IsInOpenList(Keyboard.FocusedElement))
							return;
						IInputElement activeChild = activeChildFunc();
						if (activeChild != null) {
							Keyboard.Focus(activeChild);
						}
					}));
		}

		/// <summary>The press that activated the window opened a list in it, such as the members above an editor. It closes when it loses the keyboard.</summary>
		internal static bool IsInOpenList(IInputElement focused)
			=> (focused as ComboBox ?? ItemsControl.ItemsControlFromItemContainer(focused as DependencyObject) as ComboBox) is { IsDropDownOpen: true };

		public bool IsDisposed { get { return false; } }

		public ImageSource Icon {
			get { return icon; }
			set { SetProperty(ref icon, value); }
		}

		public object Content {
			get { return content; }
			private set { SetProperty(ref content, value); }
		}

		public object ToolTip {
			get { return toolTip; }
			private set { SetProperty(ref toolTip, value); }
		}

		bool isPinned;

		/// <summary>
		/// Bound two-way to the tab's LayoutItem.IsPinned, so the tab's pin button and menu write it too.
		/// </summary>
		public bool IsPinned {
			get { return isPinned; }
			set { SetProperty(ref isPinned, value); }
		}

		bool isPreview;

		/// <summary>
		/// Bound two-way to the tab's LayoutItem.IsPreview: the docking layout clears it when the tab is kept
		/// open or pinned, and closes the previous preview when another window becomes the preview.
		/// </summary>
		public bool IsPreview {
			get { return isPreview; }
			set { SetProperty(ref isPreview, value); }
		}

		Brush tabColor;

		/// <summary>The color of the tab (<see cref="DocumentTabOptions.Coloring"/>), bound to the tab's LayoutItem.TabColor; null for none.</summary>
		public Brush TabColor {
			get { return tabColor; }
			private set { SetProperty(ref tabColor, value); }
		}

		string tabGroup;

		/// <summary>The name of the project the shown file belongs to, bound to the tab's LayoutItem.TabGroup; null for none.</summary>
		public string TabGroup {
			get { return tabGroup; }
			private set { SetProperty(ref tabGroup, value); }
		}

		/// <summary>
		/// Works out <see cref="TabGroup"/> and <see cref="TabColor"/> again: after the shown file, its project,
		/// the theme or the coloring option changed.
		/// </summary>
		internal void UpdateTabMarks()
		{
			FileName fileName = ActiveViewContent?.PrimaryFileName;
			bool isDecompiled = DecompiledDocument.Find(fileName) != null;
			if (isDecompiled != (Icon != null)) {
				Icon = isDecompiled ? PresentationResourceService.GetImageSource(DecompiledDocument.TabIcon) : null;
				UpdateTitleAndInfoTip();
			}
			if (isDecompiled) {
				TabGroup = ReadOnlyProjects.Find(fileName)?.Name;
				// Whatever the tabs are colored by: this color means something else.
				TabColor = Application.Current?.TryFindResource(DecompiledDocument.TabBrushKey) as Brush;
				return;
			}
			string project = fileName != null ? SD.ProjectService.FindProjectContainingFile(fileName)?.Name : null;
			TabGroup = project;
			switch (DocumentTabOptions.Coloring) {
				case DocumentTabColoring.Project:
					TabColor = DocumentTabColors.For(project);
					break;
				case DocumentTabColoring.FileExtension:
					TabColor = DocumentTabColors.For(fileName != null ? Path.GetExtension(fileName) : null);
					break;
				default:
					TabColor = null;
					break;
			}
		}

		#region IOwnerState
		[Flags]
		public enum OpenFileTabStates {
			Nothing             = 0,
			FileDirty           = 1,
			FileReadOnly        = 2,
			FileUntitled        = 4,
			ViewContentWithoutFile = 8
		}

		public System.Enum InternalState {
			get {
				IViewContent content = this.ActiveViewContent;
				OpenFileTabStates state = OpenFileTabStates.Nothing;
				if (content != null) {
					if (content.IsDirty)
						state |= OpenFileTabStates.FileDirty;
					if (content.IsReadOnly)
						state |= OpenFileTabStates.FileReadOnly;
					if (content.PrimaryFile != null && content.PrimaryFile.IsUntitled)
						state |= OpenFileTabStates.FileUntitled;
					if (content.PrimaryFile == null)
						state |= OpenFileTabStates.ViewContentWithoutFile;
				}
				return state;
			}
		}
		#endregion

		// A window with a primary (source) and a secondary (designer) view hosts both in a Grid
		// divided by a bar that can be dragged — Visual Studio's designer-on-top / XAML-below arrangement.
		// There is no tab layout any more: hiding a view means collapsing its pane, not switching
		// tabs. Once both panes are visibly parented, both views are initialized without changing
		// the file's active/save view.
		Grid splitHost;
		ContentControl splitTopHost;
		ContentControl splitBottomHost;
		FrameworkElement splitBar;
		bool splitActive;
		int splitActiveIndex;
		// Split-bar state, changed by the little VS-style buttons on the bar.
		bool splitHorizontal = true;   // stacked (designer above source) vs side by side
		bool splitSwapped;             // exchange the two panes' positions
		// Collapse, expand and pop-out always act on the second pane - the bottom one when
		// stacked, the right one when side by side - whichever view a swap has put there.
		bool splitSecondCollapsed;     // the second pane is folded against the edge; the bar stays
		GridLength splitFirstLength = new GridLength(1, GridUnitType.Star);
		GridLength splitSecondLength = new GridLength(1, GridUnitType.Star);
		SplitBarThumb splitSplitter;
		Button splitCollapseButton;
		readonly List<Button> splitButtons = new List<Button>();
		Window splitFloatWindow;       // non-null while the second pane is popped out into its own window
		int splitFloatIndex = -1;      // the view index living in splitFloatWindow

		int SplitFirstIndex => splitSwapped ? 0 : ViewContents.Count - 1;
		int SplitSecondIndex => splitSwapped ? ViewContents.Count - 1 : 0;

		// Probes for the DevFlow action od.editor.split-status / integration tests.
		internal bool SplitViewActive => splitActive && splitHost != null;
		internal bool SplitViewFloating => splitFloatWindow != null;
		internal bool SplitViewHorizontal => splitHorizontal;
		internal bool SplitViewSecondCollapsed => splitSecondCollapsed;
		internal int SplitViewIndex => splitActiveIndex;
		internal FrameworkElement SplitViewBar => splitBar;
		internal ContentControl SplitViewTopHost => splitTopHost;
		internal ContentControl SplitViewBottomHost => splitBottomHost;

		/// <summary>
		/// The current view content which is shown inside this window.
		/// </summary>
		public IViewContent ActiveViewContent {
			get {
				SD.MainThread.VerifyAccess();
				// Also covers a popped-out pane: the document then shows the other view alone,
				// and splitActiveIndex points at it.
				if (splitActiveIndex >= 0 && splitActiveIndex < ViewContents.Count)
					return ViewContents[splitActiveIndex];
				return null;
			}
			set {
				int pos = ViewContents.IndexOf(value);
				if (pos < 0)
					throw new ArgumentException();
				SwitchView(pos);
			}
		}

		public event EventHandler ActiveViewContentChanged;

		IViewContent oldActiveViewContent;

		void UpdateActiveViewContent()
		{
			UpdateTitleAndInfoTip();
			UpdateTabMarks();

			IViewContent newActiveViewContent = this.ActiveViewContent;

			if (oldActiveViewContent != newActiveViewContent && ActiveViewContentChanged != null) {
				ActiveViewContentChanged(this, EventArgs.Empty);
			}
			oldActiveViewContent = newActiveViewContent;
			CommandManager.InvalidateRequerySuggested();
		}

		sealed class ViewContentCollection : Collection<IViewContent>
		{
			readonly AvalonWorkbenchWindow window;

			internal ViewContentCollection(AvalonWorkbenchWindow window)
			{
				this.window = window;
			}

			protected override void ClearItems()
			{
				foreach (IViewContent vc in this) {
					window.UnregisterContent(vc);
				}

				base.ClearItems();
				window.RebuildContent();
				window.UpdateActiveViewContent();
			}

			protected override void InsertItem(int index, IViewContent item)
			{
				base.InsertItem(index, item);

				window.RegisterNewContent(item);
				window.RebuildContent();
				window.UpdateActiveViewContent();
			}

			protected override void RemoveItem(int index)
			{
				window.UnregisterContent(this[index]);

				base.RemoveItem(index);

				window.RebuildContent();
				window.UpdateActiveViewContent();
			}

			protected override void SetItem(int index, IViewContent item)
			{
				window.UnregisterContent(this[index]);

				base.SetItem(index, item);

				window.RegisterNewContent(item);
				window.RebuildContent();
				window.UpdateActiveViewContent();
			}
		}

		readonly ViewContentCollection viewContents;

		public IList<IViewContent> ViewContents {
			get { return viewContents; }
		}

		/// <summary>
		/// Gets whether any contained view content has changed
		/// since the last save/load operation.
		/// </summary>
		public bool IsDirty {
			get { return this.ViewContents.Any(vc => vc.IsDirty); }
		}

		public void SwitchView(int viewNumber)
		{
			if (!splitActive || splitHost == null)
				return;
			if (viewNumber < 0 || viewNumber >= ViewContents.Count)
				return;
			// Asking for the folded view is asking to see it.
			if (splitSecondCollapsed && viewNumber == SplitSecondIndex)
				ToggleSecondPaneCollapsed();
			splitActiveIndex = viewNumber;
			RefreshSplitLabels();
			UpdateActiveViewContent();

			IViewContent splitView = this.ActiveViewContent;
			if (splitView != null && this.IsActive)
				FocusSplitView(viewNumber);
		}

		public void SelectWindow()
		{
			bool wasActive = this.IsActive;
			bool leftKeyboard = LeavesKeyboard;
			LeavesKeyboard = false;
			this.IsSelected = true;
			this.IsActive = true;
			if (wasActive && leftKeyboard)
				OnIsActiveChanged();
		}

		void Dispose()
		{
			SD.ResourceService.LanguageChanged -= OnTabPageTextChanged;
			// DetachContent must be called before the controls are disposed
			List<IViewContent> viewContents = this.ViewContents.ToList();
			this.ViewContents.Clear();
			viewContents.ForEach(vc => vc.Dispose());
		}

		/// <summary>
		/// Ctrl+PgUp / Ctrl+PgDown switches between the two panes (SD-1735), as the old view tabs
		/// did; SwitchView expands a folded pane on the way.
		/// </summary>
		void OnSplitHostPreviewKeyDown(object sender, KeyEventArgs e)
		{
			if (e.Handled || (e.Key != Key.PageUp && e.Key != Key.PageDown) || e.KeyboardDevice.Modifiers != ModifierKeys.Control)
				return;
			SwitchView(splitActiveIndex == SplitFirstIndex ? SplitSecondIndex : SplitFirstIndex);
			e.Handled = true;
		}

		/// <summary>
		/// (Re)builds the window body from the current view contents: a bare control for a single
		/// view, or the split host. Rebuilds from scratch so a view control is never parented in
		/// two places when the layout changes. A view that adds or removes another view while its
		/// control is being hosted only asks for one more pass: the views on screen are then those
		/// of the last pass, and no pass ever tears down a body that is still being built.
		/// </summary>
		void RebuildContent()
		{
			if (rebuildingContent) {
				rebuildContentAgain = true;
				return;
			}
			rebuildingContent = true;
			try {
				do {
					rebuildContentAgain = false;
					RebuildContentOnce();
				} while (rebuildContentAgain);
			} finally {
				rebuildingContent = false;
			}
		}

		bool rebuildingContent;
		bool rebuildContentAgain;   // the views changed while the current pass was running

		void RebuildContentOnce()
		{
			int previousActive = splitActiveIndex;

			DetachContentHosts();

			if (ViewContents.Count == 0) {
				splitActive = false;
				splitActiveIndex = -1;
				this.Content = null;
				return;
			}
			if (ViewContents.Count == 1) {
				splitActive = false;
				splitActiveIndex = 0;
				this.Content = ViewContents[0].Control;
				return;
			}

			// The second pane is floating in its own window; the document shows the other view alone.
			if (splitFloatWindow != null) {
				splitActive = false;
				int dockedIndex = splitFloatIndex == 0 ? ViewContents.Count - 1 : 0;
				splitActiveIndex = dockedIndex;
				this.Content = ViewContents[dockedIndex].Control;
				return;
			}

			// Every visual designer gets the same split chrome. Most current designers already
			// expose a WPF surface, while legacy WinForms designers are wrapped by
			// IWinFormsService in CreateSplitPane. The split shows the primary view and the last
			// secondary view: display bindings attach at most one designer per file (XAML is
			// routed to a single dialect), so there is no third view to lose.
			if (ViewContents.Count > 2)
				LoggingService.Warn("AvalonWorkbenchWindow: " + ViewContents.Count + " views for " + Title
					+ "; the split shows only the primary and the last secondary view.");
			splitActive = true;
			splitActiveIndex = Math.Min(Math.Max(previousActive, 0), ViewContents.Count - 1);
			BuildSplitContent();
		}

		void DetachContentHosts()
		{
			this.Content = null;

			if (splitHost != null) {
				splitHost.PreviewKeyDown -= OnSplitHostPreviewKeyDown;
				// Keep the dragged proportions across a swap/orientation rebuild.
				if (!splitSecondCollapsed)
					(splitFirstLength, splitSecondLength) = SplitLengths();
				if (splitTopHost != null) splitTopHost.Content = null;
				if (splitBottomHost != null) splitBottomHost.Content = null;
				splitHost.Children.Clear();
				splitHost = null;
				splitTopHost = null;
				splitBottomHost = null;
				splitBar = null;
				splitSplitter = null;
				splitCollapseButton = null;
			}
		}

		void BuildSplitContent()
		{
			// Visual Studio's convention: the designer (secondary view, added last) starts above
			// the XAML source; the split-bar buttons can swap them or switch to side by side.
			int firstIndex = SplitFirstIndex;
			int secondIndex = SplitSecondIndex;
			if (splitSecondCollapsed && splitActiveIndex == secondIndex)
				splitActiveIndex = firstIndex;

			IViewContent firstView = ViewContents[firstIndex];
			IViewContent secondView = ViewContents[secondIndex];

			// The grid gets its three lanes, with the remembered proportions, before any view code
			// runs: whatever a view throws from here on, DetachContentHosts can still tear it down.
			var host = new Grid();
			if (splitHorizontal) {
				host.RowDefinitions.Add(new RowDefinition { Height = splitFirstLength });
				host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				host.RowDefinitions.Add(new RowDefinition { Height = splitSecondLength });
			} else {
				host.ColumnDefinitions.Add(new ColumnDefinition { Width = splitFirstLength });
				host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				host.ColumnDefinitions.Add(new ColumnDefinition { Width = splitSecondLength });
			}
			splitHost = host;
			splitHost.PreviewKeyDown += OnSplitHostPreviewKeyDown;
			splitTopHost = CreateSplitPane(firstView, firstIndex);
			splitBottomHost = CreateSplitPane(secondView, secondIndex);
			PrepareVisibleSplitView(firstView);
			PrepareVisibleSplitView(secondView);
			if (rebuildContentAgain)
				return;   // the indices above are stale; the next pass builds the split
			splitSplitter = CreateSplitSplitter();
			splitBar = BuildSplitBar();

			if (splitHorizontal) {
				Grid.SetRow(splitTopHost, 0);
				Grid.SetRow(splitSplitter, 1);
				Grid.SetRow(splitBar, 1);
				Grid.SetRow(splitBottomHost, 2);
			} else {
				Grid.SetColumn(splitTopHost, 0);
				Grid.SetColumn(splitSplitter, 1);
				Grid.SetColumn(splitBar, 1);
				Grid.SetColumn(splitBottomHost, 2);
			}

			splitHost.Children.Add(splitTopHost);
			splitHost.Children.Add(splitSplitter);
			splitHost.Children.Add(splitBar);
			splitHost.Children.Add(splitBottomHost);
			ApplySplitCollapse();

			this.Content = splitHost;
			InitializeVisibleSplitViews(firstIndex, secondIndex);
		}

		void PrepareVisibleSplitView(IViewContent view)
		{
			// This is deliberately synchronous and runs before the ContentPresenter reaches the
			// visual tree. Scheduling it at Loaded leaves one compositor frame where a new designer
			// pane is entirely blank, which looks indistinguishable from a failed load.
			if (view is AbstractViewContentHandlingLoadErrors delayedView)
				delayedView.ShowLoadingPlaceholder(ResourceService.GetString("Workbench.Split.LoadingDesign"));
		}

		/// <summary>
		/// A tab view is initialized by becoming <see cref="ActiveViewContent"/>. That is not
		/// sufficient in split mode: the inactive pane is already on screen and must render before
		/// its first click. OpenedFile.ForceInitializeView deliberately loads that view without
		/// switching the file's current/save owner, preserving the normal editor authority.
		/// </summary>
		void InitializeVisibleSplitViews(int firstIndex, int secondIndex)
		{
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => {
				if (!splitActive || splitHost == null)
					return;
				foreach (int index in new[] { firstIndex, secondIndex }.Distinct()) {
					if (index >= 0 && index < ViewContents.Count) {
						IViewContent view = ViewContents[index];
						var file = view.PrimaryFile;
						if (file == null)
							continue;
						// Deferred: by the time this runs the file may have been deleted from disk (another
						// tool, a git checkout, a cleaned-up temp folder). Loading it would throw on the UI
						// thread and surface as a crash dialog; leave the view as it is instead.
						if (file.CurrentView != view && !file.IsUntitled && !file.IsDirty && !System.IO.File.Exists(file.FileName)) {
							LoggingService.Warn("Not initializing split view for " + file.FileName + ": the file no longer exists.");
							continue;
						}
						file.ForceInitializeView(view);
					}
				}
			}));
		}

		/// <summary>
		/// Resizes the two panes. It lies below the split bar in the lane between them.
		/// </summary>
		SplitBarThumb CreateSplitSplitter()
		{
			var splitter = new SplitBarThumb(splitHost, splitHorizontal) {
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				Cursor = splitHorizontal ? Cursors.SizeNS : Cursors.SizeWE,
				ToolTip = ResourceService.GetString("Workbench.DragToResizeToolTip")
			};
			// Resource references here and in the bar: they stay when the theme changes.
			splitter.SetResourceReference(Control.BackgroundProperty, "ToolWindowBackground");
			return splitter;
		}

		/// <summary>
		/// Visual Studio-style design/source split chrome. Each tab opens toward the pane it names;
		/// the swap glyph belongs between those tabs. The resize lane and the remaining commands are
		/// deliberately separate, so the relationship stays intact in either orientation.
		/// </summary>
		FrameworkElement BuildSplitBar()
		{
			// No background: between the tabs and the commands the mouse reaches the splitter below, which draws it.
			var bar = new Grid();
			if (splitHorizontal) {
				bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
				bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
				bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			} else {
				bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				bar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
				bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			}

			int firstIndex = SplitFirstIndex;
			int secondIndex = SplitSecondIndex;
			splitLabelHosts.Clear();
			splitButtons.Clear();

			var tabs = new StackPanel {
				Orientation = splitHorizontal ? Orientation.Horizontal : Orientation.Vertical,
				VerticalAlignment = VerticalAlignment.Stretch,
				HorizontalAlignment = HorizontalAlignment.Stretch
			};
			tabs.Children.Add(CreateSplitTab(ViewContents[firstIndex], firstIndex, facesFirstPane: true));
			tabs.Children.Add(CreateSplitButton("Workbench.Split.SwapPanes",
				"SwitchSourceOrTarget", SwapSplitPanes));
			tabs.Children.Add(CreateSplitTab(ViewContents[secondIndex], secondIndex, facesFirstPane: false));
			// Pop-out acts on the second pane, so it sits beside that pane's tab: to its right when
			// stacked, below it when side by side.
			tabs.Children.Add(CreateSplitButton("Workbench.Split.MoveToWindow", "NavigateExternalInlineNoHalo", PopOutSecondPane));
			Place(bar, tabs, 0);

			var commands = new StackPanel {
				Orientation = splitHorizontal ? Orientation.Horizontal : Orientation.Vertical,
				HorizontalAlignment = splitHorizontal ? HorizontalAlignment.Right : HorizontalAlignment.Center,
				VerticalAlignment = splitHorizontal ? VerticalAlignment.Center : VerticalAlignment.Bottom,
				Margin = splitHorizontal ? new Thickness(2, 1, 3, 1) : new Thickness(1, 2, 1, 3)
			};
			var separator = new Border {
				Width = splitHorizontal ? 1 : double.NaN,
				Height = splitHorizontal ? double.NaN : 1,
				Margin = splitHorizontal ? new Thickness(2, 2, 3, 2) : new Thickness(2, 2, 2, 3)
			};
			separator.SetResourceReference(Border.BackgroundProperty, "Border");
			commands.Children.Add(separator);
			commands.Children.Add(CreateSplitButton(
				splitHorizontal ? "Workbench.Split.SideBySide" : "Workbench.Split.Stacked",
				splitHorizontal ? "SplitScreenVertically" : "SplitScreenHorizontally", ToggleSplitOrientation));
			// Collapsing keeps the split: the second pane folds against the edge and this button
			// turns into the one that brings it back (ApplySplitCollapse sets its glyph).
			splitCollapseButton = CreateSplitButton(SplitCollapseText, "ExpandDown", ToggleSecondPaneCollapsed);
			commands.Children.Add(splitCollapseButton);
			Place(bar, commands, 2);
			RefreshSplitLabels();

			if (splitHorizontal)
				bar.Height = 22;
			else
				bar.Width = 22;
			return bar;
		}

		static void Place(Grid grid, UIElement child, int index)
		{
			if (grid.ColumnDefinitions.Count > 0)
				Grid.SetColumn(child, index);
			else
				Grid.SetRow(child, index);
			grid.Children.Add(child);
		}

		readonly List<(Border Tab, TextBlock Label, int Index, bool FacesFirstPane)> splitLabelHosts
			= new List<(Border, TextBlock, int, bool)>();

		Border CreateSplitTab(IViewContent view, int index, bool facesFirstPane)
		{
			string text = SplitTabText(view, index);
			string extension = view.PrimaryFile != null ? Path.GetExtension(view.PrimaryFile.FileName.ToString()) : null;
			bool isXaml = string.Equals(extension, ".xaml", StringComparison.OrdinalIgnoreCase);
			var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
			var icon = new Image {
				Source = PresentationResourceService.GetImageSource("Icons.16x16." + SplitTabIconName(index, extension, isXaml)),
				Width = 14,
				Height = 14,
				Stretch = Stretch.Uniform,
				VerticalAlignment = VerticalAlignment.Center
			};
			var content = new StackPanel { Orientation = Orientation.Horizontal };
			content.Children.Add(icon);
			// A side-by-side split has a 22px vertical rail: show only the icon there, which is
			// distinct enough to tell the views apart; the name stays in the tooltip.
			if (splitHorizontal)
				content.Children.Add(label);
			var tab = new Border {
				Child = content,
				ToolTip = text,
				Padding = splitHorizontal ? new Thickness(7, 0, 9, 0) : new Thickness(0, 6, 0, 6),
				Cursor = Cursors.Hand,
				BorderThickness = splitHorizontal ? new Thickness(0, 0, 1, 0) : new Thickness(0, 0, 0, 1)
			};
			tab.SetResourceReference(Border.BorderBrushProperty, "Border");
			tab.MouseLeftButtonDown += delegate { ActivateSplitPane(index, fromTab: true); };
			splitLabelHosts.Add((tab, label, index, facesFirstPane));
			return tab;
		}

		static string SplitTabText(IViewContent view, int index)
		{
			string extension = view.PrimaryFile != null ? Path.GetExtension(view.PrimaryFile.FileName.ToString()) : null;
			if (index == 0 && string.Equals(extension, ".xaml", StringComparison.OrdinalIgnoreCase))
				return "XAML";
			return StringParser.Parse(view.TabPageText);
		}

		static string SplitTabIconName(int index, string extension, bool isXaml)
		{
			if (index != 0)
				return "DesignMode";   // the designer (secondary view)
			if (isXaml)
				return "MarkupXML";
			switch (extension?.ToLowerInvariant()) {
				case ".cs": return "CSFile";
				case ".vb": return "VB";
				default: return "TextFile";
			}
		}

		void RefreshSplitLabels()
		{
			foreach (var (tab, label, index, facesFirstPane) in splitLabelHosts) {
				bool active = index == splitActiveIndex;
				if (active)
					tab.SetResourceReference(Border.BackgroundProperty, "WindowBackground");
				else
					tab.Background = Brushes.Transparent;
				label.SetResourceReference(TextBlock.ForegroundProperty, active ? "Foreground" : "MutedForeground");
				// The open edge always faces the corresponding pane: top/bottom when stacked,
				// left/right when side-by-side. This must follow the views when they are swapped.
				tab.BorderThickness = SplitTabBorder(facesFirstPane);
			}
		}

		Thickness SplitTabBorder(bool facesFirstPane)
		{
			if (splitHorizontal)
				return facesFirstPane ? new Thickness(1, 0, 1, 1) : new Thickness(1, 1, 1, 0);
			return facesFirstPane ? new Thickness(0, 1, 1, 1) : new Thickness(1, 1, 0, 1);
		}

		Button CreateSplitButton(string textName, string iconName, Action action)
		{
			var button = new Button {
				Width = 18,
				Height = 18,
				Padding = new Thickness(0),
				Margin = new Thickness(1),
				BorderThickness = new Thickness(0),
				Background = Brushes.Transparent,
				Focusable = false,
				Tag = textName,
				Content = new Image {
					Source = PresentationResourceService.GetImageSource("Icons.16x16." + iconName),
					Width = 14,
					Height = 14,
					Stretch = Stretch.Uniform
				}
			};
			RefreshSplitButtonText(button);
			splitButtons.Add(button);
			var style = new Style(typeof(Button));
			style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
			style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
			var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
			hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("Border")));
			style.Triggers.Add(hover);
			button.Style = style;
			button.Click += delegate { action(); };
			return button;
		}

		internal void ToggleSplitOrientation()
		{
			splitHorizontal = !splitHorizontal;
			RebuildContent();
		}

		internal void SwapSplitPanes()
		{
			splitSwapped = !splitSwapped;
			RebuildContent();
		}

		/// <summary>
		/// Folds the second pane (bottom when stacked, right when side by side) against the edge,
		/// or brings it back. The split itself stays: the bar moves to the edge and its close
		/// button becomes the expand button.
		/// </summary>
		internal void ToggleSecondPaneCollapsed()
		{
			if (!splitActive || splitHost == null)
				return;
			if (!splitSecondCollapsed) {
				var (first, second) = SplitLengths();
				splitFirstLength = first;
				splitSecondLength = second;
				if (splitActiveIndex == SplitSecondIndex)
					ActivateSplitPane(SplitFirstIndex);
			}
			splitSecondCollapsed = !splitSecondCollapsed;
			ApplySplitCollapse();
		}

		(GridLength First, GridLength Second) SplitLengths()
		{
			// Read what the grid was built with: an orientation toggle flips splitHorizontal
			// before the old grid is torn down.
			if (splitHost.RowDefinitions.Count == 3)
				return (splitHost.RowDefinitions[0].Height, splitHost.RowDefinitions[2].Height);
			return (splitHost.ColumnDefinitions[0].Width, splitHost.ColumnDefinitions[2].Width);
		}

		string SplitCollapseText => splitSecondCollapsed
			? (splitHorizontal ? "Workbench.Split.ExpandBottom" : "Workbench.Split.ExpandRight")
			: (splitHorizontal ? "Workbench.Split.CollapseBottom" : "Workbench.Split.CollapseRight");

		/// <summary>The tooltip of a button of the split bar, whose tag is the name of the text.</summary>
		static void RefreshSplitButtonText(Button button) => button.ToolTip = ResourceService.GetString((string)button.Tag);

		void ApplySplitCollapse()
		{
			if (splitHost == null)
				return;
			GridLength first = splitSecondCollapsed ? new GridLength(1, GridUnitType.Star) : splitFirstLength;
			GridLength second = splitSecondCollapsed ? new GridLength(0) : splitSecondLength;
			if (splitHorizontal) {
				splitHost.RowDefinitions[0].Height = first;
				splitHost.RowDefinitions[2].Height = second;
			} else {
				splitHost.ColumnDefinitions[0].Width = first;
				splitHost.ColumnDefinitions[2].Width = second;
			}
			splitBottomHost.Visibility = splitSecondCollapsed ? Visibility.Collapsed : Visibility.Visible;
			if (splitSplitter != null)
				splitSplitter.IsEnabled = !splitSecondCollapsed;
			if (splitCollapseButton != null) {
				splitCollapseButton.Tag = SplitCollapseText;
				RefreshSplitButtonText(splitCollapseButton);
				// A chevron pair: collapse points toward the edge the pane folds into (down / right),
				// expand points back the way it comes out (up / left).
				string glyph = splitHorizontal
					? (splitSecondCollapsed ? "CollapseUp" : "ExpandDown")
					: (splitSecondCollapsed ? "CollapseLeft" : "ExpandRight");
				((Image)splitCollapseButton.Content).Source = PresentationResourceService.GetImageSource("Icons.16x16." + glyph);
			}
		}

		/// <summary>Moves the second pane's view into its own window; closing it docks it back.</summary>
		internal void PopOutSecondPane()
		{
			if (splitFloatWindow != null) {
				splitFloatWindow.Activate();
				return;
			}
			if (!splitActive || splitHost == null || splitBottomHost == null)
				return;
			int index = SplitSecondIndex;
			// Move whatever the pane hosts - the view's own WPF control, or the WinForms host
			// wrapping it - so the view is never parented twice.
			object content = splitBottomHost.Content;
			if (content == null)
				return;
			splitBottomHost.Content = null;

			var window = new Window {
				Title = ViewContents[index].TitleName,
				Width = 720,
				Height = 520,
				Owner = Application.Current != null ? Application.Current.MainWindow : null,
				Content = content,
				ShowInTaskbar = true
			};
			splitFloatWindow = window;
			splitFloatIndex = index;
			window.Closed += delegate {
				window.Content = null;
				splitFloatWindow = null;
				splitFloatIndex = -1;
				RebuildContent();
				UpdateActiveViewContent();
			};
			window.Show();
			RebuildContent();   // the document now shows the other view alone
			UpdateActiveViewContent();
		}

		ContentControl CreateSplitPane(IViewContent view, int index)
		{
			var pane = new ContentControl();
			try {
				object control = view.Control;
				if (control is UIElement)
					pane.Content = control;
				else
					SD.WinForms.SetContent(pane, control, view);
			} catch (Exception ex) {
				// For example a WinForms control whose native library this platform does not have.
				// The document's other view still works, so say so in this pane instead of failing
				// the whole document.
				LoggingService.Error("Could not show the view " + view.GetType().FullName, ex);
				pane = new ContentControl {
					Content = new TextBox {
						Text = ex.ToString(),
						IsReadOnly = true,
						TextWrapping = TextWrapping.Wrap,
						VerticalScrollBarVisibility = ScrollBarVisibility.Auto
					}
				};
			}
			// The window's active view drives the designer's lazy Load (OpenedFile.SwitchedToView)
			// and the save owner, so clicking or focusing a pane activates its view — the same
			// contract the tabs use, just without a tab switch.
			pane.PreviewMouseDown += delegate { ActivateSplitPane(index); };
			pane.GotKeyboardFocus += delegate { ActivateSplitPane(index); };
			// Text typed into a view that is not the current one of the file would neither be saved nor survive the next switch.
			pane.PreviewKeyDown += delegate { ActivateSplitPane(index); };
			pane.PreviewTextInput += delegate { ActivateSplitPane(index); };
			pane.FocusVisualStyle = null;
			return pane;
		}

		/// <summary>
		/// Gives the keyboard to a view of the split, or to its pane when the view names no control for it: it must not
		/// stay in the other view, which is no longer the current one of the file.
		/// </summary>
		void FocusSplitView(int index)
		{
			SetFocus(() => {
				if (ViewContents.ElementAtOrDefault(index)?.InitiallyFocusedControl is IInputElement control)
					return control;
				ContentControl pane = index == SplitFirstIndex ? splitTopHost : splitBottomHost;
				return pane == null || pane.IsKeyboardFocusWithin ? null : pane;
			});
		}

		void ActivateSplitPane(int index, bool fromTab = false)
		{
			if (!splitActive)
				return;
			if (splitSecondCollapsed && index == SplitSecondIndex) {
				// Clicking the tab of the folded pane brings it back. Focus or mouse events from
				// the hidden pane itself must not: a late focus change would undo the collapse.
				if (!fromTab)
					return;
				ToggleSecondPaneCollapsed();
			}
			// A click on the tab is not one in the pane, so nothing there would take the keyboard and the menu commands.
			if (fromTab && index < ViewContents.Count)
				FocusSplitView(index);
			if (splitActiveIndex == index)
				return;
			splitActiveIndex = index;
			RefreshSplitLabels();
			UpdateActiveViewContent();
		}

		void OnTitleNameChanged(object sender, EventArgs e)
		{
			if (sender == ActiveViewContent) {
				UpdateTitle();
				// A file that was saved under another name may have another extension or project.
				UpdateTabMarks();
			}
		}

		void OnInfoTipChanged(object sender, EventArgs e)
		{
			if (sender == ActiveViewContent) {
				UpdateInfoTip();
			}
		}

		void OnIsDirtyChanged(object sender, EventArgs e)
		{
			// An edited document is no longer a preview: the next preview must not close it.
			if (IsPreview && IsDirty)
				IsPreview = false;
			UpdateTitle();
			CommandManager.InvalidateRequerySuggested();
		}

		void UpdateTitleAndInfoTip()
		{
			UpdateInfoTip();
			UpdateTitle();
		}

		void UpdateInfoTip()
		{
			IViewContent content = ActiveViewContent;
			if (content != null) {
				string newInfoTip = DecompiledDocument.Find(content.PrimaryFileName) is { } from ? DecompiledDocument.ToolTip(from) : content.InfoTip;
				if (!Equals(newInfoTip, this.ToolTip)) {
					this.ToolTip = newInfoTip;
					OnInfoTipChanged();
				}
			}
		}

		void UpdateTitle()
		{
			IViewContent content = ActiveViewContent;
			if (content != null) {
				var document = (DecompiledDocument.Find(content.PrimaryFileName) != null ? DecompiledDocument.Title(content.PrimaryFileName) : content.TitleName,
					(string)content.PrimaryFileName);
				if (document != Document) {
					Document = document;
					titleOfDocument = null;
					dockLayout.UpdateDocumentTitles();
				}
				ShowTitle();
			}
		}

		/// <summary>The name of the shown document and its file; no name before there is a view.</summary>
		internal (string Name, string File) Document { get; private set; }

		// The name, and the folder when another document has the same name.
		string titleOfDocument;

		internal void ShowTitle(string ofDocument)
		{
			titleOfDocument = ofDocument;
			ShowTitle();
		}

		void ShowTitle()
		{
			string name = Document.Name ?? "";
			string newTitle = titleOfDocument ?? name;
			// Of any view: the design beside the code changes other files than the active code does. The mark stands at the name.
			if (this.IsDirty)
				newTitle = newTitle.Insert(name.Length, "*");
			if (newTitle != Title) {
				Title = newTitle;
				OnTitleChanged();
			}
		}

		void RegisterNewContent(IViewContent content)
		{
			Debug.Assert(content.WorkbenchWindow == null);
			content.WorkbenchWindow = this;

			content.TabPageTextChanged += OnTabPageTextChanged;
			content.TitleNameChanged += OnTitleNameChanged;
			content.InfoTipChanged += OnInfoTipChanged;
			content.IsDirtyChanged += OnIsDirtyChanged;

			this.dockLayout.Workbench.OnViewOpened(new ViewContentEventArgs(content));
		}

		void UnregisterContent(IViewContent content)
		{
			content.WorkbenchWindow = null;

			content.TabPageTextChanged -= OnTabPageTextChanged;
			content.TitleNameChanged -= OnTitleNameChanged;
			content.InfoTipChanged -= OnInfoTipChanged;
			content.IsDirtyChanged -= OnIsDirtyChanged;

			this.dockLayout.Workbench.OnViewClosed(new ViewContentEventArgs(content));
		}

		void OnTabPageTextChanged(object sender, EventArgs e)
		{
			RefreshTabPageTexts();
		}

		bool forceClose, finishingEdits;

		public bool CloseWindow(bool force)
		{
			SD.MainThread.VerifyAccess();

			if (!force) {
				if (!FinishEdits())
					return false;
				if (this.ViewContents.Count == 0)
					return true; // closed by force while this waited
			}
			forceClose = force;
			var args = new CancelEventArgs();
			OnClosingEvent(this, args);
			if (!args.Cancel)
				OnClosedEvent(this, EventArgs.Empty);
			return this.ViewContents.Count == 0;
		}

		/// <summary>Before IsDirty is read: a pending edit may be what makes the file dirty. False when it could not be applied.</summary>
		bool FinishEdits()
		{
			// The first call is still waiting below and closes the window, or says why it cannot.
			if (finishingEdits)
				return false;
			string error;
			finishingEdits = true;
			try {
				error = PendingEdits.Finish(this.ViewContents);
			} finally {
				finishingEdits = false;
			}
			if (error == null || this.ViewContents.Count == 0)
				return true;
			SD.MessageService.ShowWarning(string.Format(LanguageServices.ResourceText.Get("Designer.Edits.StaysOpen", "\"{0}\" stays open, because its last change could not be applied. {1}"), Title, error));
			return false;
		}

		/// <summary>The user has said what becomes of the changes, so that <see cref="CloseWindow"/> does not ask.</summary>
		bool changesSettled;

		/// <summary>
		/// Asks what becomes of the changes and saves them if the user wants that, but leaves the window open: when several windows are closed together
		/// the user can still say Cancel for the last one, and then none is closed. False for Cancel.
		/// </summary>
		internal bool SettleChanges()
		{
			if (changesSettled)
				return true;
			return changesSettled = FinishEdits() && (!this.IsDirty || AskToSave());
		}

		/// <summary>The windows stay open after all: the next closing asks again.</summary>
		internal void ForgetSettledChanges() => changesSettled = false;

		void OnClosingEvent(object sender, CancelEventArgs e)
		{
			if (!e.Cancel && !forceClose && !changesSettled && this.IsDirty)
				e.Cancel = !AskToSave();
			if (!e.Cancel) {
				foreach (IViewContent vc in this.viewContents) {
					dockLayout.Workbench.StoreMemento(vc);
				}
			}
		}

		/// <summary>Saves the changes when the user wants that. False for Cancel.</summary>
		bool AskToSave()
		{
			// This prompt bypasses IMessageService (which suppresses dialogs in test mode
			// centrally), so it needs its own check or an integration-test run hangs here with
			// nobody to click it. "No" is the safe default: the close still proceeds (Cancel
			// would block teardown, and reopening a solution later), and nothing is written to
			// disk, so a test never silently saves over a repository fixture. It also avoids
			// the Yes branch below, whose "while (vc.IsDirty)" retry loop would spin forever
			// once its DiscardChanges AskQuestion starts auto-answering No in test mode.
			MessageBoxResult dr;
			if (TestMode.IsActive) {
				string answer = TestDialogAnswers.TryDequeue(TestDialogAnswers.SaveChanges, out var answers) ? answers.FirstOrDefault() : null;
				dr = string.Equals(answer, "cancel", StringComparison.OrdinalIgnoreCase) ? MessageBoxResult.Cancel
					: string.Equals(answer, "save", StringComparison.OrdinalIgnoreCase) ? MessageBoxResult.Yes : MessageBoxResult.No;
				LoggingService.Info("OD_TEST_MODE: suppressed \"save changes?\" prompt for " + Title + ", answered " + dr);
			} else {
				string name = titleOfDocument ?? Title;
				// Also in the message: the caption of a message box is cut where a long name differs, such as before its language.
				dr = ((WpfMessageService)SD.MessageService).ShowBox(
					name + "\n\n" + ResourceService.GetString("MainWindow.SaveChangesMessage"),
					ResourceService.GetString("MainWindow.SaveChangesMessageHeader") + " " + name + " ?",
					MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
			}
			switch (dr) {
				case MessageBoxResult.Yes:
					foreach (IViewContent vc in this.ViewContents) {
						while (vc.IsDirty) {
							ICSharpCode.SharpDevelop.Commands.SaveFileHelper.Save(vc);
							if (vc.IsDirty) {
								if (SD.MessageService.AskQuestion("${res:MainWindow.DiscardChangesMessage}")) {
									break;
								}
							}
						}
					}
					break;
			}
			return dr != MessageBoxResult.Cancel;
		}

		void OnClosedEvent(object sender, EventArgs e)
		{
			Dispose();
			dockLayout.RemoveDocument(this);
			Closed?.Invoke(this, EventArgs.Empty);
			CommandManager.InvalidateRequerySuggested();
		}

		void RefreshTabPageTexts()
		{
			splitButtons.ForEach(RefreshSplitButtonText);
			if (splitSplitter != null)
				splitSplitter.ToolTip = ResourceService.GetString("Workbench.DragToResizeToolTip");
			foreach (var (tab, label, index, _) in splitLabelHosts) {
				if (index < 0 || index >= ViewContents.Count)
					continue;
				string text = SplitTabText(ViewContents[index], index);
				label.Text = text;
				tab.ToolTip = text;
			}
		}

		void OnTitleChanged()
		{
			if (TitleChanged != null) {
				TitleChanged(this, EventArgs.Empty);
			}
		}

		public event EventHandler TitleChanged;

		void OnInfoTipChanged()
		{
			if (InfoTipChanged != null) {
				InfoTipChanged(this, EventArgs.Empty);
			}
		}

		public event EventHandler InfoTipChanged;

		public event EventHandler Closed;

		public override string ToString()
		{
			return "[AvalonWorkbenchWindow: " + this.Title + "]";
		}

		/// <summary>
		/// Gets the target for re-routing commands to this window.
		/// </summary>
		internal IInputElement GetCommandTarget()
		{
			IViewContent vc = ActiveViewContent;
			return vc != null ? vc.Control as IInputElement : null;
		}
	}
}
