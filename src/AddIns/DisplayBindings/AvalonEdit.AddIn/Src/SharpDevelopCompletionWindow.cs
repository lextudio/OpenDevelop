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

			var listBox = this.CompletionList.ListBox;
			listBox.ItemTemplate = (DataTemplate)FindResource("CompletionRow");
			listBox.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			FitWidth();
			UpdateTypedText(this, EventArgs.Empty);
			textArea.Caret.PositionChanged += UpdateTypedText;
		}

		protected override void DetachEvents()
		{
			this.TextArea.Caret.PositionChanged -= UpdateTypedText;
			base.DetachEvents();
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
			int length = this.TextArea.Caret.Offset - this.StartOffset;
			if (length >= 0 && this.StartOffset + length <= this.TextArea.Document.TextLength)
				this.TypedText = this.TextArea.Document.GetText(this.StartOffset, length);
		}

		const double WidestWindow = 600;

		/// <summary>
		/// Makes room for the longest name and the longest text at the end of a row. Only these two are measured: a list may
		/// have thousands of rows. Lists without such texts keep the width they always had.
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
			if (trailing.Length == 0 && !this.CompletionList.CompletionData.Cast<CodeCompletionDataAdapter>().Any(row => row.Detail != null))
				return;
			// The icon, the margins, the scroll bar and the wider bold letters.
			this.Width = Math.Clamp(Measure(name) + Measure(trailing) + 80, this.Width, WidestWindow);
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
		
		protected override void OnTextInput(TextCompositionEventArgs e)
		{
			base.OnTextInput(e);
			if (!e.Handled) {
				foreach (char c in e.Text) {
					switch (itemList.ProcessInput(c)) {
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
	
	/// <summary>The name in a row: the letters that match the typed ones bold, a deprecated name struck through, its detail behind it.</summary>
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
			if (!string.IsNullOrEmpty(row.Detail))
				Inlines.Add(new System.Windows.Documents.Run(row.Detail));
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
			if (details != null)
				details.SignatureRenderer = XmlDoc.XmlDocTooltipProvider.CreateDescription;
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
				return (fancyCompletionItem != null) ? fancyCompletionItem.Description : item.Description;
			}
		}
		
		public ImageSource Image {
			get {
				IImage image = item.Image;
				return image != null ? image.ImageSource : null;
			}
		}
		
		public double Priority {
			get { return item.Priority; }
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
