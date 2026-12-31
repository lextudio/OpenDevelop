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

using ICSharpCode.Core;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ICSharpCode.Core.Presentation;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>
	/// TreeView options are used, when more options will be edited (for something like
	/// IDE Options + Plugin Options)
	/// </summary>
	public partial class TreeViewOptionsDialog : Window
	{
		public TreeViewOptionsDialog(IEnumerable<IOptionPanelDescriptor> optionPanels)
			: this(optionPanels, DefaultDialogName)
		{
		}
		
		public TreeViewOptionsDialog(IEnumerable<IOptionPanelDescriptor> optionPanels, string dialogName)
		{
			if (optionPanels == null)
				throw new ArgumentNullException("optionPanels");
			this.dialogName = dialogName;
			
			InitializeComponent();
			optionPanelScrollViewer.SizeChanged += delegate { UpdateScrollMode(); };
			
			FormLocationHelper.ApplyWindow(this, WindowBoundsSetting, true);
			
			var list = optionPanels.Select(op => new OptionPanelNode(op, this)).ToList();
			treeView.ItemsSource = list;
		}
		
		async void okButtonClick(object sender, RoutedEventArgs e)
		{
			IInputElement focused = Keyboard.FocusedElement;
			Task<bool> saving = SaveAsync(optionPanels.ToArray(), lifetimeCancellation.Token);
			bool waits = !saving.IsCompleted;
			// Nothing may be edited or opened while a panel is being saved.
			if (waits)
				SetEnabled(false);
			try {
				if (!await saving)
					return;
			} finally {
				if (waits) {
					SetEnabled(true);
					focused?.Focus();
				}
			}
			// Cancel closes the dialog while a panel is still being saved.
			if (lifetimeCancellation.IsCancellationRequested)
				return;
			this.DialogResult = true;
			Close();

			void SetEnabled(bool value) => treeView.IsEnabled = optionPanelScrollViewer.IsEnabled = okButton.IsEnabled = value;
		}

		/// <summary>
		/// Saves the panels one after another; false when one refuses, which keeps the dialog open, or when
		/// <paramref name="closed"/> is cancelled before all of them were asked.
		/// </summary>
		public static async Task<bool> SaveAsync(IReadOnlyList<IOptionPanel> panels, CancellationToken closed)
		{
			foreach (IOptionPanel op in panels) {
				if (closed.IsCancellationRequested)
					return false;
				if (!(op is IAsyncSaveOptionPanel asyncPanel ? await asyncPanel.SaveOptionsAsync() : op.SaveOptions()))
					return false;
			}
			return true;
		}
		
		void cancelButtonClick(object sender, RoutedEventArgs e)
		{
			this.DialogResult = false;
			Close();
		}
		
		public const string DefaultDialogName = "TreeViewOptionsDialog";
		string dialogName;
		
		string LastOpenedPanelIDSetting
		{
			get { return dialogName + ".LastOpenedPanelID"; }
		}
		
		string WindowBoundsSetting
		{
			get { return dialogName + ".WindowBounds"; }
		}
		
		protected override void OnSourceInitialized(EventArgs e)
		{
			base.OnSourceInitialized(e);
		}

		bool initialPanelActivationScheduled;

		/// <summary>The id of the page to open at, instead of the one that was open last.</summary>
		internal string InitialPageId { get; set; }

		static OptionPanelNode Find(IEnumerable<OptionPanelNode> nodes, string id)
		{
			foreach (var node in nodes) {
				if (id.Equals(node.ID, StringComparison.Ordinal))
					return node;
				if (Find(node.Children, id) is { } child)
					return child;
			}
			return null;
		}

		protected override void OnContentRendered(EventArgs e)
		{
			base.OnContentRendered(e);
			if (initialPanelActivationScheduled)
				return;
			initialPanelActivationScheduled = true;

			// Creating an addin's first option panel can load an assembly, parse XAML, or
			// discover external tools. Do it only after the dialog's first frame is visible.
			Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ActivateInitialPanel));
		}

		void ActivateInitialPanel()
		{
			string[] lastOpenedPanelID = SD.PropertyService.Get(LastOpenedPanelIDSetting, "UIOptions/SelectCulture").Split('/');
			
			var topLevelList = (IEnumerable<OptionPanelNode>)treeView.ItemsSource;
			OptionPanelNode lastOpenedPanelNode = null;
			for (int i = 0; i < lastOpenedPanelID.Length; i++) {
				IEnumerable<OptionPanelNode> currentList;
				if (lastOpenedPanelNode == null) {
					currentList = topLevelList;
				} else {
					currentList = lastOpenedPanelNode.Children;
				}
				var nextNode = currentList.FirstOrDefault(op => lastOpenedPanelID[i].Equals(op.ID, StringComparison.Ordinal));
				if (nextNode == null)
					break;
				lastOpenedPanelNode = nextNode;
			}
			if (InitialPageId != null && Find(topLevelList, InitialPageId) is { } page)
				lastOpenedPanelNode = page;
			if (lastOpenedPanelNode != null) {
				lastOpenedPanelNode.IsSelected = true;
			} else {
				// If even default panel is not available, activate first item on first level
				var firstPanel = topLevelList.FirstOrDefault();
				if (firstPanel != null) {
					firstPanel.IsSelected = true;
				}
			}
		}
		
		protected override void OnClosed(EventArgs e)
		{
			lifetimeCancellation.Cancel();
			base.OnClosed(e);
			var selectedPanelNode = treeView.SelectedItem as OptionPanelNode;
			string openedPanelID = "";
			while (selectedPanelNode != null) {
				if (openedPanelID.Length > 0)
					openedPanelID = "/" + openedPanelID;
				openedPanelID = selectedPanelNode.ID + openedPanelID;
				selectedPanelNode = selectedPanelNode.Parent;
			}
			if (openedPanelID == "")
				openedPanelID = "UIOptions/SelectCulture";
			SD.PropertyService.Set(LastOpenedPanelIDSetting, openedPanelID);
			foreach (IDisposable op in optionPanels.OfType<IDisposable>()) {
				op.Dispose();
			}
		}
		
		List<IOptionPanel> optionPanels = new List<IOptionPanel>();
		OptionPanelNode activeNode;
		readonly CancellationTokenSource lifetimeCancellation = new CancellationTokenSource();
		int loadGeneration;
		
		// the page shown now, when it lays itself out to the dialog's height (it then scrolls its own list, not the page)
		IFillsOptionPanelHeight fillsHeight;

		/// <summary>
		/// A page that fills the height keeps the dialog's height while it fits (so only its list scrolls); when the dialog is too small for it, the page scrolls like any other.
		/// The decision depends only on the size of the viewer, so it cannot flip back and forth by itself.
		/// </summary>
		void SetFillsHeight(IFillsOptionPanelHeight page)
		{
			if (fillsHeight != null)
				fillsHeight.MinimumContentHeightChanged -= FillsHeightMinimumChanged;
			fillsHeight = page;
			if (fillsHeight != null)
				fillsHeight.MinimumContentHeightChanged += FillsHeightMinimumChanged;
			UpdateScrollMode();
		}

		void FillsHeightMinimumChanged(object sender, EventArgs e)
		{
			UpdateScrollMode();
		}

		void UpdateScrollMode()
		{
			var decision = OptionPanelHeightPolicy.Decide(
				optionPanelScrollViewer.ActualHeight - optionPanelTitle.ActualHeight,
				fillsHeight == null ? (double?)null : fillsHeight.MinimumContentHeight);
			optionPanelScrollViewer.VerticalScrollBarVisibility = decision.VerticalScrollBar;
			optionPanelContent.Height = decision.ContentHeight;
		}

		void SelectNode(OptionPanelNode node)
		{
			while (!node.OptionPanelDescriptor.HasOptionPanel && node.Children.Count > 0)
				node = node.Children[0];
			
			if (node == activeNode)
				return;
			
			while (activeNode != null) {
				activeNode.IsActive = false;
				activeNode.IsExpanded = false;
				activeNode = activeNode.Parent;
			}
			
			activeNode = node;
			optionPanelTitle.Text = node.Title;
			SetFillsHeight(null);
			optionPanelScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
			optionPanelContent.Content = new TextBlock {
				Text = "Loading…",
				Margin = new Thickness(8)
			};
			
			node.IsExpanded = true;
			node.IsActive = true;
			okButton.IsEnabled = false;
			int generation = ++loadGeneration;
			Dispatcher.BeginInvoke(DispatcherPriority.Background,
				new Action(() => LoadNodeContentAsync(node, generation)));
		}

		async void LoadNodeContentAsync(OptionPanelNode node, int generation)
		{
			if (node != activeNode || !IsLoaded)
				return;
			var stopwatch = Stopwatch.StartNew();
			busyIndicator.IsBusy = true;
			try {
				var content = await node.GetContentAsync(lifetimeCancellation.Token);
				if (node == activeNode && IsLoaded) {
					optionPanelContent.Content = content;
					SetFillsHeight(content as IFillsOptionPanelHeight);
				}
			} catch (OperationCanceledException) when (lifetimeCancellation.IsCancellationRequested) {
				// The dialog was closed while an asynchronous panel was loading.
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex);
			} finally {
				stopwatch.Stop();
				// A newer selection may already be loading; only the current generation clears the indicator.
				if (generation == loadGeneration)
					busyIndicator.IsBusy = false;
				if (generation == loadGeneration && IsLoaded)
					okButton.IsEnabled = true;
				LoggingService.Debug($"Options panel '{node.ID}' loaded in {stopwatch.ElapsedMilliseconds} ms.");
			}
		}
		
		sealed class OptionPanelNode : INotifyPropertyChanged
		{
			public readonly IOptionPanelDescriptor OptionPanelDescriptor;
			public readonly OptionPanelNode Parent;
			TreeViewOptionsDialog dialog;
			
			public OptionPanelNode(IOptionPanelDescriptor optionPanel, TreeViewOptionsDialog dialog)
			{
				this.OptionPanelDescriptor = optionPanel;
				this.dialog = dialog;
			}
			
			public OptionPanelNode(IOptionPanelDescriptor optionPanel, OptionPanelNode parent)
			{
				this.OptionPanelDescriptor = optionPanel;
				this.Parent = parent;
				this.dialog = parent.dialog;
			}
			
			public string ID {
				get { return OptionPanelDescriptor.ID; }
			}
			
			public string Title {
				get { return OptionPanelDescriptor.Label; }
			}
			
			IOptionPanel optionPanel;
			Task<object> contentTask;
			bool optionsLoaded;
			
			public async Task<object> GetContentAsync(CancellationToken cancellationToken)
			{
				if (contentTask == null)
					contentTask = LoadContentAsync(cancellationToken);
				var currentTask = contentTask;
				try {
					return await currentTask;
				} catch {
					// A transient AddIn/file-system failure should be retryable when the user
					// leaves this page and selects it again.
					if (contentTask == currentTask)
						contentTask = null;
					throw;
				}
			}

			async Task<object> LoadContentAsync(CancellationToken cancellationToken)
			{
				if (optionPanel == null)
					optionPanel = OptionPanelDescriptor.OptionPanel;
				if (optionPanel == null)
					return null;
				if (!optionsLoaded) {
					if (optionPanel is IAsyncOptionPanel asyncOptionPanel)
						await asyncOptionPanel.LoadOptionsAsync(cancellationToken);
					else
						optionPanel.LoadOptions();
					optionsLoaded = true;
					dialog.optionPanels.Add(optionPanel);
				}
				return optionPanel.Control;
			}
			
			public ImageSource Image {
				get {
					if (IsActive)
						return PresentationResourceService.GetBitmapSource("Icons.16x16.SelectionArrow");
					if (OptionPanelDescriptor.ChildOptionPanelDescriptors.Any()) {
						if (IsExpanded)
							return PresentationResourceService.GetBitmapSource("Icons.16x16.OpenFolderBitmap");
						else
							return PresentationResourceService.GetBitmapSource("Icons.16x16.ClosedFolderBitmap");
					} else {
						return null;
					}
				}
			}
			
			List<OptionPanelNode> children;
			
			public List<OptionPanelNode> Children {
				get {
					if (children == null) {
						children = OptionPanelDescriptor.ChildOptionPanelDescriptors
							.Select(op => new OptionPanelNode(op, this)).ToList();
					}
					return children;
				}
			}
			
			bool isActive;
			
			public bool IsActive {
				get { return isActive; }
				set {
					if (isActive != value) {
						isActive = value;
						OnPropertyChanged("Image");
					}
				}
			}
			
			bool isExpanded;
			
			public bool IsExpanded {
				get { return isExpanded; }
				set {
					if (isExpanded != value) {
						isExpanded = value;
						OnPropertyChanged("IsExpanded");
						OnPropertyChanged("Image");
					}
					
					if (isExpanded && Parent != null)
						Parent.IsExpanded = true;
				}
			}
			
			bool isSelected;
			
			public bool IsSelected {
				get { return isSelected; }
				set {
					try {
						if (isSelected != value) {
							isSelected = value;
							OnPropertyChanged("IsSelected");
						}
						if (isSelected)
							dialog.SelectNode(this);
					} catch (Exception ex) {
						SD.MessageService.ShowException(ex);
					}
				}
			}
			
			public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
			
			void OnPropertyChanged(string propertyName)
			{
				if (PropertyChanged != null)
					PropertyChanged(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
			}
			
			public override string ToString()
			{
				// used for keyboard navigation and screenreaders
				return this.Title;
			}
		}
	}
}
