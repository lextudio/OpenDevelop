using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.Rendering;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Inline completion ("ghost text") for one text area (doc/technotes/inline-completion.md): Alt+\ (or a pause in typing,
	/// when enabled) asks the inline completion source for the caret's file, the answer shows in grey at the caret, Tab
	/// inserts it and Esc, typing or moving the caret discards it.
	/// </summary>
	sealed class InlineCompletionController : IDisposable
	{
		public static readonly RoutedCommand RequestCommand = new RoutedCommand(
			"InlineCompletion", typeof(CodeEditor),
			new InputGestureCollection { new KeyGesture(Key.Oem5, ModifierKeys.Alt) });

		/// <summary>The pause in typing after which an automatic request starts.</summary>
		static readonly TimeSpan AutomaticDelay = TimeSpan.FromMilliseconds(1500);

		readonly TextArea textArea;
		readonly Func<string> fileName;
		readonly CommandBinding commandBinding;
		readonly DispatcherTimer pauseTimer;
		CancellationTokenSource pending;
		GhostTextGenerator ghost;
		string suggestion;
		TextDocument watchedDocument;
		bool disposed;

		public InlineCompletionController(TextArea textArea, Func<string> fileName)
		{
			this.textArea = textArea ?? throw new ArgumentNullException(nameof(textArea));
			this.fileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
			commandBinding = new CommandBinding(RequestCommand, (s, e) => { e.Handled = true; _ = RequestAsync(); });
			textArea.DefaultInputHandler.CommandBindings.Add(commandBinding);
			textArea.PreviewKeyDown += PreviewKeyDown;
			textArea.Caret.PositionChanged += CaretPositionChanged;
			textArea.DocumentChanged += DocumentReplaced;
			WatchDocument(textArea.Document);
			textArea.TextEntered += TextEntered;
			textArea.LostKeyboardFocus += LostKeyboardFocus;
			pauseTimer = new DispatcherTimer(DispatcherPriority.Background, textArea.Dispatcher) { Interval = AutomaticDelay };
			// Not by itself in a large file: a request copies the whole text. The command still asks.
			pauseTimer.Tick += (s, e) => { pauseTimer.Stop(); if (!LargeFileMode.IsOn(textArea.Document)) _ = RequestAsync(); };
		}

		/// <summary>The suggestion shown now; null while there is none (also while one is being asked for).</summary>
		public string Suggestion => suggestion;

		/// <summary>True while a request is waiting for the source.</summary>
		public bool IsRequesting => pending != null;

		/// <summary>Asks the source for a suggestion at the caret and shows it; false when nothing was shown.</summary>
		public async Task<bool> RequestAsync()
		{
			Dismiss();
			var options = CodeEditorOptions.Instance;
			TextDocument document = textArea.Document;
			string file = fileName();
			if (disposed || !options.EnableInlineCompletion || document == null || string.IsNullOrEmpty(file) || textArea.ReadOnlySectionProvider.CanInsert(textArea.Caret.Offset) == false)
				return false;
			ExtensionInlineCompletionSource source;
			try {
				source = ExtensionInlineCompletionSource.Find(file, options.InlineCompletionSource);
			} catch (Exception ex) {
				AddInLog.Log.Warn("Inline completion: cannot list the sources: " + ex.Message);
				return false;
			}
			if (source == null)
				return false;

			int offset = textArea.Caret.Offset;
			ITextSourceVersion version = document.Version;
			string text = document.Text;
			var cancellation = new CancellationTokenSource();
			pending = cancellation;
			ShowGhost(offset, ResourceText("Generating", "Generating..."), true);
			string answer = null;
			try {
				answer = await source.GetInlineCompletionAsync(file, text, offset, cancellation.Token);
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				AddInLog.Log.Warn($"Inline completion from {source.DisplayName} failed: {ex.Message}");
			}
			if (pending != cancellation)
				return false; // Dismissed or replaced meanwhile; that already removed the hint.
			pending = null;
			RemoveGhost();
			if (cancellation.IsCancellationRequested || string.IsNullOrEmpty(answer) || disposed
			    || textArea.Document != document || !document.Version.Equals(version) || textArea.Caret.Offset != offset)
				return false;
			suggestion = answer;
			ShowGhost(offset, answer, false);
			return true;
		}

		/// <summary>Inserts the suggestion at the caret as one undo step; false when there is none.</summary>
		public bool Accept()
		{
			string text = suggestion;
			int offset = ghost?.Offset ?? -1;
			Dismiss();
			if (text == null || offset < 0 || textArea.Document == null)
				return false;
			textArea.Document.Insert(offset, text);
			textArea.Caret.Offset = offset + text.Length;
			return true;
		}

		/// <summary>Cancels a pending request and discards a shown suggestion.</summary>
		public void Dismiss()
		{
			pauseTimer.Stop();
			var cancellation = pending;
			pending = null;
			cancellation?.Cancel();
			suggestion = null;
			RemoveGhost();
		}

		void PreviewKeyDown(object sender, KeyEventArgs e)
		{
			if (ghost == null)
				return;
			if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && suggestion != null) {
				e.Handled = Accept();
			} else if (e.Key == Key.Escape) {
				Dismiss();
				e.Handled = true;
			}
		}

		void CaretPositionChanged(object sender, EventArgs e)
		{
			if (ghost != null && textArea.Caret.Offset != ghost.Offset)
				Dismiss();
		}

		void DocumentReplaced(object sender, EventArgs e)
		{
			Dismiss();
			WatchDocument(textArea.Document);
		}

		void WatchDocument(TextDocument document)
		{
			if (watchedDocument != null)
				watchedDocument.Changed -= DocumentTextChanged;
			watchedDocument = document;
			if (watchedDocument != null)
				watchedDocument.Changed += DocumentTextChanged;
		}

		// Any edit, typed or not, makes the suggestion stale; Accept dismisses before it inserts.
		void DocumentTextChanged(object sender, DocumentChangeEventArgs e) => Dismiss();

		void LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
		{
			// Focus moving into the editor's own popups (completion list) keeps nothing worth showing either.
			Dismiss();
		}

		void TextEntered(object sender, TextCompositionEventArgs e)
		{
			Dismiss();
			var options = CodeEditorOptions.Instance;
			if (options.EnableInlineCompletion && options.AutomaticInlineCompletion)
				pauseTimer.Start();
		}

		void ShowGhost(int offset, string text, bool hint)
		{
			RemoveGhost();
			var block = new TextBlock {
				Text = text,
				Foreground = Brushes.Gray,
				Opacity = hint ? 0.6 : 0.8,
				FontStyle = hint ? FontStyles.Italic : FontStyles.Normal,
				IsHitTestVisible = false,
			};
			// The editor's font, so the suggestion lines up with the code it would become.
			block.SetBinding(TextBlock.FontFamilyProperty, new System.Windows.Data.Binding(nameof(TextArea.FontFamily)) { Source = textArea });
			block.SetBinding(TextBlock.FontSizeProperty, new System.Windows.Data.Binding(nameof(TextArea.FontSize)) { Source = textArea });
			ghost = new GhostTextGenerator(offset, block);
			textArea.TextView.ElementGenerators.Add(ghost);
			textArea.TextView.Redraw();
		}

		void RemoveGhost()
		{
			if (ghost == null)
				return;
			textArea.TextView.ElementGenerators.Remove(ghost);
			ghost = null;
			textArea.TextView.Redraw();
		}

		static string ResourceText(string key, string fallback)
		{
			string value = ICSharpCode.Core.StringParser.Parse("${res:Dialog.Options.IDEOptions.TextEditor.InlineCompletion." + key + "}");
			return string.IsNullOrEmpty(value) || value.StartsWith("${", StringComparison.Ordinal) ? fallback : value;
		}

		public void Dispose()
		{
			if (disposed)
				return;
			Dismiss();
			disposed = true;
			textArea.DefaultInputHandler.CommandBindings.Remove(commandBinding);
			textArea.PreviewKeyDown -= PreviewKeyDown;
			textArea.Caret.PositionChanged -= CaretPositionChanged;
			textArea.DocumentChanged -= DocumentReplaced;
			WatchDocument(null);
			textArea.TextEntered -= TextEntered;
			textArea.LostKeyboardFocus -= LostKeyboardFocus;
		}

		/// <summary>Puts the grey text into the line at one offset, as an inline object that takes no document text.</summary>
		sealed class GhostTextGenerator : VisualLineElementGenerator
		{
			readonly UIElement element;

			public GhostTextGenerator(int offset, UIElement element)
			{
				Offset = offset;
				this.element = element;
			}

			public int Offset { get; }

			public override int GetFirstInterestedOffset(int startOffset) => Offset >= startOffset ? Offset : -1;

			public override VisualLineElement ConstructElement(int offset) => offset == Offset ? new InlineObjectElement(0, element) : null;
		}
	}
}
