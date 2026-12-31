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
using System.Collections.ObjectModel;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.AvalonEdit.Search;
using ICSharpCode.AvalonEdit.TextMate;
using ICSharpCode.AvalonEdit.Utils;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.Internal.ConditionEvaluators;
using ICSharpCode.SharpDevelop.LanguageServices;
using LeXtudio.OpenDevelop.VSEditor;
using Microsoft.VisualStudio.Text;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Widgets.MyersDiff;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Integrates AvalonEdit with SharpDevelop.
	/// Also provides support for Split-View (showing two AvalonEdit instances using the same TextDocument)
	/// </summary>
	[TextEditorService, ViewContentService]
	public class CodeEditor
		: Grid, IDisposable, ICSharpCode.SharpDevelop.Gui.IEditable, IFileDocumentProvider, ICSharpCode.SharpDevelop.Gui.IPositionable, IServiceProvider
	{
		const string contextMenuPath = "/SharpDevelop/ViewContent/AvalonEdit/ContextMenu";
		
		QuickClassBrowser quickClassBrowser;
		readonly CodeEditorView primaryTextEditor;
		readonly CodeEditorAdapter primaryTextEditorAdapter;
		readonly IconBarManager iconBarManager;
		readonly TextMarkerService textMarkerService;
		readonly IChangeWatcher changeWatcher;
		readonly AvalonTextBuffer vsTextBuffer;
		ErrorPainter errorPainter;
		LanguageDiagnosticsRenderer languageDiagnosticsRenderer;
		DocumentColorizingTransformer semanticColorizer;
		OpenLensRenderer openLensRenderer;
		
		public CodeEditorView PrimaryTextEditor {
			get { return primaryTextEditor; }
		}
		
		public CodeEditorView ActiveTextEditor {
			get { return primaryTextEditor; }
		}
		
		TextDocument document;
		
		public TextDocument Document {
			get {
				return document;
			}
			private set {
				if (document != value) {
					document = value;
					
					if (DocumentChanged != null) {
						DocumentChanged(this, EventArgs.Empty);
					}
				}
			}
		}
		
		public event EventHandler DocumentChanged;
		
		[Obsolete("Use CodeEditor.Document instead; TextDocument now directly implements IDocument")]
		public IDocument DocumentAdapter {
			get { return this.Document; }
		}
		
		public ITextEditor PrimaryTextEditorAdapter {
			get { return primaryTextEditorAdapter; }
		}
		
		public ITextEditor ActiveTextEditorAdapter {
			get { return this.ActiveTextEditor.Adapter; }
		}
		
		public IconBarManager IconBarManager {
			get { return iconBarManager; }
		}
		
		FileName fileName;
		
		static readonly OpenDevelop.EditorConfigResolver.IEditorConfigResolver editorConfigResolver = new OpenDevelop.EditorConfigResolver.EditorConfigResolver();

		/// <summary>The .editorconfig configuration of this document, resolved when the file name is set; null for an untitled document.</summary>
		internal OpenDevelop.EditorConfigResolver.EffectiveEditorConfiguration EditorConfiguration { get; private set; }

		/// <summary>
		/// Reads the .editorconfig files of this document again and applies the result: indentation on the editor and the save rules
		/// for the next save. Nothing is written and the text is not touched. Returns false, having done nothing, for a document
		/// that has no file name yet.
		/// </summary>
		internal bool ReloadEditorConfiguration()
		{
			if (fileName == null)
				return false;
			EditorConfiguration = editorConfigResolver.Resolve(fileName.ToString());
			primaryTextEditorAdapter.ReapplyEditorConfigIndentation();
			return true;
		}

		public FileName FileName {
			get { return fileName; }
			set {
				// FileName ignores case, but a name that differs in case only is a new one.
				if (!string.Equals(fileName, value, StringComparison.Ordinal)) {
					fileName = value;
					this.document.FileName = fileName;
					EditorConfiguration = fileName != null ? editorConfigResolver.Resolve(fileName.ToString()) : null;
					
					vsTextBuffer.ChangeContentType(ContentTypeFor(fileName), editTag: null);
					
					primaryTextEditorAdapter.FileNameChanged();
					
					if (this.errorPainter == null) {
						this.errorPainter = new ErrorPainter(primaryTextEditorAdapter);
					} else {
						this.errorPainter.UpdateErrors();
					}
					languageDiagnosticsRenderer.RefreshForFile();
					if (changeWatcher != null) {
						changeWatcher.Initialize(this.Document, value);
					}
					UpdateSyntaxHighlighting(value);
					FetchParseInformation();
				}
			}
		}
		
		/// <summary>Maps a file extension to the VS editor content type exposed on the buffer
		/// (vs-editor-api.md section 19) - a small stand-in until a fuller language-binding
		/// mapping lands.</summary>
		static Microsoft.VisualStudio.Utilities.IContentType ContentTypeFor(FileName fileName)
		{
			switch (fileName.GetExtension().ToLowerInvariant()) {
				case ".cs":
					return AvalonContentTypeRegistry.CSharp;
				case ".vb":
					return AvalonContentTypeRegistry.Basic;
				case ".fs":
				case ".fsx":
					return AvalonContentTypeRegistry.FSharp;
				case ".xaml":
					return AvalonContentTypeRegistry.Xaml;
				case ".xml":
					return AvalonContentTypeRegistry.Xml;
				default:
					return AvalonContentTypeRegistry.Text;
			}
		}

		/// <summary>The type/member navigation combo is a code-editor affordance; markup files
		/// (XAML and its variants) do not show it, matching Visual Studio's XAML editor.</summary>
		static bool HidesNavigationBar(FileName fileName)
		{
			switch (fileName.GetExtension().ToLowerInvariant()) {
				case ".xaml":
				case ".axaml":
				case ".mxaml":
					return true;
				default:
					return false;
			}
		}
		
		void UpdateSyntaxHighlighting(FileName fileName)
		{
			// Colouring comes from the TextMate grammar registered for the file's extension plus the language
			// service's semantic tokens; there is no XSHD highlighting and no fallback to it. A file without a
			// grammar (or whose grammar fails) is shown uncolored.
			var textMateColorizer = TextMateGrammarService.TryCreate(document, primaryTextEditor.TextArea.TextView);

			primaryTextEditor.SyntaxHighlighting = null;
			foreach (var colorizer in primaryTextEditor.TextArea.TextView.LineTransformers.OfType<TextMateHighlightingColorizer>())
				colorizer.Dispose();
			primaryTextEditor.TextArea.TextView.LineTransformers.RemoveAll(t => t is HighlightingColorizer || t is TextMateHighlightingColorizer);
			if (textMateColorizer != null)
				primaryTextEditor.TextArea.TextView.LineTransformers.Insert(0, textMateColorizer);
			// For an editor's extensions, and for what only gets the document (IBracketSearcher), in both views of a split.
			foreach (var services in new[] { primaryTextEditor.TextArea.TextView.Services, document.ServiceProvider as IServiceContainer }) {
				services?.RemoveService(typeof(ITextKindService));
				if (textMateColorizer != null)
					services?.AddService(typeof(ITextKindService), new TextMateTextKinds(document, textMateColorizer));
			}
			if (semanticColorizer != null) {
				primaryTextEditor.TextArea.TextView.LineTransformers.Remove(semanticColorizer);
				(semanticColorizer as IDisposable)?.Dispose();
			}
			semanticColorizer = LanguageServiceSemanticColorizer.Create(document, primaryTextEditor.TextArea.TextView, fileName);
			if (semanticColorizer != null) {
				// Before the text markers, whose colours (faded unused code, an extension's classification tags) are
				// drawn over the syntax colours, not under them.
				var transformers = primaryTextEditor.TextArea.TextView.LineTransformers;
				int markers = transformers.IndexOf(textMarkerService);
				if (markers >= 0)
					transformers.Insert(markers, semanticColorizer);
				else
					transformers.Add(semanticColorizer);
			}

			openLensRenderer?.Dispose();
			openLensRenderer = OpenLensRenderer.Create(document, primaryTextEditor.TextArea.TextView, fileName);

			// Named colours that are not syntax (breakpoint, current statement) are read through the document's
			// IHighlighter service; it carries only the user's customizations and colours no text.
			var serviceContainer = document.GetRequiredService<IServiceContainer>();
			if (serviceContainer.GetService(typeof(IHighlighter)) is IDisposable oldNamedColors) {
				serviceContainer.RemoveService(typeof(IHighlighter));
				oldNamedColors.Dispose();
			}
			serviceContainer.AddService(typeof(IHighlighter),
				new CustomizingHighlighter(new MultiHighlighter(document), CustomizedHighlightingColor.FetchCustomizations(null)));

			primaryTextEditor.UpdateCustomizedHighlighting();
		}

		public void Redraw(ISegment segment, DispatcherPriority priority)
		{
			primaryTextEditor.TextArea.TextView.Redraw(segment, priority);
		}
		
		const double minRowHeight = 40;
		
		public CodeEditor()
		{
			CodeEditorOptions.Instance.PropertyChanged += CodeEditorOptions_Instance_PropertyChanged;
			CustomizedHighlightingColor.ActiveColorsChanged += CustomizedHighlightingColor_ActiveColorsChanged;
			SD.ParserService.ParseInformationUpdated += ParserServiceParseInformationUpdated;
			IdeThemeService.ThemeChanged += OnIdeThemeChanged;
			CustomSyntaxThemes.Changed += OnCustomSyntaxThemesChanged;
			
			this.FlowDirection = FlowDirection.LeftToRight; // code editing is always left-to-right
			this.document = new TextDocument();
			document.TextChanged += delegate { ScheduleCommentTagScan(); };
			commentTagTimer.Tick += delegate { ScanCommentTags(); FollowOutline(); };
			var documentServiceContainer = document.GetRequiredService<IServiceContainer>();
			
			textMarkerService = new TextMarkerService(document);
			documentServiceContainer.AddService(typeof(ITextMarkerService), textMarkerService);
			
			iconBarManager = new IconBarManager();
			documentServiceContainer.AddService(typeof(IBookmarkMargin), iconBarManager);
			
			// VS editor API compatibility (vs-editor-api.md section 28-29): expose this document
			// as an ITextBuffer through the standard service lookup chain - TextArea.GetService
			// falls back to TextView.GetService, which falls back to the document's service
			// container - so an extension can write editor.GetService<ITextBuffer>() and reach the
			// exact buffer wrapping this document. One buffer per document, shared by all views.
			vsTextBuffer = AvalonTextBufferRegistry.GetOrCreate(document, AvalonContentTypeRegistry.Text);
			documentServiceContainer.AddService(typeof(ITextBuffer), vsTextBuffer);
			// The option registry (definitions, defaults, scopes), as the editor's IEditorOptionsFactoryService.
			documentServiceContainer.AddService(typeof(Microsoft.VisualStudio.Text.Editor.IEditorOptionsFactoryService), AvalonEditorOptionsFactoryService.Default);
			
			if (CodeEditorOptions.Instance.EnableChangeMarkerMargin) {
				changeWatcher = new DefaultChangeWatcher();
			}
			primaryTextEditor = CreateTextEditor();
			primaryTextEditorAdapter = (CodeEditorAdapter)primaryTextEditor.TextArea.GetService(typeof(ITextEditor));
			Debug.Assert(primaryTextEditorAdapter != null);
			languageDiagnosticsRenderer = new LanguageDiagnosticsRenderer(primaryTextEditorAdapter, vsTextBuffer);
			
			this.ColumnDefinitions.Add(new ColumnDefinition());
			this.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			this.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = minRowHeight });
			SetRow(primaryTextEditor, 1);
			
			this.Children.Add(primaryTextEditor);
		}
		
		/// <summary>
		/// The editor's right, top, bottom and bottom-right-corner margin containers. The first such margin wraps the text
		/// editor in a DockPanel at its grid cell; an editor without them keeps its plain layout.
		/// </summary>
		sealed class MarginHost : ICSharpCode.SharpDevelop.Extensibility.ITextViewMarginHost
		{
			readonly CodeEditor owner;
			readonly CodeEditorView view;
			Panel top, right, bottom, corner;

			public MarginHost(CodeEditor owner, CodeEditorView view)
			{
				this.owner = owner;
				this.view = view;
			}

			void EnsureLayout()
			{
				if (top != null)
					return;
				int row = GetRow(view);
				owner.Children.Remove(view);
				// Top and Bottom margins sit side by side, as in VS, and Star ones share the row's leftover width.
				top = new ICSharpCode.SharpDevelop.Extensibility.MarginRowPanel();
				right = new StackPanel { Orientation = Orientation.Horizontal };
				bottom = new ICSharpCode.SharpDevelop.Extensibility.MarginRowPanel();
				corner = new StackPanel { Orientation = Orientation.Horizontal };
				var bottomRow = new DockPanel { LastChildFill = true };
				DockPanel.SetDock(corner, Dock.Right);
				bottomRow.Children.Add(corner);
				bottomRow.Children.Add(bottom);
				var dock = new DockPanel { LastChildFill = true };
				DockPanel.SetDock(top, Dock.Top);
				DockPanel.SetDock(bottomRow, Dock.Bottom);
				DockPanel.SetDock(right, Dock.Right);
				dock.Children.Add(top);
				dock.Children.Add(bottomRow);
				dock.Children.Add(right);
				dock.Children.Add(view);
				SetRow(dock, row);
				owner.Children.Add(dock);
			}

			public void AddMargin(OpenDevelop.Extensibility.Editor.TextViewMarginContainer container, FrameworkElement margin)
			{
				EnsureLayout();
				Panel panel = container == OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Top ? top
					: container == OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Right ? right
					: container == OpenDevelop.Extensibility.Editor.TextViewMarginContainer.Bottom ? bottom
					: container == OpenDevelop.Extensibility.Editor.TextViewMarginContainer.BottomRightCorner ? corner
					: throw new ArgumentOutOfRangeException(nameof(container), container, null);
				panel.Children.Add(margin);
			}

			public void RemoveMargin(FrameworkElement margin)
			{
				top?.Children.Remove(margin);
				right?.Children.Remove(margin);
				bottom?.Children.Remove(margin);
				corner?.Children.Remove(margin);
			}
		}

		void CodeEditorOptions_Instance_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			if (e.PropertyName == "EnableQuickClassBrowser")
				FetchParseInformation();
			// A new syntax theme is applied by rebuilding the highlighting pipeline, like an IDE theme change.
			if ((e.PropertyName == "LightSyntaxTheme" || e.PropertyName == "DarkSyntaxTheme") && fileName != null)
				UpdateSyntaxHighlighting(fileName);
			if (e.PropertyName == "EnableOpenLens" && fileName != null)
				UpdateSyntaxHighlighting(fileName);
		}
		
		void CustomizedHighlightingColor_ActiveColorsChanged(object sender, EventArgs e)
		{
			// CustomizableHighlightingColorizer loads the new values automatically, we just need
			// to force a refresh in AvalonEdit.
			primaryTextEditor.UpdateCustomizedHighlighting();
			foreach (var bookmark in SD.BookmarkManager.GetBookmarks(fileName).OfType<SDMarkerBookmark>())
				bookmark.SetMarker();
		}
		
		void OnIdeThemeChanged(object sender, string theme)
		{
			// Rebuild the highlighting pipeline so the TextMate colorizer picks up the new IDE theme.
			if (fileName != null) {
				UpdateSyntaxHighlighting(fileName);
				foreach (var bookmark in SD.BookmarkManager.GetBookmarks(fileName).OfType<SDMarkerBookmark>())
					bookmark.SetMarker();
			}
		}
		
		// A custom syntax theme was saved, renamed or deleted: the one in use may be it, so recolour.
		void OnCustomSyntaxThemesChanged(object sender, EventArgs e)
		{
			if (!Dispatcher.CheckAccess()) {
				Dispatcher.BeginInvoke(new Action(() => OnCustomSyntaxThemesChanged(sender, e)));
				return;
			}
			if (fileName != null)
				UpdateSyntaxHighlighting(fileName);
		}

		/// <summary>
		/// This method is called to create a new text editor view (=once for the primary editor; and whenever splitting the editor)
		/// </summary>
		protected virtual CodeEditorView CreateTextEditor()
		{
			CodeEditorView codeEditorView = new CodeEditorView();
			codeEditorView.Options.HighlightCurrentLine = true;
			CodeEditorAdapter adapter = new CodeEditorAdapter(this, codeEditorView);
			codeEditorView.Adapter = adapter;
			codeEditorView.Document = document;
			TextView textView = codeEditorView.TextArea.TextView;
			textView.Services.AddService(typeof(ITextEditor), adapter);
			// VS editor API compatibility (vs-editor-api.md section 28-29, Milestone 6): one
			// AvalonTextView per split-view TextArea, registered on that view's own service
			// container (not the document's) since ITextView is inherently per-view, unlike the
			// per-document ITextBuffer registered above in the constructor.
			textView.Services.AddService(typeof(Microsoft.VisualStudio.Text.Editor.ITextView),
				AvalonTextViewRegistry.GetOrCreate(vsTextBuffer, codeEditorView.TextArea));
			textView.Services.AddService(typeof(CodeEditor), this);
			textView.Services.AddService(typeof(ICSharpCode.SharpDevelop.Gui.IEditable), this);
			textView.Services.AddService(typeof(ICSharpCode.SharpDevelop.Gui.IPositionable), this);
			textView.Services.AddService(typeof(IFileDocumentProvider), this);
			
			codeEditorView.TextArea.TextEntering += TextAreaTextEntering;
			codeEditorView.TextArea.TextEntered += TextAreaTextEntered;
			codeEditorView.TextArea.Caret.PositionChanged += TextAreaCaretPositionChanged;
			codeEditorView.TextArea.SelectionChanged += TextAreaSelectionChanged;
			codeEditorView.TextArea.GotKeyboardFocus += (sender, _) => {
				// The status bar still shows the document that had the focus before.
				ShowInsertMode((TextArea)sender);
				if (document != null && !document.IsInUpdate) {
					ShowCaretPosition();
					HandleSelectionChanged();
				}
			};
			CommandManager.AddPreviewExecutedHandler(codeEditorView.TextArea, ToggleOverstrike);
			CommandManager.AddPreviewCanExecuteHandler(codeEditorView.TextArea, DisableWhereOnlyToRead);
			codeEditorView.TextArea.DefaultInputHandler.CommandBindings.Add(
				new CommandBinding(CustomCommands.CtrlSpaceCompletion, OnCodeCompletion));
			codeEditorView.TextArea.DefaultInputHandler.CommandBindings.Add(
				new CommandBinding(CustomCommands.CtrlShiftSpaceInsight, OnCodeInsight));
			SearchPanel.Install(codeEditorView.TextArea);
			
			textView.BackgroundRenderers.Add(textMarkerService);
			textView.LineTransformers.Add(textMarkerService);
			
			textView.Services.AddService(typeof(IEditorUIService), new AvalonEditEditorUIService(textView));
			textView.Services.AddService(typeof(ICommentSyntaxService), new TextMateCommentSyntax(() => adapter.FileName));
			
			var iconBar = new IconBarMargin(iconBarManager);
			// Extension margins can be placed against it (VS's MarginPlacement.KnownValues.Glyph).
			ICSharpCode.SharpDevelop.Extensibility.ExtensionTextViewMargin.SetMarginName(iconBar, OpenDevelop.Extensibility.Editor.MarginPlacement.KnownValues.Glyph.Name);
			codeEditorView.TextArea.LeftMargins.Insert(0, iconBar);
			textView.ElementGenerators.Add(new InlineBookmarkGlyphGenerator(iconBarManager, textView));
			textView.Services.AddService(typeof(InlineCompletionController),
				new InlineCompletionController(codeEditorView.TextArea, () => FileName?.ToString()));
			
			if (changeWatcher != null) {
				codeEditorView.TextArea.LeftMargins.Add(new ChangeMarkerMargin(changeWatcher));
			}
			textView.Services.AddService(typeof(EnhancedScrollBar), new EnhancedScrollBar(codeEditorView, textMarkerService, changeWatcher));
			textView.Services.AddService(typeof(ICSharpCode.SharpDevelop.Extensibility.ITextViewMarginHost), new MarginHost(this, codeEditorView));
			
			codeEditorView.TextArea.MouseRightButtonDown += TextAreaMouseRightButtonDown;
			codeEditorView.TextArea.ContextMenuOpening += TextAreaContextMenuOpening;
			codeEditorView.TextArea.TextCopied += textEditor_TextArea_TextCopied;
			
			return codeEditorView;
		}
		
		void textEditor_TextArea_TextCopied(object sender, TextEventArgs e)
		{
			ContextActions.ClipboardRingService.PutInClipboardRing(e.Text);
		}

		protected virtual void DisposeTextEditor(CodeEditorView textEditor)
		{
			(textEditor.TextArea.TextView.GetService(typeof(InlineCompletionController)) as IDisposable)?.Dispose();
			foreach (var d in textEditor.TextArea.LeftMargins.OfType<IDisposable>())
				d.Dispose();
			foreach (var d in textEditor.TextArea.TextView.ElementGenerators.OfType<IDisposable>().ToList())
				d.Dispose();
			textEditor.TextArea.GetRequiredService<EnhancedScrollBar>().Dispose();
			var highlighter = textEditor.TextArea.GetService<IHighlighter>();
			if (highlighter != null)
				highlighter.Dispose();
			textEditor.Dispose();
			// The window's focus scope keeps pointing at the text area of the last closed editor until another element
			// takes the focus, and the text area keeps the whole editor with its document: a closed 10 MB file left 80 MB
			// reachable (doc/technotes/avalonedit-performance.md, leak L2). Forget it, and let go of the document either
			// way, which frees the height tree and the visual lines even while something else still holds the control.
			ForgetFocusedTextArea(textEditor.TextArea);
			textEditor.Document = null;
		}

		static void ForgetFocusedTextArea(TextArea textArea)
		{
			// The editor may or may not be detached from the window by now, so ask the scope it is in and the window.
			foreach (var scope in new[] { FocusManager.GetFocusScope(textArea), SD.Workbench?.MainWindow }) {
				if (scope != null && ReferenceEquals(FocusManager.GetFocusedElement(scope), textArea))
					FocusManager.SetFocusedElement(scope, null);
			}
		}

		/// <summary>How long the context menu waits for the kind of symbol at the caret, which decides on some of its items.</summary>
		internal static readonly TimeSpan ContextMenuDelay = TimeSpan.FromSeconds(1);

		async void TextAreaContextMenuOpening(object sender, ContextMenuEventArgs e)
		{
			ITextEditor adapter = GetAdapterFromSender(sender);
			try {
				await SymbolTypeAtCaretConditionEvaluator.PrepareAsync(adapter, ContextMenuDelay);
				if (adapter.Document == null) // closed meanwhile
					return;
				if (MenuService.IsFromKeyboard(e) && sender is TextArea textArea)
					MenuService.ShowContextMenuBelow(textArea.TextView, CaretMenuPlace.Of(textArea), adapter, contextMenuPath);
				else
					MenuService.ShowContextMenu(sender as UIElement, adapter, contextMenuPath);
			} catch (Exception ex) {
				MessageService.ShowException(ex);
			}
		}
		
		void TextAreaMouseRightButtonDown(object sender, MouseButtonEventArgs e)
		{
			TextEditor textEditor = GetTextEditorFromSender(sender);
			var position = textEditor.GetPositionFromPoint(e.GetPosition(textEditor));
			if (position.HasValue) {
				textEditor.TextArea.Caret.Position = position.Value;
			}
		}
		
		/// <summary>
		/// Use fixed encoding for loading.
		/// </summary>
		public bool UseFixedEncoding { get; set; }
		
		public Encoding Encoding {
			get { return primaryTextEditor.Encoding; }
			set { primaryTextEditor.Encoding = value; }
		}
		
		/// <summary>
		/// Gets if the document can be saved with the current encoding without losing data.
		/// </summary>
		public bool CanSaveWithCurrentEncoding()
		{
			Encoding encoding = this.Encoding;
			if (encoding == null || FileReader.IsUnicode(encoding))
				return true;
			// not a unicode codepage
			string text = document.Text;
			return encoding.GetString(encoding.GetBytes(text)) == text;
		}
		
		// always use primary text editor for loading/saving
		// (the file encoding is stored only there)
		/// <param name="keepUndoHistory">Whether the new text is one more step for Undo; otherwise nothing before it can be undone.</param>
		public void Load(Stream stream, bool keepUndoHistory = false)
		{
			if (UseFixedEncoding) {
				using (StreamReader reader = new StreamReader(stream, primaryTextEditor.Encoding, detectEncodingFromByteOrderMarks: false)) {
					ReloadDocument(primaryTextEditor.Document, reader.ReadToEnd(), keepUndoHistory);
				}
			} else {
				// do encoding auto-detection
				using (StreamReader reader = FileReader.OpenStream(stream, this.Encoding ?? SD.FileService.DefaultFileEncoding)) {
					ReloadDocument(primaryTextEditor.Document, reader.ReadToEnd(), keepUndoHistory);
					this.Encoding = reader.CurrentEncoding;
				}
			}
			// raise event which allows removing existing NewLineConsistencyCheck overlays
			if (LoadedFileContent != null)
				LoadedFileContent(this, EventArgs.Empty);
			NewLineConsistencyCheck.StartConsistencyCheck(this);
			if (largeFileNoticeDue) {
				largeFileNoticeDue = false;
				ShowLargeFileNotice();
			}
		}

		bool largeFileNoticeDue;

		// A reload took the file across the limit, in either direction: what the switched-off features showed goes,
		// or they start.
		void OnLargeFileModeChanged()
		{
			largeFileNoticeDue = LargeFileMode.IsOn(document);
			languageDiagnosticsRenderer.RefreshForFile();
			if (fileName != null)
				UpdateSyntaxHighlighting(fileName);
			ScheduleCommentTagScan();
		}

		/// <summary>Tells the user, over the editor, which features are off for this file; it goes with its button or the next load.</summary>
		void ShowLargeFileNotice()
		{
			var close = new Button {
				Content = ResourceService.GetString("Global.Close"),
				HorizontalAlignment = HorizontalAlignment.Left,
				Margin = new Thickness(0, 4, 0, 0)
			};
			var content = new StackPanel {
				MaxWidth = 420,
				Children = {
					new TextBlock {
						Text = ResourceService.GetString("AddIns.AvalonEdit.LargeFile.Description"),
						TextWrapping = TextWrapping.WrapWithOverflow
					},
					close
				}
			};
			var notice = primaryTextEditor.TextArea.GetService(typeof(IEditorUIService)) is IEditorUIService ui
				? ui.CreateOverlayUIElement(content) : null;
			if (notice == null)
				return;
			notice.Title = ResourceService.GetString("AddIns.AvalonEdit.LargeFile.Header");
			EventHandler remove = null;
			remove = delegate {
				notice.Remove();
				LoadedFileContent -= remove;
			};
			LoadedFileContent += remove;
			close.Click += delegate { remove(null, EventArgs.Empty); };
		}
		
		bool documentFirstLoad = true;
		
		void ReloadDocument(TextDocument document, string newContent, bool keepUndoHistory)
		{
			// Before the text changes: what the features see in the change events is the new mode.
			bool modeChanged = LargeFileMode.Decide(document, newContent.Length);
			DocumentReload.ReplaceChangedPart(document, newContent,
				moveAnchors: !LargeFileMode.IsLarge(newContent.Length) && !LargeFileMode.IsLarge(document.TextLength));
			if (modeChanged)
				OnLargeFileModeChanged();
			
			if (!keepUndoHistory || documentFirstLoad)
				document.UndoStack.ClearAll();
			
			if (documentFirstLoad)
				documentFirstLoad = false;
		}
		
		public event EventHandler LoadedFileContent;
		
		public void Save(Stream stream)
		{
			// don't use TextEditor.Save here because that would touch the Modified flag,
			// but OpenedFile is already managing IsDirty
			var configuration = EditorConfiguration;
			using (StreamWriter writer = new StreamWriter(stream, primaryTextEditor.Encoding ?? Encoding.UTF8)) {
				if (configuration != null && (configuration.TrimTrailingWhitespace != null || configuration.InsertFinalNewline != null)) {
					// .editorconfig save rules (trim_trailing_whitespace, insert_final_newline): applied to the text that is written
					// only. The open document, its undo stack and its dirty state stay as they are, and a file that is merely opened
					// or reloaded is never rewritten, because this runs only when the document is saved.
					writer.Write(OpenDevelop.EditorConfigResolver.EditorConfigSaveTransform.Apply(
						primaryTextEditor.Document.Text, configuration.TrimTrailingWhitespace, configuration.InsertFinalNewline, configuration.EndOfLine));
				} else {
					primaryTextEditor.Document.WriteTextTo(writer);
				}
			}
		}
		
		public event EventHandler CaretPositionChanged;
		
		void TextAreaCaretPositionChanged(object sender, EventArgs e)
		{
			if (document == null)
				return; // can happen if the editor is closed with Ctrl+F4 while selecting text
			Debug.Assert(sender is Caret);
			Debug.Assert(!document.IsInUpdate);
			if (sender == this.ActiveTextEditor.TextArea.Caret) {
				HandleCaretPositionChange();
			}
		}
		
		void HandleCaretPositionChange()
		{
			if (CaretPositionChanged != null)
				CaretPositionChanged(this, EventArgs.Empty);
			
			if (quickClassBrowser != null) {
				quickClassBrowser.SelectItemAtCaretPosition(this.ActiveTextEditor.TextArea.Caret.Location);
			}
			
			NavigationService.Log(this.BuildNavPoint());
			ShowCaretPosition();
		}

		void ShowCaretPosition()
		{
			var document = this.Document;
			int lineOffset = document.GetLineByNumber(this.Line).Offset;
			int chOffset = this.Column;
			int col = 1;
			for (int i = 1; i < chOffset; i++) {
				if (document.GetCharAt(lineOffset + i - 1) == '\t')
					col += this.ActiveTextEditor.TextArea.Options.IndentationSize;
				else
					col += 1;
			}
			SD.StatusBar.SetCaretPosition(col, this.Line, chOffset);
		}
		
		// The Insert key. AvalonEdit's own handler does nothing unless an option is set, and tells nobody of the change.
		static void ToggleOverstrike(object sender, ExecutedRoutedEventArgs e)
		{
			if (e.Command != AvalonEditCommands.ToggleOverstrike)
				return;
			var textArea = (TextArea)sender;
			textArea.OverstrikeMode = !textArea.OverstrikeMode;
			ShowInsertMode(textArea);
			e.Handled = true;
		}

		static void ShowInsertMode(TextArea textArea) => SD.StatusBar.SetInsertMode(!textArea.OverstrikeMode);

		void TextAreaSelectionChanged(object sender, EventArgs e)
		{
			if (document == null)
				return;
			
			if (sender == this.ActiveTextEditor.TextArea) {
				HandleSelectionChanged();
			}
		}
		
		void HandleSelectionChanged()
		{
			TextArea textArea = this.ActiveTextEditor.TextArea;
			if (textArea == null)
				return;
			
			var selection = textArea.Selection;
			if (selection is RectangleSelection) {
				int rows = Math.Abs(selection.EndPosition.Line - selection.StartPosition.Line) + 1;
				int cols = Math.Abs(selection.EndPosition.VisualColumn - selection.StartPosition.VisualColumn);
				SD.StatusBar.SetSelectionMulti(rows, cols);
			} else {
				SD.StatusBar.SetSelectionSingle(selection.Length);
			}
		}
		
		public INavigationPoint BuildNavPoint()
		{
			int lineNumber = this.Line;
			string txt = this.Document.GetText(this.Document.GetLineByNumber(lineNumber));
			return new TextNavigationPoint(this.FileName, lineNumber, this.Column, txt);
		}
		
		volatile static ReadOnlyCollection<ICodeCompletionBinding> codeCompletionBindings;
		
		public static ReadOnlyCollection<ICodeCompletionBinding> CodeCompletionBindings {
			get {
				if (codeCompletionBindings == null) {
					codeCompletionBindings = AddInTree.BuildItems<ICodeCompletionBinding>("/SharpDevelop/ViewContent/TextEditor/CodeCompletion", null, false).AsReadOnly();
				}
				return codeCompletionBindings;
			}
		}
		
		SharpDevelopCompletionWindow CompletionWindow {
			get {
				return primaryTextEditor.ActiveCompletionWindow;
			}
		}
		
		SharpDevelopInsightWindow InsightWindow {
			get {
				return primaryTextEditor.ActiveInsightWindow;
			}
		}
		
		#region IEditable
		public ITextSource CreateSnapshot()
		{
			return this.Document.CreateSnapshot();
		}
		
		/// <summary>
		/// Gets the document text.
		/// </summary>
		public string Text {
			get {
				return this.Document.Text;
			}
		}
		#endregion
		
		#region IFileDocumentProvider
		public IDocument GetDocumentForFile(ICSharpCode.SharpDevelop.Workbench.OpenedFile file)
		{
			if (file.FileName == this.FileName)
				return this.Document;
			else
				return null;
		}
		#endregion
		
		#region IPositionable
		public int Line {
			get { return this.PrimaryTextEditor.Adapter.Caret.Line; }
		}
		
		public int Column {
			get { return this.PrimaryTextEditor.Adapter.Caret.Column; }
		}
		
		public void JumpTo(int line, int column)
		{
			this.PrimaryTextEditor.JumpTo(line, column);
		}
		#endregion
		
		#region IServiceProvider implementation
		public object GetService(Type serviceType)
		{
			return this.primaryTextEditor.Adapter.GetService(serviceType);
		}
		#endregion
		
		// AvalonEdit offers these for every selection; it asks whether the text can be changed only for Paste.
		void DisableWhereOnlyToRead(object sender, CanExecuteRoutedEventArgs e)
		{
			if ((e.Command == ApplicationCommands.Cut || e.Command == ApplicationCommands.Delete) && ReadOnlyProjects.Find(this.FileName) != null) {
				e.CanExecute = false;
				e.Handled = true;
			}
		}

		void TextAreaTextEntering(object sender, TextCompositionEventArgs e)
		{
			if (ReadOnlyProjects.RefuseChange(this.FileName)) {
				e.Handled = true;
				return;
			}
			if (e.Text is "\n" or "\r" or "\r\n" && sender is TextArea { IndentationStrategy: CodeEditorAdapter.OptionControlledIndentationStrategy strategy } broken)
				strategy.BreaksString = GetService(typeof(ITextKindService)) is TextMateTextKinds kinds && kinds.IsString(broken.Selection.IsEmpty ? broken.Caret.Offset : broken.Selection.SurroundingSegment.EndOffset);
			// don't start new code completion if there is still a completion window open
			if (CompletionWindow != null)
				return;
			
			if (e.Handled)
				return;
			
			if (e.Text == "}" && TypingAssistance.TypeOver(GetAdapterFromSender(sender), '}')) {
				e.Handled = true;
				CompleteTyped(GetAdapterFromSender(sender), '}'); // formats the block
				return;
			}

			// disable all code completion bindings when CC is disabled
			// In a large file completion opens when it is asked for (Ctrl+Space), not on a typed character: every
			// request sends the whole text to the language service.
			if (!CodeCompletionOptions.EnableCodeCompletion || LargeFileMode.IsOn(this.document))
				return;
			
			TextArea textArea = GetTextEditorFromSender(sender).TextArea;
			if (textArea.ActiveInputHandler != textArea.DefaultInputHandler)
				return; // deactivate CC for non-default input handlers
			
			ITextEditor adapter = GetAdapterFromSender(sender);
			
			foreach (char c in e.Text) {
				foreach (ICodeCompletionBinding cc in CodeCompletionBindings) {
					CodeCompletionKeyPressResult result = cc.HandleKeyPress(adapter, c);
					if (result == CodeCompletionKeyPressResult.Completed) {
						if (CompletionWindow != null) {
							// a new CompletionWindow was shown, but does not eat the input
							// tell it to expect the text insertion
							CompletionWindow.ExpectInsertionBeforeStart = true;
						}
						if (InsightWindow != null) {
							InsightWindow.ExpectInsertionBeforeStart = true;
						}
						return;
					} else if (result == CodeCompletionKeyPressResult.CompletedIncludeKeyInCompletion) {
						if (CompletionWindow != null) {
							if (CompletionWindow.StartOffset == CompletionWindow.EndOffset) {
								CompletionWindow.CloseWhenCaretAtBeginning = true;
							}
						}
						return;
					} else if (result == CodeCompletionKeyPressResult.EatKey) {
						e.Handled = true;
						return;
					}
				}
			}
		}
		
		void TextAreaTextEntered(object sender, TextCompositionEventArgs e)
		{
			if (e.Text.Length > 0 && !e.Handled) {
				var adapter = GetAdapterFromSender(sender);
				ILanguageBinding languageBinding = adapter.Language;
				if (languageBinding != null && languageBinding.FormattingStrategy != null) {
					char c = e.Text[0];
					// When entering a newline, AvalonEdit might use either "\r\n" or "\n", depending on
					// what was passed to TextArea.PerformTextInput. We'll normalize this to '\n'
					// so that formatting strategies don't have to handle both cases.
					if (c == '\r')
						c = '\n';
					languageBinding.FormattingStrategy.FormatLine(adapter, c);
					if (c == '\n' || e.Text.Length == 1)
						TypingAssistance.OnTyped(adapter, c);
					
					if (c == '\n') {
						// Immediately parse on enter.
						// This ensures we have up-to-date CC info about the method boundary when a user
						// types near the end of a method.
						if (!LargeFileMode.IsOn(this.document))
							SD.ParserService.ParseAsync(this.FileName, this.Document.CreateSnapshot()).FireAndForget();
					} else {
						if (e.Text.Length == 1)
							CompleteTyped(adapter, c);
					}
				}
			}
		}
		
		void CompleteTyped(ITextEditor adapter, char c)
		{
			// disable all code completion bindings when CC is disabled
			if (!CodeCompletionOptions.EnableCodeCompletion)
				return;

			foreach (ICodeCompletionBinding cc in CodeCompletionBindings) {
				if (cc.HandleKeyPressed(adapter, c))
					break;
			}
		}

		ITextEditor GetAdapterFromSender(object sender)
		{
			ITextEditorComponent textArea = (ITextEditorComponent)sender;
			ITextEditor textEditor = (ITextEditor)textArea.GetService(typeof(ITextEditor));
			if (textEditor == null)
				throw new InvalidOperationException("could not find TextEditor service");
			return textEditor;
		}
		
		CodeEditorView GetTextEditorFromSender(object sender)
		{
			ITextEditorComponent textArea = (ITextEditorComponent)sender;
			CodeEditorView textEditor = (CodeEditorView)textArea.GetService(typeof(TextEditor));
			if (textEditor == null)
				throw new InvalidOperationException("could not find TextEditor service");
			return textEditor;
		}
		
		void OnCodeCompletion(object sender, ExecutedRoutedEventArgs e)
		{
			if (CompletionWindow != null)
				CompletionWindow.Close();
			
			// disable all code completion bindings when CC is disabled
			if (!CodeCompletionOptions.EnableCodeCompletion)
				return;
			
			CodeEditorView textEditor = GetTextEditorFromSender(sender);
			foreach (ICodeCompletionBinding cc in CodeCompletionBindings) {
				if (cc.CtrlSpace(textEditor.Adapter)) {
					e.Handled = true;
					break;
				}
			}
		}

		void OnCodeInsight(object sender, ExecutedRoutedEventArgs e)
		{
			if (InsightWindow != null)
				InsightWindow.Close();

			// disable all code insight bindings when Insight is disabled
			if (!CodeCompletionOptions.InsightEnabled)
				return;

			CodeEditorView textEditor = GetTextEditorFromSender(sender);
			foreach (IInsightCodeCompletionBinding cc in CodeCompletionBindings.OfType<IInsightCodeCompletionBinding>()) {
				if (cc.CtrlShiftSpace(textEditor.Adapter)) {
					e.Handled = true;
					break;
				}
			}
		}
		
		void FetchParseInformation()
		{
			ParseInformation parseInfo = SD.ParserService.GetCachedParseInformation(this.FileName);
			if (parseInfo == null && !LargeFileMode.IsOn(this.document)) {
				// if parse info is not yet available, start parsing on background
				SD.ParserService.ParseAsync(this.FileName, primaryTextEditorAdapter.Document).FireAndForget();
				// we'll receive the result using the ParseInformationUpdated event
			}
			ParseInformationUpdated(parseInfo);
		}
		
		ParseInformation updateParseInfoTo;
		
		// The parser runs when the file is opened and when Enter is typed, not after other edits, so the Task List comments are
		// read again after every pause in typing. Saving needs no scan of its own: it does not change the text.
		readonly DispatcherTimer commentTagTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };

		void ScheduleCommentTagScan()
		{
			commentTagTimer.Stop();
			if (this.document != null && this.FileName != null && !LargeFileMode.IsOn(this.document))
				commentTagTimer.Start();
		}

		async void ScanCommentTags()
		{
			commentTagTimer.Stop();
			var scannedFile = this.FileName;
			var snapshot = LargeFileMode.IsOn(this.document) ? null : this.document?.CreateSnapshot();
			if (scannedFile == null || snapshot == null)
				return;
			try {
				var tokens = SD.ParserService.TaskListTokens;
				var tags = await System.Threading.Tasks.Task.Run(() => CommentTagScanner.Scan(scannedFile, snapshot.Text, tokens));
				// Closed, renamed or edited meanwhile: the result is out of date, and an edit has started the timer again.
				if (this.document != null && this.FileName == scannedFile && !commentTagTimer.IsEnabled)
					TaskService.UpdateCommentTags(scannedFile, tags);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Scanning the Task List comments failed for " + scannedFile, ex);
			}
		}

		// The text whose outline the margin icons, the foldings and the navigation bar show, or have asked for.
		ITextSourceVersion outlineVersion;

		/// <summary>
		/// Brings the margin icons, the foldings and the navigation bar to the present text: the parser does not run after a paste,
		/// an undo or a replacement. Asks the language service only. A parse from here would raise ParseInformationUpdated, which
		/// starts the timer that calls this again.
		/// </summary>
		void FollowOutline()
		{
			if (this.document == null || LargeFileMode.IsOn(this.document) || !ParserFoldingStrategy.HasLanguageService(this.FileName)
			    || outlineVersion != null && outlineVersion.Equals(this.document.Version))
				return;
			outlineVersion = this.document.Version;
			_ = iconBarManager.UpdateLanguageServiceBookmarksAsync(this.FileName, this.document);
			primaryTextEditor.UpdateFoldingFromOutline();
			quickClassBrowser?.Update(this.FileName);
		}

		void ParserServiceParseInformationUpdated(object sender, ParseInformationEventArgs e)
		{
			if (e.FileName != this.FileName)
				return;
			this.VerifyAccess();
			// The parse may have started before the latest edits, and the Task List has just taken its comments.
			ScheduleCommentTagScan();
			// When parse information is updated quickly in succession, only do a single update
			// to the latest version.
			updateParseInfoTo = e.NewParseInformation;
			_ = this.Dispatcher.BeginInvoke(
				DispatcherPriority.Background,
				new Action(
					delegate {
						if (updateParseInfoTo != null) {
							ParseInformationUpdated(updateParseInfoTo);
							updateParseInfoTo = null;
						}
					}));
		}
		
		public void ParseInformationUpdated(ParseInformation parseInfo)
		{
			if (parseInfo != null && CodeEditorOptions.Instance.EnableQuickClassBrowser && !HidesNavigationBar(this.FileName)) {
				// The language-service parser deliberately has no live Roslyn/NRefactory types in
				// remote mode. The navigation bar obtains its real items asynchronously from the
				// document-outline DTO, so using TopLevelTypeDefinitions as its creation gate would
				// hide it forever even though the host can answer. Keep the old populated-parser
				// path for other parsers, but also create it for a registered language service.
				var languageServices = SD.GetService<LanguageServiceRegistry>();
				bool hasOutlineService = this.FileName != null && languageServices != null
					&& languageServices.TryGetService(this.FileName, out _);
				if (quickClassBrowser != null || parseInfo.UnresolvedFile.TopLevelTypeDefinitions.Count > 0 || hasOutlineService) {
					if (quickClassBrowser == null) {
						quickClassBrowser = new QuickClassBrowser { Editor = () => ActiveTextEditor };
						quickClassBrowser.JumpAction = (line, col) => ActiveTextEditor.JumpTo(line, col);
						quickClassBrowser.CancelAction = () => ActiveTextEditor.TextArea.Focus();
						SetRow(quickClassBrowser, 0);
						this.Children.Add(quickClassBrowser);
					}
					quickClassBrowser.Update(this.FileName);
					quickClassBrowser.SelectItemAtCaretPosition(this.ActiveTextEditor.TextArea.Caret.Location);
				}
			} else {
				if (quickClassBrowser != null) {
					this.Children.Remove(quickClassBrowser);
					quickClassBrowser = null;
				}
			}
			outlineVersion = document?.Version;
			iconBarManager.UpdateClassMemberBookmarks(parseInfo != null ? parseInfo.UnresolvedFile : null, document);
			// The remote parser has no live IUnresolvedEntity instances. Its outline refresh is
			// asynchronous and owns the corresponding lightweight icon-bar bookmarks.
			_ = iconBarManager.UpdateLanguageServiceBookmarksAsync(this.FileName, document);
			primaryTextEditor.UpdateParseInformationForFolding(parseInfo);
		}
		
		public void Dispose()
		{
			commentTagTimer.Stop();
			foreach (var colorizer in primaryTextEditor.TextArea.TextView.LineTransformers.OfType<TextMateHighlightingColorizer>())
				colorizer.Dispose();
			(semanticColorizer as IDisposable)?.Dispose();
			openLensRenderer?.Dispose();
			languageDiagnosticsRenderer?.Dispose();
			iconBarManager.StopLanguageServiceBookmarks();
			CodeEditorOptions.Instance.PropertyChanged -= CodeEditorOptions_Instance_PropertyChanged;
			CustomizedHighlightingColor.ActiveColorsChanged -= CustomizedHighlightingColor_ActiveColorsChanged;
			SD.ParserService.ParseInformationUpdated -= ParserServiceParseInformationUpdated;
			updateParseInfoTo = null; // Its update may still be queued, and the editor has no document any more.
			IdeThemeService.ThemeChanged -= OnIdeThemeChanged;
			CustomSyntaxThemes.Changed -= OnCustomSyntaxThemesChanged;
			
			if (primaryTextEditorAdapter.Language != null)
				primaryTextEditorAdapter.DetachExtensions();
			primaryTextEditorAdapter.ResetEditorConfigIndentation();
			
			if (errorPainter != null)
				errorPainter.Dispose();
			if (changeWatcher != null)
				changeWatcher.Dispose();
			this.Document = null;
			DisposeTextEditor(primaryTextEditor);
		}
	}
}
