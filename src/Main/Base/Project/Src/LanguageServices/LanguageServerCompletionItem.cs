#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// A completion item of a language server or of Roslyn. The window shows its label and compares the typed word with its filter text;
	/// choosing it replaces the range the server named, which may be more than the word, and applies the edits that belong
	/// to it elsewhere in the file. Documentation the server leaves out of the list is asked for when the item is selected.
	/// </summary>
	sealed class LanguageServerCompletionItem : ICompletionItem, IFancyCompletionItem
	{
		readonly CompletionItem item;
		readonly ILanguageServerFeatures? features;
		readonly Lazy<IImage?> image;
		Task<CompletionItem>? resolving;
		int? replacementStart;
		int extraTail;

		public LanguageServerCompletionItem(CompletionItem item, ILanguageServerFeatures? features)
		{
			this.item = item;
			this.features = features;
			image = new Lazy<IImage?>(() => LanguageServiceCompletionImages.GetImage(item) is { } source ? new ImageSourceOnlyImage(source) : null);
		}

		/// <summary>Remembers where the item's range lies while the document is still the one the server saw: typing goes on
		/// inside the range, so its start stays and its end moves with the window's.</summary>
		public void SetRequest(IDocument document, int caretOffset, int windowTail)
		{
			if (item.ReplacementSpan is not { } span)
				return;
			int start = ToOffset(document, span.Start);
			if (start <= caretOffset)
				replacementStart = start;
			extraTail = Math.Max(0, ToOffset(document, span.End) - caretOffset - windowTail);
		}

		public bool IsPreselected => item.Preselect;
		public string Text => item.FilterText ?? item.DisplayText;
		public object Content => item.DisplayText;
		public IImage? Image => image.Value;
		public double Priority => item.Preselect ? 1 : 0;
		string ICompletionItem.Description => item.Description ?? string.Empty;

		object? IFancyCompletionItem.Description {
			get {
				if (!CanResolve)
					return CreateDescription(item);
				var content = new ContentControl { Content = CreateDescription(item) ?? new TextBlock { Text = item.DisplayText } };
				ShowResolvedAsync(content);
				return content;
			}
		}

		async void ShowResolvedAsync(ContentControl content)
		{
			try {
				if (CreateDescription(await ResolveAsync()) is { } description)
					content.Content = description;
			} catch (Exception ex) {
				LoggingService.Warn("The description of a completion item failed. " + ex.Message);
			}
		}

		bool CanResolve => features != null && (item.ResolveData != null || item.ResolveId != null);

		Task<CompletionItem> ResolveAsync()
			=> resolving ??= !CanResolve ? Task.FromResult(item) : features!.ResolveCompletionAsync(item, CancellationToken.None);

		static FrameworkElement? CreateDescription(CompletionItem item)
		{
			if (string.IsNullOrWhiteSpace(item.Description) && string.IsNullOrWhiteSpace(item.Documentation))
				return null;
			var panel = new StackPanel { MaxWidth = 500 };
			if (!string.IsNullOrWhiteSpace(item.Description))
				panel.Children.Add(new TextBlock { Text = item.Description, TextWrapping = TextWrapping.Wrap });
			if (!string.IsNullOrWhiteSpace(item.Documentation))
				panel.Children.Add(CreateMarkdownView(item.Documentation));
			return panel;
		}

		internal static FrameworkElement CreateMarkdownView(string markdown) => new FlowDocumentScrollViewer {
			Document = MarkdownRenderer.Render(markdown, compact: true),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			MaxHeight = 300,
			MaxWidth = 500,
		};

		public void Complete(CompletionContext context)
		{
			var document = context.Editor.Document;
			var item = this.item;
			int? replacementStart = this.replacementStart;
			if (item.ResolveId != null && TryResolveNow() is { } whole) {
				// Roslyn tells only now what the item writes: a whole override, or a type with its using directive. The range
				// starts in front of the typed word, so its start is where it was.
				item = whole;
				if (item.ReplacementSpan is { } span)
					replacementStart = ToOffset(document, span.Start);
			}
			int start = Math.Min(replacementStart ?? context.StartOffset, context.StartOffset);
			int end = Math.Min(document.TextLength, context.EndOffset + extraTail);
			var resolved = item != this.item ? item : resolving is { IsCompletedSuccessfully: true } ? resolving.Result : item;
			string before = document.GetText(0, start);

			using (document.OpenUndoGroup()) {
				start += ApplyAdditionalEdits(document, resolved, start, end);
				end = Math.Min(document.TextLength, start + (end - before.Length));
				if (item.IsSnippet && context.Editor.GetService(typeof(TextArea)) is TextArea textArea) {
					document.Replace(start, end - start, string.Empty);
					textArea.Caret.Offset = start;
					LspSnippet.Create(item.InsertionText).Insert(textArea);
					context.EndOffset = textArea.Caret.Offset;
				} else {
					string text = item.IsSnippet ? string.Concat(LspSnippet.Parse(item.InsertionText).Select(part => part.Text)) : item.InsertionText;
					document.Replace(start, end - start, text);
					context.EndOffset = start + text.Length;
					if (item.CaretOffset is { } caret)
						context.Editor.Caret.Offset = start + caret;
				}
			}
			// The server may name the additional edits (an import) only when asked for the whole item.
			if (resolved == item && item.AdditionalEdits == null && item.ResolveData != null)
				AddLateEditsAsync(context.Editor, document, before);
		}

		/// <summary>Selecting the item has usually fetched it already; a fast typist waits a moment for it here. The request
		/// does not come back to this thread. Null when there is no answer in time: the plain text is inserted then.</summary>
		CompletionItem? TryResolveNow()
		{
			try {
				var task = Task.Run(ResolveAsync);
				return task.Wait(TimeSpan.FromSeconds(1)) ? task.Result : null;
			} catch (AggregateException ex) {
				LoggingService.Warn("Completing '" + item.DisplayText + "' failed. " + ex.GetBaseException().Message);
				return null;
			}
		}

		/// <summary>Applies the edits that do not touch the replaced text. Returns how far they move it.</summary>
		static int ApplyAdditionalEdits(IDocument document, CompletionItem item, int start, int end)
		{
			int moved = 0;
			foreach (var (editStart, editEnd, text) in (item.AdditionalEdits ?? Array.Empty<TextEdit>())
				.Select(e => (Start: ToOffset(document, e.Span.Start), End: ToOffset(document, e.Span.End), e.NewText)).OrderByDescending(e => e.Start).ToArray()) {
				if (editEnd > start && editStart < end)
					continue;
				document.Replace(editStart, editEnd - editStart, text);
				if (editEnd <= start)
					moved += text.Length - (editEnd - editStart);
			}
			return moved;
		}

		async void AddLateEditsAsync(ITextEditor editor, IDocument document, string before)
		{
			try {
				var resolved = await ResolveAsync();
				// The positions hold only in the text in front of the completed word, and only while it is as it was.
				if (resolved.AdditionalEdits == null || editor.Document != document
					|| document.TextLength < before.Length || document.GetText(0, before.Length) != before)
					return;
				using (document.OpenUndoGroup())
					ApplyAdditionalEdits(document, resolved, before.Length, document.TextLength);
			} catch (Exception ex) {
				LoggingService.Warn("The additional edits of a completion item failed. " + ex.Message);
			}
		}

		static int ToOffset(IDocument document, TextPosition position)
		{
			if (position.Line > document.LineCount)
				return document.TextLength;
			var line = document.GetLineByNumber(Math.Max(1, position.Line));
			return Math.Min(line.Offset + Math.Max(1, position.Column) - 1, line.EndOffset);
		}
	}
}
