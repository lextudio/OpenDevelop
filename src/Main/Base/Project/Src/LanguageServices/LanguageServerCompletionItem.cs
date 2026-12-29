#nullable enable
using System;
using System.Collections.Generic;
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
	sealed class LanguageServerCompletionItem : ICompletionItem, IFancyCompletionItem, ICompletionItemDetails
	{
		readonly CompletionItem item;
		readonly ILanguageServerFeatures? features;
		readonly Lazy<IImage?> image;
		Task<CompletionItem>? resolving;
		int? replacementStart;
		int extraTail;
		int? tabTail;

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
			if (item.TabReplacementSpan is { } tabSpan)
				tabTail = Math.Max(0, ToOffset(document, tabSpan.End) - caretOffset - windowTail);
		}

		/// <summary>The name in an attribute of XAML or XML that the item writes with its quotes (Content="$0"), else null.</summary>
		public string? AttributeName {
			get {
				int equals = item.InsertionText.IndexOf('=');
				return equals > 0 && equals + 1 < item.InsertionText.Length && item.InsertionText[equals + 1] is '"' or '\''
					&& item.InsertionText.AsSpan(0, equals).IndexOfAnyExcept(nameCharacters) < 0 ? item.InsertionText.Substring(0, equals) : null;
			}
		}

		static readonly System.Buffers.SearchValues<char> nameCharacters
			= System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-.:");

		/// <summary>Inserts only the text the list came with; see <see cref="LanguageServiceCompletionItemList.ForOtherDocument"/>.</summary>
		public bool InsertsPlainText { get; set; }

		public bool IsPreselected => item.Preselect;
		/// <summary>Taking the item behind <paramref name="word"/> would change nothing.</summary>
		public bool IsJust(string word) => !item.IsSnippet && item.InsertionText == word && item.AdditionalEdits is not { Count: > 0 };
		/// <summary>The item writes one word or line and nothing is to be filled in there, so the next line can follow.</summary>
		public bool IsPlainWord => (resolving is { IsCompletedSuccessfully: true, Result: var whole } ? whole : item)
			is { IsSnippet: false, CaretOffset: null } known && !known.InsertionText.Contains('\n');
		public string Text => item.FilterText ?? item.DisplayText;
		public object Content => item.DisplayText;
		public string? Detail => item.LabelDetail;
		public string? TrailingText => item.LabelDescription;
		public bool IsDeprecated => item.IsDeprecated;
		public bool NeedsImport => item.NeedsImport;
		public string? KindGroup => LanguageServiceCompletionImages.GetKindGroup(item.Glyph);
		/// <summary>The characters of the item's list, for an item without its own.</summary>
		public string? ListCommitCharacters { get; set; }
		public bool? IsCommitCharacter(char key) => (item.CommitCharacters ?? ListCommitCharacters)?.Contains(key);
		public Func<IReadOnlyList<QuickInfoPart>, FrameworkElement>? SignatureRenderer { get; set; }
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

		FrameworkElement? CreateDescription(CompletionItem item)
		{
			if (string.IsNullOrWhiteSpace(item.Description) && string.IsNullOrWhiteSpace(item.Documentation))
				return null;
			var panel = new StackPanel { MaxWidth = 500 };
			if (item.DescriptionParts is { Count: > 0 } parts && SignatureRenderer is { } render)
				panel.Children.Add(render(parts));
			else if (!string.IsNullOrWhiteSpace(item.Description))
				panel.Children.Add(new TextBlock { Text = item.Description, TextWrapping = TextWrapping.Wrap });
			if (!string.IsNullOrWhiteSpace(item.Documentation))
				panel.Children.Add(CreateMarkdownView(item.Documentation));
			return panel;
		}

		internal static FrameworkElement CreateMarkdownView(string markdown) => new FlowDocumentScrollViewer {
			Document = MarkdownRenderer.Render(markdown, compact: true),
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, // the text wraps
			MaxHeight = 300,
			MaxWidth = 500,
		};

		public void Complete(CompletionContext context)
		{
			var document = context.Editor.Document;
			if (InsertsPlainText) {
				context.EndOffset = Insert(context.Editor, document, this.item, context.StartOffset, context.EndOffset, takesCaret: true);
				return;
			}
			var item = this.item;
			int? replacementStart = this.replacementStart;
			// Who types = or a space types the quotes too: only Tab, Enter and the mouse take them from the item.
			bool typesQuotes = context.CompletionChar is not ('\0' or '\t' or '\r' or '\n');
			if (item.ResolveId != null && resolving is { IsCompletedSuccessfully: true, Result: var whole } && !(typesQuotes && OpensQuotes(whole))) {
				// Roslyn tells only when asked what the item writes: a whole override, or a type with its using directive. The range
				// starts in front of the typed word, so its start is where it was.
				item = whole;
				if (item.ReplacementSpan is { } span)
					replacementStart = ToOffset(document, span.Start);
			}
			int start = Math.Min(replacementStart ?? context.StartOffset, context.StartOffset);
			int end = Math.Min(document.TextLength, context.EndOffset + (context.CompletionChar == '\t' ? tabTail ?? extraTail : extraTail));
			var resolved = item != this.item ? item : resolving is { IsCompletedSuccessfully: true } ? resolving.Result : item;
			string before = document.GetText(0, start);

			using (document.OpenUndoGroup()) {
				start += ApplyAdditionalEdits(document, resolved, start, end);
				end = Math.Min(document.TextLength, start + (end - before.Length));
				var written = typesQuotes && AttributeName is { } name ? new CompletionItem(item.DisplayText, name) : item;
				context.EndOffset = Insert(context.Editor, document, written, start, end, takesCaret: true);
			}
			// Selecting the item has usually fetched it already. A fast typist gets the plain text now and the rest a moment later.
			if (item == this.item && item.ResolveId != null && CanResolve)
				CompleteLateAsync(context.Editor, document, start, document.GetText(start, context.EndOffset - start), typesQuotes);
			// The server may name the additional edits (an import) only when asked for the whole item, which brings them itself.
			else if (resolved == item && item.AdditionalEdits == null && item.ResolveData != null)
				AddLateEditsAsync(context.Editor, document, before);
		}

		/// <summary>Whether the caret goes between the quotes of an attribute, as with see and cref in a documentation comment.</summary>
		static bool OpensQuotes(CompletionItem whole)
			=> whole.CaretOffset is >= 2 and var caret && caret <= whole.InsertionText.Length && whole.InsertionText.AsSpan(caret - 2, 2).SequenceEqual("=\"");

		/// <summary>Puts what the item writes in the place of a text. Returns the offset behind it, or the caret's in a snippet with
		/// tab stops. Without the caret, because the user types elsewhere by now, a snippet is only its text.</summary>
		static int Insert(ITextEditor editor, IDocument document, CompletionItem item, int start, int end, bool takesCaret)
		{
			if (item.IsSnippet && takesCaret && editor.GetService(typeof(TextArea)) is TextArea textArea) {
				document.Replace(start, end - start, string.Empty);
				textArea.Caret.Offset = start;
				LspSnippet.Create(item.InsertionText).Insert(textArea);
				return textArea.Caret.Offset;
			}
			string text = item.IsSnippet ? string.Concat(LspSnippet.Parse(item.InsertionText).Select(part => part.Text)) : item.InsertionText;
			if (text != document.GetText(start, end - start))
				document.Replace(start, end - start, text);
			if (takesCaret && item.CaretOffset is { } caret)
				editor.Caret.Offset = start + caret;
			return start + text.Length;
		}

		/// <summary>Puts what the whole item writes in the place of its plain text, unless that was changed in the meantime. Text
		/// typed behind it stays.</summary>
		async void CompleteLateAsync(ITextEditor editor, IDocument document, int start, string plain, bool typesQuotes)
		{
			try {
				string before = document.GetText(0, start);
				bool goesOn = ContinuesAt(document, start + plain.Length);
				var whole = await ResolveAsync();
				int end = start + plain.Length;
				if (whole == item || typesQuotes && OpensQuotes(whole) || editor.Document != document || document.TextLength < end || document.GetText(start, plain.Length) != plain
					|| document.GetText(0, start) != before || ContinuesAt(document, end) != goesOn)
					return;
				bool caretAtEnd = editor.Caret.Offset == end;
				int wholeStart = whole.ReplacementSpan is { } span ? Math.Min(start, ToOffset(document, span.Start)) : start;
				using (document.OpenUndoGroup()) {
					int moved = ApplyAdditionalEdits(document, whole, wholeStart, end);
					int behind = Insert(editor, document, whole, wholeStart + moved, end + moved, takesCaret: caretAtEnd);
					if (caretAtEnd && whole.CaretOffset == null)
						editor.Caret.Offset = behind;
				}
			} catch (Exception ex) {
				LoggingService.Warn("Completing '" + item.DisplayText + "' failed. " + ex.Message);
			}
		}

		/// <summary>Whether the word in front of the offset goes on behind it.</summary>
		static bool ContinuesAt(IDocument document, int offset)
			=> offset < document.TextLength && (char.IsLetterOrDigit(document.GetCharAt(offset)) || document.GetCharAt(offset) == '_');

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
