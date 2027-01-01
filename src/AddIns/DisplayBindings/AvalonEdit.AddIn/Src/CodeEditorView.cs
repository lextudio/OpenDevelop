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
using System.ComponentModel.Design;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.AvalonEdit.AddIn.ContextActions;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.AddIn.Snippets;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.Folding;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Parser;
using ICSharpCode.SharpDevelop.Refactoring;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The text editor use inside the CodeEditor.
	/// There can be two CodeEditorView instances in a single CodeEditor if split-view
	/// is enabled.
	/// </summary>
	public class CodeEditorView : SharpDevelopTextEditor, IDisposable
	{
		public ITextEditor Adapter { get; set; }
		
		BracketHighlightRenderer bracketRenderer;
		LanguageServerDecorations languageServerDecorations;
		internal LanguageServerDecorations LanguageServerDecorations => languageServerDecorations;
		ContextActionsRenderer contextActionsRenderer;
		HiddenDefinition.HiddenDefinitionRenderer hiddenDefinitionRenderer;
		
		public CodeEditorView()
		{
			this.CommandBindings.Add(new CommandBinding(ApplicationCommands.Help, OnHelpExecuted));
			
			this.bracketRenderer = new BracketHighlightRenderer(this.TextArea.TextView);
			this.languageServerDecorations = new LanguageServerDecorations(this);
			this.contextActionsRenderer = new ContextActionsRenderer(this);
			this.hiddenDefinitionRenderer = new HiddenDefinition.HiddenDefinitionRenderer(this);
			
			UpdateCustomizedHighlighting();
			
			this.MouseHover += TextEditorMouseHover;
			this.MouseHoverStopped += TextEditorMouseHoverStopped;
			this.MouseMove += TextEditorMouseMove;
			this.MouseLeave += TextEditorMouseLeave;
			this.PreviewKeyDown += TextEditorPreviewKeyDown;
			this.TextChanged += TextEditorTextChanged;
			this.GotKeyboardFocus += EditorGotKeyboardFocus;
			this.Unloaded += OnUnloaded;
			this.TextArea.TextView.MouseDown += TextViewMouseDown;
			this.TextArea.TextView.MouseUp += TextViewMouseUp;
			this.TextArea.Caret.PositionChanged += HighlightBrackets;
			this.TextArea.TextView.VisualLinesChanged += CodeEditorView_VisualLinesChanged;
			ComponentDispatcher.EnterThreadModal += EnterThreadModal;
			PresentationSource.AddSourceChangedHandler(this, FollowWindow);
			
			SetupTabSnippetHandler();
			EditorKeyBindings.Attach(this.TextArea);
		}

		void CodeEditorView_VisualLinesChanged(object sender, EventArgs e)
		{
			// hide tooltip
			if (this.toolTip != null)
				this.toolTip.IsOpen = false;
		}
		
		public virtual void Dispose()
		{
			if (disposed)
				return;
			disposed = true;
			CancelAsyncToolTip();
			this.MouseHover -= TextEditorMouseHover;
			this.MouseHoverStopped -= TextEditorMouseHoverStopped;
			this.MouseMove -= TextEditorMouseMove;
			this.MouseLeave -= TextEditorMouseLeave;
			this.PreviewKeyDown -= TextEditorPreviewKeyDown;
			this.TextChanged -= TextEditorTextChanged;
			this.Unloaded -= OnUnloaded;
			this.TextArea.TextView.MouseDown -= TextViewMouseDown;
			this.TextArea.TextView.MouseUp -= TextViewMouseUp;
			this.TextArea.Caret.PositionChanged -= HighlightBrackets;
			this.TextArea.TextView.VisualLinesChanged -= CodeEditorView_VisualLinesChanged;
			ComponentDispatcher.EnterThreadModal -= EnterThreadModal;
			PresentationSource.RemoveSourceChangedHandler(this, FollowWindow);
			SetWindow(null);
			TryCloseExistingPopup(true);
			contextActionsRenderer.Dispose();
			languageServerDecorations.Dispose();
			hiddenDefinitionRenderer.ClosePopup();
		}
		
		public IList<IContextActionProvider> ContextActionProviders {
			get { return contextActionsRenderer.Providers; }
		}
		
		protected override ICSharpCode.Core.FileName FileName {
			get { return this.Adapter.FileName; }
		}
		
		protected override void OnOptionChanged(PropertyChangedEventArgs e)
		{
			base.OnOptionChanged(e);
			switch (e.PropertyName) {
				case "HighlightBrackets":
					HighlightBrackets(null, e);
					break;
				case "EnableFolding":
					UpdateParseInformationForFolding();
					break;
				case "HighlightSymbol":
				case "ShowInlayHints":
					languageServerDecorations?.OnOptionsChanged();
					break;
			}
		}
		
		#region CaretPositionChanged - Bracket Highlighting
		/// <summary>
		/// Highlights matching brackets.
		/// </summary>
		void HighlightBrackets(object sender, EventArgs e)
		{
			/*
			 * Special case: ITextEditor.Language guarantees that it never returns null.
			 * In this case however it can be null, since this code may be called while the document is loaded.
			 * ITextEditor.Language gets set in CodeEditorAdapter.FileNameChanged, which is called after
			 * loading of the document has finished.
			 * */
			if (this.Adapter.Language != null) {
				if (CodeEditorOptions.Instance.HighlightBrackets || CodeEditorOptions.Instance.ShowHiddenDefinitions) {
					var bracketSearchResult = this.Adapter.Language.BracketSearcher.SearchBracket(this.Adapter.Document, this.TextArea.Caret.Offset);
					if (CodeEditorOptions.Instance.HighlightBrackets) {
						this.bracketRenderer.SetHighlight(bracketSearchResult);
					} else {
						this.bracketRenderer.SetHighlight(null);
					}
					if (CodeEditorOptions.Instance.ShowHiddenDefinitions) {
						this.hiddenDefinitionRenderer.Show(bracketSearchResult);
					} else {
						this.hiddenDefinitionRenderer.ClosePopup();
					}
				} else {
					this.bracketRenderer.SetHighlight(null);
					this.hiddenDefinitionRenderer.ClosePopup();
				}
			}
		}
		
		#endregion
		
		#region Custom Tab command (code snippet expansion)
		void SetupTabSnippetHandler()
		{
			var editingKeyBindings = this.TextArea.DefaultInputHandler.Editing.InputBindings.OfType<KeyBinding>();
			var tabBinding = editingKeyBindings.Single(b => b.Key == Key.Tab && b.Modifiers == ModifierKeys.None);
			this.TextArea.DefaultInputHandler.Editing.InputBindings.Remove(tabBinding);
			var newTabBinding = new KeyBinding(new CustomTabCommand(this, tabBinding.Command), tabBinding.Key, tabBinding.Modifiers);
			this.TextArea.DefaultInputHandler.Editing.InputBindings.Add(newTabBinding);
		}
		
		sealed class CustomTabCommand : ICommand
		{
			CodeEditorView editor;
			ICommand baseCommand;
			
			public CustomTabCommand(CodeEditorView editor, ICommand baseCommand)
			{
				this.editor = editor;
				this.baseCommand = baseCommand;
			}
			
			public event EventHandler CanExecuteChanged {
				add {}
				remove {}
			}
			
			public bool CanExecute(object parameter)
			{
				return true;
			}
			
			public async void Execute(object parameter)
			{
				if (editor.SelectionLength == 0) {
					int wordStart = DocumentUtilities.FindPrevWordStart(editor.Adapter.Document, editor.CaretOffset);
					if (wordStart > 0) {
						string word = editor.Adapter.Document.GetText(wordStart, editor.CaretOffset - wordStart);
						CodeSnippet snippet = SnippetManager.Instance.FindSnippet(Path.GetExtension(editor.Adapter.FileName),
						                                                          word);
						if (snippet != null) {
							try {
								await snippet.InsertAsync(editor.Adapter, editor.TextArea, wordStart, editor.CaretOffset - wordStart, "CustomTabCommand");
							} catch (Exception ex) {
								AddInLog.Log.Warn("Snippet expansion failed: " + ex.Message);
							}
							return;
						}
					}
				}
				baseCommand.Execute(parameter);
			}
		}
		#endregion
		
		#region OnKeyDown
		protected override void OnKeyDown(KeyEventArgs e)
		{
			base.OnKeyDown(e);
			if (!e.Handled && e.Key == Key.Escape && e.KeyboardDevice.Modifiers == ModifierKeys.None) {
				if (this.SelectionLength > 0) {
					this.SelectionLength = 0;
					e.Handled = true;
				}
			}
		}
		#endregion
		
		#region Help
		void OnHelpExecuted(object sender, ExecutedRoutedEventArgs e)
		{
			ShowHelp();
		}
		
		public void ShowHelp()
		{
			// F1 must not block the UI thread on the language service (roslyn-host-process.md §5.1).
			_ = ShowHelpAsync();
		}

		async Task ShowHelpAsync()
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetProtocol(Adapter.FileName, out var protocol))
				return;
			var document = new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(Adapter.FileName);
			await protocol.TextDocumentDidChangeAsync(document, Adapter.Document.Text, CancellationToken.None);
			var keyword = (await protocol.RoslynHelpKeywordAsync(document, Adapter.Caret.Offset, CancellationToken.None)).Value;
			if (!string.IsNullOrEmpty(keyword))
				HelpProvider.ShowHelp(keyword);
		}
		#endregion
		
		#region Tooltip
		ToolTip toolTip;
		Popup popupToolTip;
		bool disposed;
		
		void TextEditorMouseHover(object sender, MouseEventArgs e)
		{
			// LibreWPF's hover timer can deliver a queued tick after the editor view and its
			// DocumentHighlighter have been disposed during a rapid source/design/close switch.
			// Never force visual-line construction for that detached document.
			if (disposed || !IsLoaded)
				return;
			Debug.Assert(sender == this);
			// A lens row has its own tooltips (the test status, for one); the editor's would describe the declaration below it.
			if (OpenLensRenderer.IsInLensRow(this.TextArea.TextView.InputHitTest(e.GetPosition(this.TextArea.TextView)) as DependencyObject))
				return;
			
			if (!TryCloseExistingPopup(false)) {
				return;
			}
			
			ToolTipRequestEventArgs args = new ToolTipRequestEventArgs(this.Adapter);
			var pos = this.TextArea.TextView.GetPositionFloor(e.GetPosition(this.TextArea.TextView) + this.TextArea.TextView.ScrollOffset);
			args.InDocument = pos.HasValue;
			if (pos.HasValue) {
				args.LogicalPosition = pos.Value.Location;
			}
			
			if (!args.Handled) {
				// if request wasn't handled by a marker, pass it to the ToolTipRequestService
				ToolTipRequestService.RequestToolTip(args);
			}
			
			if (args.ContentToShow != null && !args.AsyncContentFirst) {
				ShowToolTip(args.ContentToShow, () => GetPopupPosition(e));
				e.Handled = true;
			} else if (args.AsyncContent.Count > 0) {
				// The mouse's position is read now: by the time the content is there, the event is over.
				Point position = GetPopupPosition(e);
				ShowAsyncToolTip(args, position).FireAndForget();
			}
		}

		CancellationTokenSource asyncToolTip;

		// Asks for the content in order; moving the mouse on, or another hover, ends it.
		async Task ShowAsyncToolTip(ToolTipRequestEventArgs args, Point position)
		{
			CancelAsyncToolTip();
			var cancellation = asyncToolTip = new CancellationTokenSource();
			try {
				foreach (var getContent in args.AsyncContent) {
					object content = null;
					try {
						content = await getContent(cancellation.Token);
					} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
					} catch (Exception ex) {
						AddInLog.Log.Warn("A tooltip for " + this.Adapter.FileName + " failed.", ex);
					}
					if (cancellation.IsCancellationRequested || disposed || !IsLoaded)
						return;
					if (content != null) {
						ShowToolTip(content, () => position);
						return;
					}
				}
				if (args.ContentToShow != null)
					ShowToolTip(args.ContentToShow, () => position);
			} finally {
				if (asyncToolTip == cancellation)
					asyncToolTip = null;
			}
		}

		void CancelAsyncToolTip()
		{
			asyncToolTip?.Cancel();
			asyncToolTip = null;
		}

		void ShowToolTip(object content, Func<Point> getPopupPosition)
		{
			popupToolTip = content as Popup;

			if (popupToolTip != null) {
				var popupPosition = getPopupPosition();
				popupToolTip.Closed += ToolTipClosed;
				// GetPopupPosition returns SCREEN device-independent units, so Absolute keeps
				// exactly the previous coordinate meaning
				// while giving the popup an owner. Without an owner this is an "unhosted" popup:
				// legal on Windows (a top-level popup window positioned by the offsets), but
				// LibreWPF's portable popup path requires the owner's presentation source and
				// throws PlatformNotSupportedException rather than falling back to one - which is
				// what turned hovering in the editor into a crash (measured: Popup.BuildWindow ->
				// TryCreatePortablePopupSource). ILSpy's fork of this handler instead uses
				// Placement.Relative with target-relative offsets; adopting that here would
				// reinterpret these screen coordinates and place the tooltip off by the editor's
				// own screen origin, hence Absolute + PlacementTarget.
				popupToolTip.Placement = PlacementMode.Absolute;
				popupToolTip.PlacementTarget = this;
				popupToolTip.HorizontalOffset = popupPosition.X;
				popupToolTip.VerticalOffset = popupPosition.Y;
				popupToolTip.StaysOpen = true;  // We will close it ourselves

				popupToolTip.IsOpen = true;
				distanceToPopupLimit = double.PositiveInfinity; // reset limit; we'll re-calculate it on the next mouse movement
			} else {
				if (toolTip == null) {
					toolTip = new ToolTip();
					toolTip.Closed += ToolTipClosed;
				}
				toolTip.PlacementTarget = this; // required for property inheritance

				if (content is string) {
					toolTip.Content = new TextBlock
					{
						Text = content as string,
						TextWrapping = TextWrapping.Wrap
					};
				}
				else
					toolTip.Content = content;

				toolTip.IsOpen = true;
			}
		}
		
		bool TryCloseExistingPopup(bool mouseClick)
		{
			if (popupToolTip != null) {
				if (popupToolTip.IsOpen && !mouseClick && popupToolTip is ITooltip && !((ITooltip)popupToolTip).CloseWhenMouseMovesAway) {
					return false; // Popup does not want to be closed yet
				}
				popupToolTip.IsOpen = false;
				popupToolTip = null;
			}
			return true;
		}
		
		/// <summary> Returns Popup position based on mouse position, in device independent units </summary>
		Point GetPopupPosition(MouseEventArgs mouseArgs)
		{
			Point mousePos = mouseArgs.GetPosition(this);
			// Device-independent units, because Popup Left/Top are in independent units.
			// align Popup with line bottom
			TextViewPosition? logicalPos = GetPositionFromPoint(mousePos);
			if (logicalPos.HasValue) {
				var textView = this.TextArea.TextView;
				return textView.PointToScreenInDeviceIndependentUnits(
					textView.GetVisualPosition(logicalPos.Value, VisualYPosition.LineBottom) - textView.ScrollOffset
					+ new Vector(-4, 0));
			}
			return this.PointToScreenInDeviceIndependentUnits(mousePos + new Vector(-4, 6));
		}
		
		void TextEditorMouseHoverStopped(object sender, MouseEventArgs e)
		{
			CancelAsyncToolTip();
			// Non-popup tooltips get closed as soon as the mouse starts moving again
			if (toolTip != null) {
				toolTip.IsOpen = false;
				e.Handled = true;
			}
		}
		
		double distanceToPopupLimit;
		const double MaxMovementAwayFromPopup = 5;
		
		void TextEditorMouseMove(object sender, MouseEventArgs e)
		{
			if (popupToolTip != null) {
				double distanceToPopup = GetDistanceToPopup(e);
				if (distanceToPopup > distanceToPopupLimit) {
					// Close popup if mouse moved away, exceeding the limit
					TryCloseExistingPopup(false);
				} else {
					// reduce distanceToPopupLimit
					distanceToPopupLimit = Math.Min(distanceToPopupLimit, distanceToPopup + MaxMovementAwayFromPopup);
				}
			}
		}
		
		double GetDistanceToPopup(MouseEventArgs e)
		{
			Point p = popupToolTip.Child.PointFromScreen(PointToScreen(e.GetPosition(this)));
			Size size = popupToolTip.Child.RenderSize;
			double x = 0;
			if (p.X < 0)
				x = -p.X;
			else if (p.X > size.Width)
				x = p.X - size.Width;
			double y = 0;
			if (p.Y < 0)
				y = -p.Y;
			else if (p.Y > size.Height)
				y = p.Y - size.Height;
			return Math.Sqrt(x * x + y * y);
		}
		
		void TextEditorMouseLeave(object sender, MouseEventArgs e)
		{
			if (popupToolTip != null && !popupToolTip.IsMouseOver) {
				// do not close popup if mouse moved from editor to popup
				TryCloseExistingPopup(false);
			}
		}
		
		void TextEditorPreviewKeyDown(object sender, KeyEventArgs e)
		{
			// The keys of a tooltip that has the keyboard come here too: the editor is its placement target. They are its own.
			// A modifier alone does nothing yet, and Ctrl is held for Ctrl+Click.
			if (e.OriginalSource == this.TextArea && e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System))
				CloseToolTips();
		}

		// Also a change that is not typed here, such as one of the light bulb: the tooltip is about the old code.
		void TextEditorTextChanged(object sender, EventArgs e) => CloseToolTips();

		// A box over the text, such as the one of Rename, has the keyboard now: a tooltip is a window and would cover it.
		// The content of a tooltip is no visual child of the editor.
		void EditorGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			if (e.NewFocus is Visual focused && this.IsAncestorOf(focused) && focused != this.TextArea && !this.TextArea.IsAncestorOf(focused))
				CloseToolTips();
		}

		// A dialog opens, also one from a data tip, such as a visualizer: these are windows of their own and would stay above it.
		void EnterThreadModal(object sender, EventArgs e)
		{
			CloseToolTips();
			CloseCompletionAndInsightWindows();
		}

		Window window;

		// Another one after the document was floated or docked, for which Loaded does not come when it goes there in one step.
		// Window.GetWindow follows the logical parents, and those of a floating document lead to the main window.
		void FollowWindow(object sender, SourceChangedEventArgs e)
		{
			SetWindow(e.NewSource?.RootVisual as Window);
			WindowMoved(this, EventArgs.Empty);
		}

		void SetWindow(Window newWindow)
		{
			if (window != null)
				window.LocationChanged -= WindowMoved;
			window = newWindow;
			if (window != null)
				window.LocationChanged += WindowMoved;
		}

		// The tips and the light bulb are at a place on the screen and would stay there. The lists follow the window themselves.
		void WindowMoved(object sender, EventArgs e)
		{
			CloseToolTips();
			contextActionsRenderer.WindowMoved();
		}

		void CloseToolTips()
		{
			CancelAsyncToolTip();
			if (toolTip != null)
				toolTip.IsOpen = false;
			TryCloseExistingPopup(true);
		}

		void OnUnloaded(object sender, EventArgs e)
		{
			// Close popup when another document gets selected
			// TextEditorMouseLeave is not sufficient for this because the mouse might be over the popup when the document switch happens (e.g. Ctrl+Tab)
			TryCloseExistingPopup(true);
		}

		void ToolTipClosed(object sender, EventArgs e)
		{
			if (toolTip == sender) {
				toolTip = null;
			}
			if (popupToolTip == sender) {
				// Because popupToolTip instances are created by the tooltip provider,
				// they might be reused; so we should detach the event handler
				popupToolTip.Closed -= ToolTipClosed;
				popupToolTip = null;
			}
		}
		#endregion
		
		#region Ctrl+Click Go To Definition
		bool ctrlClickExecuted = false;
		
		void TextViewMouseDown(object sender, MouseButtonEventArgs e)
		{
			CancelAsyncToolTip();
			// close existing debugger popup immediately on text editor mouse down
			TryCloseExistingPopup(false);
			ctrlClickExecuted = false;
			
			if (options.CtrlClickGoToDefinition && e.ChangedButton == MouseButton.Left && Keyboard.Modifiers == ModifierKeys.Control) {
				// Ctrl+Click Go to definition
				var position = GetPositionFromPoint(e.GetPosition(this));
				if (position == null)
					return;
				SD.AnalyticsMonitor.TrackFeature(typeof(GoToDefinition).FullName, "Ctrl+Click");
				GoToDefinition(position.Value.Location);
				e.Handled = true;
				ctrlClickExecuted = true;
			}
		}

		void GoToDefinition(TextLocation location)
		{
			// Ctrl+Click, same reason as F1 above.
			_ = GoToDefinitionAsync(location);
		}

		async Task GoToDefinitionAsync(TextLocation location)
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetProtocol(Adapter.FileName, out var protocol))
				return;
			var document = new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(Adapter.FileName);
			try {
				await protocol.TextDocumentDidChangeAsync(document, Adapter.Document.Text, CancellationToken.None);
				int offset = Adapter.Document.GetOffset(location);
				var targets = (await protocol.TextDocumentDefinitionAsync(document, offset, CancellationToken.None)).Value;
				var target = targets.FirstOrDefault();
				if (target != null)
					SD.FileService.PreviewFilePosition(ICSharpCode.Core.FileName.Create(target.FileName), target.Position.Line, target.Position.Column);
				else
					await ICSharpCode.SharpDevelop.Debugging.DecompiledSourceNavigation.GoToDefinitionAsync(protocol, document, offset);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Go to definition failed for '" + Adapter.FileName + "'. " + ex.Message);
			}
		}
		
		void TextViewMouseUp(object sender, MouseButtonEventArgs e)
		{
			e.Handled = options.CtrlClickGoToDefinition && ctrlClickExecuted;
		}
		#endregion
		
		public void JumpTo(int line, int column)
		{
			// closes Debugger popup on debugger step
			TryCloseExistingPopup(true);
			
			// the adapter sets the caret position and takes care of scrolling
			this.Adapter.JumpTo(line, column);
			this.Focus();
			
			if (CodeEditorOptions.Instance.EnableAnimations)
				_ = Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)DisplayCaretHighlightAnimation);
		}
		
		void DisplayCaretHighlightAnimation()
		{
			TextArea textArea = Adapter.GetService(typeof(TextArea)) as TextArea;
			
			if (textArea == null)
				return;
			
			AdornerLayer layer = AdornerLayer.GetAdornerLayer(textArea.TextView);
			
			if (layer == null)
				return;
			
			try {
				CaretHighlightAdorner adorner = new CaretHighlightAdorner(textArea);
				layer.Add(adorner);
				
				SD.MainThread.CallLater(TimeSpan.FromSeconds(1), () => layer.Remove(adorner));
			} catch (Exception ex) {
				// The animation is scheduled on the dispatcher after JumpTo and can run after the
				// editor has been torn down (or while the syntax highlighter is being swapped) -
				// CaretHighlightAdorner's Caret.CalculateCaretRectangle builds a visual line, which
				// colorizes through the document highlighter. A disposed highlighter here would
				// otherwise crash the whole app from inside a Dispatcher callback; the animation is
				// purely cosmetic, so drop it instead.
				AddInLog.Log.Warn("Caret highlight animation skipped: " + ex.Message);
			}
		}
		
		#region UpdateParseInformation - Folding
		void UpdateParseInformationForFolding()
		{
			UpdateParseInformationForFolding(null);
		}
		
		/// <summary>
		/// Takes the foldings of the parser from the editor. Needed before the extensions for another file name attach: the XML
		/// one installs a FoldingManager of its own, which throws while there is one. The next parse makes them again.
		/// </summary>
		internal void RemoveParserFolding()
		{
			if (this.Adapter.GetService(typeof(IServiceContainer)) is IServiceContainer container
			    && container.GetService(typeof(ParserFoldingStrategy)) is ParserFoldingStrategy folding) {
				folding.Dispose();
				container.RemoveService(typeof(ParserFoldingStrategy));
			}
		}

		/// <summary>The foldings after an edit, from the language service alone. Collapsed sections stay collapsed.</summary>
		internal void UpdateFoldingFromOutline()
		{
			if (CodeEditorOptions.Instance.EnableFolding && this.Adapter.GetService(typeof(IServiceContainer)) is IServiceContainer container
			    && container.GetService(typeof(ParserFoldingStrategy)) is ParserFoldingStrategy folding)
				_ = folding.UpdateFoldingsFromOutlineAsync(this.FileName);
		}

		public void UpdateParseInformationForFolding(ParseInformation parseInfo)
		{
			if (!CodeEditorOptions.Instance.EnableFolding) {
				parseInfo = null;
			} else {
				if (parseInfo == null || !parseInfo.IsFullParseInformation)
					parseInfo = SD.ParserService.Parse(this.FileName, this.Document);
				if (parseInfo != null && !parseInfo.SupportsFolding)
					parseInfo = null;
			}
			
			IServiceContainer container = this.Adapter.GetService(typeof(IServiceContainer)) as IServiceContainer;
			ParserFoldingStrategy folding = container.GetService(typeof(ParserFoldingStrategy)) as ParserFoldingStrategy;
			if (parseInfo == null) {
				RemoveParserFolding();
			} else {
				if (folding == null) {
					TextArea textArea = this.Adapter.GetService(typeof(TextArea)) as TextArea;
					// Another extension may already have installed a FoldingManager on this
					// TextView (e.g. XmlEditor's XmlFoldingManager attaches to .xml/.xaml files
					// before the language-service parse finishes). FoldingManager.Install has no
					// "get or create" semantics - its ServiceContainer.AddService throws when the
					// manager already exists - so leave the existing manager alone instead of
					// crashing the whole file-open.
					if (textArea?.TextView.Services.GetService(typeof(FoldingManager)) == null)
						folding = new ParserFoldingStrategy(textArea);
					if (folding != null)
						container.AddService(typeof(ParserFoldingStrategy), folding);
				}
				// For every language routed through LanguageServiceParserAdapter (SD.ParserService
				// since the ILanguageService migration - see ParserFoldingStrategy's doc comment) the
				// ParseInformation carries an empty IUnresolvedFile, so its foldings are always none.
				// Applying them was not a no-op: it removed every folding, and the outline below made
				// them all again, so each parse opened the collapsed sections and rebuilt every line
				// on screen (doc/technotes/avalonedit-performance.md). Such a file takes its foldings
				// from the (async) outline alone, the same ILanguageService.GetDocumentOutlineAsync
				// contract QuickClassBrowser already uses for the class/member dropdowns.
				if (folding != null && !ParserFoldingStrategy.HasLanguageService(this.FileName))
					folding.UpdateFoldings(parseInfo);
				_ = folding?.UpdateFoldingsFromOutlineAsync(this.FileName);
			}
		}
		#endregion
		
		protected override IVisualLineTransformer CreateColorizer(IHighlightingDefinition highlightingDefinition)
		{
			return null;
		}
		
		public void UpdateCustomizedHighlighting()
		{
			string language = this.SyntaxHighlighting != null ? this.SyntaxHighlighting.Name : null;
			var customizations = CustomizedHighlightingColor.FetchCustomizations(language);
			CustomizingHighlighter.ApplyCustomizationsToDefaultElements(this, customizations);
			BracketHighlightRenderer.ApplyCustomizationsToRendering(this.bracketRenderer, customizations);
			HighlightingOptions.ApplyToRendering(this, customizations);
			this.TextArea.TextView.Redraw(); // manually redraw if default elements didn't change but customized highlightings did
		}
	}
}
