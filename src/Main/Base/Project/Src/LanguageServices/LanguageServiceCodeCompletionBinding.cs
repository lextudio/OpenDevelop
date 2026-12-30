#nullable enable
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Completion for any file whose <see cref="ILanguageService"/> is registered on
	/// <see cref="LanguageServiceRegistry"/>. A language contributes only which typed characters may open
	/// the window (<see cref="IsTriggerCharacter"/>); the service decides what the caret position means and
	/// returns nothing elsewhere, so a trigger character that has nothing to complete opens no window.
	///
	/// The request is asynchronous and cancels the editor's previous one, so a fast typist never blocks the UI
	/// thread on the service, and the window opens only if the document, file and caret still match what was
	/// asked about.
	/// </summary>
	public abstract class LanguageServiceCodeCompletionBinding : ICodeCompletionBinding, IInsightCodeCompletionBinding
	{
		sealed class PendingCompletion
		{
			public CancellationTokenSource? Cancellation;
		}

		static readonly ConditionalWeakTable<ITextEditor, PendingCompletion> pending = new();

		/// <summary>True when typing <paramref name="ch"/> should ask the service for completions.</summary>
		protected abstract bool IsTriggerCharacter(char ch);

		/// <summary>False where the character just typed before the caret opens no window although it may elsewhere.</summary>
		protected virtual bool CanOpenAt(IDocument document, int offset) => true;

		public CodeCompletionKeyPressResult HandleKeyPress(ITextEditor editor, char ch)
			=> CodeCompletionKeyPressResult.None;

		public bool HandleKeyPressed(ITextEditor editor, char ch)
		{
			if (!TryGetService(editor, out var service))
				return false;
			var features = service as ILanguageServerFeatures;
			// Both go on next to completion: they belong to the same key press and show elsewhere, or nothing.
			if (features?.FormattingTriggerCharacters.Contains(ch) == true && TypingAssistance.IsWanted(ch))
				FormatTypedAsync(editor, service, features, ch);
			if (features?.SignatureTriggerCharacters.Contains(ch) == true)
				SignatureHelp.Show(editor, service, features);

			bool isWord = char.IsLetter(ch) || ch == '_';
			if (!IsTriggerCharacter(ch) && features?.CompletionTriggerCharacters.Contains(ch) != true)
				return false;
			// An open window filters itself as the word grows; a new request would replace it with an unfiltered one. Only a
			// list the service calls incomplete has to be asked for again.
			if (isWord && editor.ActiveCompletionWindow is { } window && window.ItemList is not LanguageServiceCompletionItemList { IsIncomplete: true })
				return false;
			if (!CanOpenAt(editor.Document, editor.Caret.Offset))
				return false;
			// A word in a string or a comment is no name; a character the service asks for (the quote or slash of a path) still opens.
			if (isWord && (editor.GetService(typeof(ITextKindService)) as ITextKindService)?.IsPlainText(editor.Caret.Offset - 1) == true)
				return false;
			return ShowCompletion(editor, service, ch);
		}

		public bool CtrlSpace(ITextEditor editor) => TryGetService(editor, out var service) && ShowCompletion(editor, service, null);

		public bool CtrlShiftSpace(ITextEditor editor)
		{
			if (!TryGetService(editor, out var service) || service is not ILanguageServerFeatures features)
				return false;
			SignatureHelp.Show(editor, service, features);
			return true;
		}

		static bool TryGetService(ITextEditor editor, out ILanguageService service)
		{
			service = null!;
			return editor?.FileName != null && SD.GetService<LanguageServiceRegistry>() is { } registry && registry.TryGetService(editor.FileName, out service);
		}

		// Formats what was typed (a closing brace, a semicolon) where the server offers to.
		static async void FormatTypedAsync(ITextEditor editor, ILanguageService service, ILanguageServerFeatures features, char ch)
		{
			try {
				var document = editor.Document;
				var version = document.Version;
				var documentId = new DocumentId(editor.FileName);
				int offset = editor.Caret.Offset;
				await service.UpsertDocumentAsync(documentId, document.Text, CancellationToken.None);
				var edits = await features.FormatOnTypeAsync(documentId, offset, ch, TypingAssistance.OptionsOf(editor), CancellationToken.None);
				if (edits.Count == 0 || editor.Document != document || !document.Version.Equals(version))
					return;
				using (document.OpenUndoGroup()) {
					foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
						int start = document.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column);
						document.Replace(start, document.GetOffset(edit.Span.End.Line, edit.Span.End.Column) - start, edit.NewText);
					}
				}
			} catch (Exception ex) {
				LoggingService.Warn("Formatting while typing failed. " + ex.Message);
			}
		}

		bool ShowCompletion(ITextEditor editor, ILanguageService service, char? typedCharacter)
		{
			var request = pending.GetValue(editor, _ => new PendingCompletion());
			request.Cancellation?.Cancel();
			var cancellation = new CancellationTokenSource();
			request.Cancellation = cancellation;
			ShowCompletionAsync(editor, service, typedCharacter, request, cancellation);
			return true;
		}

		async void ShowCompletionAsync(ITextEditor editor, ILanguageService service, char? typedCharacter, PendingCompletion request, CancellationTokenSource cancellation)
		{
			var document = editor.Document;
			var fileName = editor.FileName;
			var text = document.Text;
			var offset = editor.Caret.Offset;
			try {
				var documentId = new DocumentId(fileName);
				await service.UpsertDocumentAsync(documentId, text, cancellation.Token);
				var features = service as ILanguageServerFeatures;
				var completions = features != null && typedCharacter is { } typed
					? await features.GetCompletionsAsync(documentId, offset, typed, cancellation.Token)
					: await service.GetCompletionsAsync(documentId, offset, cancellation.Token);
				if (cancellation.IsCancellationRequested || completions.Items.Count == 0
					|| editor.Document != document || editor.FileName != fileName
					|| editor.Caret.Offset != offset || document.Text != text)
					return;
				var list = LanguageServiceCompletionItemList.FromResult(completions, document, offset, features);
				list.IsOpenedByTyping = typedCharacter != null;
				editor.ShowCompletionWindow(list);
			} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
			} catch (Exception ex) {
				LoggingService.Warn(GetType().Name + ": GetCompletionsAsync failed. " + ex.Message);
			} finally {
				if (ReferenceEquals(request.Cancellation, cancellation))
					request.Cancellation = null;
				cancellation.Dispose();
			}
		}
	}
}
