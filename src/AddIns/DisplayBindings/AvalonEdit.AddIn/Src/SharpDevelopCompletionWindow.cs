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
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.CodeCompletion;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The code completion window.
	/// </summary>
	public partial class SharpDevelopCompletionWindow : CompletionWindow, ICompletionListWindow
	{
		public ICompletionItem SelectedItem {
			get {
				return ((CodeCompletionDataAdapter)this.CompletionList.SelectedItem).Item;
			}
			set {
				var itemAdapters = this.CompletionList.CompletionData.Cast<CodeCompletionDataAdapter>();
				var item = itemAdapters.FirstOrDefault(a => a.Item == value);
				this.CompletionList.SelectedItem = item;
				this.CompletionList.ScrollIntoView(item);
			}
		}
		
		double ICompletionWindow.Width {
			get { return this.Width; }
			set {
				// Disable virtualization if we use automatic width - this prevents the window from resizing
				// when the user scrolls.
				VirtualizingPanel.SetIsVirtualizing(this.CompletionList.ListBox, !double.IsNaN(value));
				this.Width = value;
				if (double.IsNaN(value)) {
					// enable size-to-width:
					if (this.SizeToContent == SizeToContent.Manual)
						this.SizeToContent = SizeToContent.Width;
					else if (this.SizeToContent == SizeToContent.Height)
						this.SizeToContent = SizeToContent.WidthAndHeight;
				} else {
					// disable size-to-width:
					if (this.SizeToContent == SizeToContent.Width)
						this.SizeToContent = SizeToContent.Manual;
					else if (this.SizeToContent == SizeToContent.WidthAndHeight)
						this.SizeToContent = SizeToContent.Height;
				}
			}
		}
		
		readonly ICompletionItemList itemList;
		
		public ICompletionItemList ItemList {
			get { return itemList; }
		}
		
		public ITextEditor Editor { get; private set; }
		
		public SharpDevelopCompletionWindow(ITextEditor editor, TextArea textArea, ICompletionItemList itemList) : base(textArea)
		{
			if (editor == null)
				throw new ArgumentNullException("editor");
			if (itemList == null)
				throw new ArgumentNullException("itemList");
			
			if (!itemList.ContainsAllAvailableItems) {
				// If more items are available (Ctrl+Space wasn't pressed), show this hint
				this.EmptyText = StringParser.Parse("${res:ICSharpCode.AvalonEdit.AddIn.SharpDevelopCompletionWindow.EmptyText}");
			}
			
			InitializeComponent();
			this.Editor = editor;
			this.itemList = itemList;
			ICompletionItem suggestedItem = itemList.SuggestedItem;
			foreach (ICompletionItem item in itemList.Items) {
				ICompletionData adapter = new CodeCompletionDataAdapter(this, item);
				this.CompletionList.CompletionData.Add(adapter);
				if (item == suggestedItem)
					this.CompletionList.SelectedItem = adapter;
			}
			this.StartOffset -= itemList.PreselectionLength;
			this.EndOffset += itemList.PostselectionLength;

			AddFilterBar();
			var listBox = this.CompletionList.ListBox;
			listBox.ItemTemplate = (DataTemplate)FindResource("CompletionRow");
			listBox.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			// A row is as wide as the window and shortens its texts, so that the one at the end stays in sight.
			ScrollViewer.SetHorizontalScrollBarVisibility(listBox, ScrollBarVisibility.Disabled);
			FitWidth();
			UpdateTypedText(this, EventArgs.Empty);
			if (hidesNotImported)
				ApplyFilter();
			textArea.Caret.PositionChanged += UpdateTypedText;
			CommandManager.AddPreviewExecutedHandler(textArea, CloseOnUndo);
			// The list is filtered only while the window opens, and the word may match nothing from the start.
			Loaded += delegate { UpdateEmptyList(); };
		}

		bool isDetached;

		protected override void DetachEvents()
		{
			isDetached = true;
			this.TextArea.Caret.PositionChanged -= UpdateTypedText;
			CommandManager.RemovePreviewExecutedHandler(this.TextArea, CloseOnUndo);
			base.DetachEvents();
		}

		// The list is for the text that was typed; the caret alone does not say that this is gone.
		void CloseOnUndo(object sender, ExecutedRoutedEventArgs e)
		{
			if (e.Command == ApplicationCommands.Undo || e.Command == ApplicationCommands.Redo)
				Close();
		}

		public static readonly DependencyProperty TypedTextProperty =
			DependencyProperty.Register("TypedText", typeof(string), typeof(SharpDevelopCompletionWindow), new FrameworkPropertyMetadata(""));

		/// <summary>The word in front of the caret, whose letters the rows show in bold.</summary>
		public string TypedText {
			get { return (string)GetValue(TypedTextProperty); }
			set { SetValue(TypedTextProperty, value); }
		}

		void UpdateTypedText(object sender, EventArgs e)
		{
			// The base class follows the caret too, and first: when it closes the window, this handler is still called for the same move.
			if (isDetached)
				return;
			int length = this.TextArea.Caret.Offset - this.StartOffset;
			if (length >= 0 && this.StartOffset + length <= this.TextArea.Document.TextLength)
				this.TypedText = this.TextArea.Document.GetText(this.StartOffset, length);
			UpdateEmptyList();
		}

		FrameworkElement filterBar;
		bool isFilterPressed;

		/// <summary>The description last given to the tool tip, which the base class keeps to itself.</summary>
		internal FrameworkElement ShownDescription { get; set; }

		/// <summary>
		/// A list without entries has nothing to describe, and buttons only while the user has pressed one here and they can bring
		/// entries back. The choice about types that need an import is kept for later windows, and is no reason to show an empty one.
		/// The base class has filtered the list by now: it follows the caret too, and began earlier.
		/// </summary>
		void UpdateEmptyList()
		{
			bool isEmpty = !this.CompletionList.ListBox.HasItems;
			if (isEmpty && ShownDescription?.Parent is ToolTip toolTip)
				toolTip.IsOpen = false;
			if (filterBar != null)
				filterBar.Visibility = !isEmpty || isFilterPressed && allRows.Any(row => row.Name != null && CompletionMatch.Find(row.Name, this.TypedText).Count > 0)
					? Visibility.Visible : Visibility.Collapsed;
			// Nothing is left to show then but the border of the window, which would cover the next line. The window stays open: the word
			// can match again after Backspace. Before the first show it is not for this method to show it.
			if (!IsLoaded || isDetached)
				return;
			bool isShown = !isEmpty || filterBar?.Visibility == Visibility.Visible || !string.IsNullOrEmpty(EmptyText);
			if (IsVisible == isShown)
				return;
			if (!isShown) {
				Hide();
				return;
			}
			Show();
			if (ShownDescription?.Parent is ToolTip { IsOpen: true } shown) {
				// The base class opened it for the new selection while this window was still hidden, and nothing can stand beside that.
				shown.IsOpen = false;
				shown.Content = ShownDescription;
				shown.IsOpen = true;
			}
		}

		CodeCompletionDataAdapter[] allRows;
		readonly HashSet<string> shownKinds = new HashSet<string>();
		bool hidesNotImported;

		/// <summary>
		/// The buttons below the list: one for each kind of item in it, and one for the items that need an import. Lists that say
		/// nothing about their items have none.
		/// </summary>
		void AddFilterBar()
		{
			allRows = this.CompletionList.CompletionData.Cast<CodeCompletionDataAdapter>().ToArray();
			var kinds = allRows.Select(row => row.KindGroup).Where(kind => kind != null).ToHashSet();
			bool canImport = allRows.Any(row => row.NeedsImport);
			if (kinds.Count < 2 && !canImport)
				return;
			var bar = new WrapPanel();
			filterBar = bar;
			if (kinds.Count > 1) {
				foreach (string kind in LanguageServiceCompletionImages.KindGroups.Where(kinds.Contains)) {
					var image = new Image { Source = LanguageServiceCompletionImages.GetImage(kind, null), Width = 16, Height = 16 };
					AddFilter(bar, image, "${res:CodeCompletion.Filter." + kind + "}", false, isOn => {
						if (isOn)
							shownKinds.Add(kind);
						else
							shownKinds.Remove(kind);
					});
				}
			}
			if (canImport) {
				hidesNotImported = !CodeCompletionOptions.ShowNotImported;
				var text = new TextBlock { Text = StringParser.Parse("${res:CodeCompletion.Filter.NotImported}") };
				AddFilter(bar, text, "${res:CodeCompletion.Filter.NotImported.ToolTip}", !hidesNotImported, isOn => {
					CodeCompletionOptions.ShowNotImported = isOn;
					hidesNotImported = !isOn;
				});
			}
			this.Content = null;
			var panel = new DockPanel();
			DockPanel.SetDock(bar, Dock.Bottom);
			panel.Children.Add(bar);
			panel.Children.Add(this.CompletionList);
			this.Content = panel;
		}

		void AddFilter(Panel bar, UIElement content, string toolTip, bool isOn, Action<bool> set)
		{
			var button = new System.Windows.Controls.Primitives.ToggleButton {
				Content = content, IsChecked = isOn, Focusable = false, Padding = new Thickness(3, 1, 3, 1),
				ToolTip = StringParser.Parse(toolTip), Style = (Style)TryFindResource(ToolBar.ToggleButtonStyleKey)
			};
			System.Windows.Automation.AutomationProperties.SetName(button, StringParser.Parse(toolTip));
			button.Click += delegate {
				set(button.IsChecked == true);
				isFilterPressed = true;
				ApplyFilter();
				// The click has made this window the active one; the next key belongs to the editor.
				ActivateParentWindow();
				this.TextArea.Focus();
			};
			bar.Children.Add(button);
		}

		void ApplyFilter()
		{
			var data = this.CompletionList.CompletionData;
			this.CompletionList.ListBox.ItemsSource = null; // it would follow each single change
			data.Clear();
			foreach (var row in allRows) {
				if ((shownKinds.Count == 0 || row.KindGroup != null && shownKinds.Contains(row.KindGroup)) && !(hidesNotImported && row.NeedsImport))
					data.Add(row);
			}
			// The list filters what it shows already as long as the word only grows: another word makes it begin anew.
			this.CompletionList.SelectItem("\n");
			this.CompletionList.SelectItem(this.TypedText);
			UpdateEmptyList();
		}

		const double NarrowestWindow = 250, WidestWindow = 600;

		/// <summary>
		/// Makes room for the longest name and the longest text at the end of a row. Only these two are measured: a list may
		/// have thousands of rows.
		/// </summary>
		void FitWidth()
		{
			string name = "", trailing = "";
			foreach (CodeCompletionDataAdapter row in this.CompletionList.CompletionData) {
				string rowName = row.Name + row.Detail;
				if (rowName.Length > name.Length)
					name = rowName;
				if (row.TrailingText is { } text && text.Length > trailing.Length)
					trailing = text;
			}
			// The icon, the margins, the scroll bar and the wider bold letters.
			this.Width = Math.Clamp(Measure(name) + Measure(trailing) + 80, NarrowestWindow, WidestWindow);
		}

		static double Measure(string text)
		{
			var block = new TextBlock { Text = text };
			block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return block.DesiredSize.Width;
		}
		
		public static readonly DependencyProperty EmptyTextProperty =
			DependencyProperty.Register("EmptyText", typeof(string), typeof(SharpDevelopCompletionWindow),
			                            new FrameworkPropertyMetadata());
		/// <summary>
		/// The text thats is displayed when the <see cref="ItemList" /> is empty.
		/// </summary>
		public string EmptyText {
			get { return (string)GetValue(EmptyTextProperty); }
			set { SetValue(EmptyTextProperty, value); }
		}
		
		protected override void OnSourceInitialized(EventArgs e)
		{
			base.OnSourceInitialized(e);
			if (itemList.PreselectionLength > 0 && itemList.SuggestedItem == null) {
				string preselection = this.TextArea.Document.GetText(this.StartOffset, this.EndOffset - this.StartOffset);
				this.CompletionList.SelectItem(preselection);
			}
		}
		
		bool isChosen;

		bool LeavesItem(bool isEnter)
			=> itemList is LanguageServiceCompletionItemList list
			&& list.LeavesItem((this.CompletionList.SelectedItem as CodeCompletionDataAdapter)?.Item, this.TypedText, isChosen, isEnter);

		protected override void OnKeyDown(KeyEventArgs e)
		{
			// Unhandled the key goes on to the editor. Without a match there is nothing to take, and the base class would lose the key.
			if (!e.Handled && (e.Key == Key.Enter && LeavesItem(true) || e.Key is Key.Enter or Key.Tab && this.CompletionList.SelectedItem == null)) {
				Close();
				return;
			}
			if (!e.Handled && e.Key == Key.Enter && itemList is LanguageServiceCompletionItemList list
			    && list.MakesNewLine((this.CompletionList.SelectedItem as CodeCompletionDataAdapter)?.Item)) {
				// Unhandled here too: the editor makes the new line behind the word.
				this.CompletionList.RequestInsertion(e);
				return;
			}
			if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
				isChosen = true;
			base.OnKeyDown(e);
		}

		protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
		{
			isChosen = true;
			base.OnPreviewMouseDown(e);
		}

		protected override void OnTextInput(TextCompositionEventArgs e)
		{
			base.OnTextInput(e);
			if (!e.Handled) {
				foreach (char c in e.Text) {
					var result = itemList.ProcessInput(c);
					// The service knows better which keys take this item.
					if (result == CompletionItemListKeyResult.InsertionKey
					    && (this.CompletionList.SelectedItem as CodeCompletionDataAdapter)?.IsCommitCharacter(c) == false)
						result = CompletionItemListKeyResult.Cancel;
					if (result == CompletionItemListKeyResult.InsertionKey && LeavesItem(false))
						result = CompletionItemListKeyResult.Cancel;
					switch (result) {
						case CompletionItemListKeyResult.BeforeStartKey:
							this.ExpectInsertionBeforeStart = true;
							break;
						case CompletionItemListKeyResult.NormalKey:
							break;
						case CompletionItemListKeyResult.InsertionKey:
							this.CompletionList.RequestInsertion(e);
							return;
						case CompletionItemListKeyResult.Cancel:
							Close();
							return;
					}
				}
			}
		}
	}
	
	/// <summary>The name in a row: the letters that match the typed ones bold, a deprecated name struck through.</summary>
	sealed class CompletionNameText : TextBlock
	{
		public static readonly DependencyProperty ItemProperty =
			DependencyProperty.Register("Item", typeof(object), typeof(CompletionNameText), new FrameworkPropertyMetadata(null, Changed));
		public static readonly DependencyProperty TypedTextProperty =
			DependencyProperty.Register("TypedText", typeof(string), typeof(CompletionNameText), new FrameworkPropertyMetadata(null, Changed));

		public object Item {
			get { return GetValue(ItemProperty); }
			set { SetValue(ItemProperty, value); }
		}

		public string TypedText {
			get { return (string)GetValue(TypedTextProperty); }
			set { SetValue(TypedTextProperty, value); }
		}

		static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
		{
			((CompletionNameText)d).Fill();
		}

		void Fill()
		{
			Inlines.Clear();
			var row = Item as CodeCompletionDataAdapter;
			if (row == null || string.IsNullOrEmpty(row.Name))
				return;
			string name = row.Name;
			int done = 0;
			foreach (var (start, length) in CompletionMatch.Find(name, TypedText)) {
				Add(name.Substring(done, start - done), row, FontWeights.Normal);
				Add(name.Substring(start, length), row, FontWeights.Bold);
				done = start + length;
			}
			Add(name.Substring(done), row, FontWeights.Normal);
		}

		void Add(string text, CodeCompletionDataAdapter row, FontWeight weight)
		{
			if (text.Length == 0)
				return;
			var run = new System.Windows.Documents.Run(text) { FontWeight = weight };
			if (row.IsDeprecated)
				run.TextDecorations = System.Windows.TextDecorations.Strikethrough;
			Inlines.Add(run);
		}
	}

	sealed class CodeCompletionDataAdapter : ICompletionData, INotifyPropertyChanged
	{
		readonly SharpDevelopCompletionWindow window;
		readonly ICompletionItem item;
		readonly IFancyCompletionItem fancyCompletionItem;
		
		public CodeCompletionDataAdapter(SharpDevelopCompletionWindow window, ICompletionItem item)
		{
			if (window == null)
				throw new ArgumentNullException("window");
			if (item == null)
				throw new ArgumentNullException("item");
			this.window = window;
			this.item = item;
			this.fancyCompletionItem = item as IFancyCompletionItem;
			this.details = item as ICompletionItemDetails;
			if (details != null) {
				details.SignatureRenderer = XmlDoc.XmlDocTooltipProvider.CreateDescription;
				usage = Math.Min(0.9, CodeCompletionDataUsageCache.GetPriority("item" + item.Text, true));
			}
		}

		readonly ICompletionItemDetails details;

		/// <summary>The name to show, or null for an item that brings a control of its own.</summary>
		public string Name {
			get { return Content as string; }
		}

		public object OtherContent {
			get { return Content is string ? null : Content; }
		}

		public string Detail {
			get { return details?.Detail; }
		}

		public string TrailingText {
			get { return details?.TrailingText; }
		}

		public bool IsDeprecated {
			get { return details?.IsDeprecated == true; }
		}

		public bool NeedsImport {
			get { return details?.NeedsImport == true; }
		}

		public string KindGroup {
			get { return details?.KindGroup; }
		}

		public bool? IsCommitCharacter(char key)
		{
			return details?.IsCommitCharacter(key);
		}

		// Among equally good matches the one that was taken more often is selected. At most 1, and below one the service preselects.
		readonly double usage;
		
		public ICompletionItem Item {
			get { return item; }
		}
		
		public string Text {
			get { return item.Text; }
		}
		
		public object Content {
			get {
				return (fancyCompletionItem != null) ? fancyCompletionItem.Content : item.Text;
			}
		}
		
		public object Description {
			get {
				object description = (fancyCompletionItem != null) ? fancyCompletionItem.Description : item.Description;
				if (description is string text)
					description = text.Length > 0 ? new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 500 } : null;
				if (description is UIElement element)
					description = window.ShownDescription = InThemeColors(element);
				return description;
			}
		}

		/// <summary>The window's tool tip takes the colors of the system; the description needs those of the theme, as the editor's
		/// own tool tips have, because the colors of the code are made for them.</summary>
		static FrameworkElement InThemeColors(UIElement description)
		{
			// An item that keeps its description, as a snippet does, gets the frame it is in already.
			if ((description as FrameworkElement)?.Parent is Border earlier)
				return earlier;
			Brush background = ICSharpCode.Core.Presentation.ThemeBrush.Get(SystemColors.InfoBrushKey), foreground = ICSharpCode.Core.Presentation.ThemeBrush.Get(SystemColors.InfoTextBrushKey);
			var frame = new Border { Child = description, Background = background };
			System.Windows.Documents.TextElement.SetForeground(frame, foreground);
			var viewerStyle = new Style(typeof(FlowDocumentScrollViewer));
			viewerStyle.Setters.Add(new Setter(Control.ForegroundProperty, foreground));
			frame.Resources.Add(typeof(FlowDocumentScrollViewer), viewerStyle);
			frame.Loaded += delegate {
				if (frame.Parent is ToolTip toolTip) {
					toolTip.Background = background;
					toolTip.Foreground = foreground;
				}
			};
			return frame;
		}
		
		public ImageSource Image {
			get {
				IImage image = item.Image;
				return image != null ? image.ImageSource : null;
			}
		}
		
		public double Priority {
			get { return Math.Max(item.Priority, usage); }
		}
		
		public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
		{
			CompletionContext context = new CompletionContext {
				Editor = window.Editor,
				StartOffset = window.StartOffset,
				EndOffset = window.EndOffset
			};
			TextCompositionEventArgs txea = insertionRequestEventArgs as TextCompositionEventArgs;
			KeyEventArgs kea = insertionRequestEventArgs as KeyEventArgs;
			if (txea != null && txea.Text.Length > 0)
				context.CompletionChar = txea.Text[0];
			else if (kea != null && kea.Key == Key.Tab)
				context.CompletionChar = '\t';
			if (details != null)
				CodeCompletionDataUsageCache.IncrementUsage("item" + item.Text);
			window.ItemList.Complete(context, item);
			if (context.CompletionCharHandled && txea != null)
				txea.Handled = true;
		}
		
		// This is required to work around http://support.microsoft.com/kb/938416/en-us
		event System.ComponentModel.PropertyChangedEventHandler INotifyPropertyChanged.PropertyChanged {
			add { }
			remove { }
		}
	}
}
