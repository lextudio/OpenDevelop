#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.SharpDevelop.LanguageServices
{
	/// <summary>
	/// Asks the language service of a file what typing a character adds (<see cref="ILanguageServerFeatures.CompleteTypingAsync"/>):
	/// the indentation of a new line, the end of a block, the template of a documentation comment.
	/// </summary>
	public static class TypingAssistance
	{
		/// <summary>False for a character that only moves its line, or the next, while the user has smart indentation off.</summary>
		internal static bool IsWanted(char ch)
			=> ch is not ('\n' or '{' or '}' or ':') || SD.GetService<IEditorControlService>()?.GlobalOptions is not ICodeEditorOptions { UseSmartIndentation: false };

		/// <param name="ch">The character that was typed, in the document already; a line feed for Enter.</param>
		public static void OnTyped(ITextEditor editor, char ch)
		{
			if (IsWanted(ch) && editor?.FileName != null && SD.GetService<LanguageServiceRegistry>() is { } registry && registry.TryGetService(editor.FileName, out var service)
				&& service is ILanguageServerFeatures features && features.TypingCharacters.Contains(ch))
				CompleteAsync(editor, service, features, ch).FireAndForget();
		}

		/// <summary>The settings of the editor that a language service follows where no .editorconfig decides.</summary>
		internal static TypingOptions OptionsOf(ITextEditor editor)
			=> new(editor.Options.AutoInsertBlockEnd, !editor.Options.ConvertTabsToSpaces, editor.Options.IndentationSize);

		/// <summary>The same with the service at hand; ends when the text is changed.</summary>
		public static async Task CompleteAsync(ITextEditor editor, ILanguageService service, ILanguageServerFeatures features, char ch)
		{
			try {
				var document = editor.Document;
				var version = document.Version;
				var id = new DocumentId(editor.FileName);
				int caret = editor.Caret.Offset;
				var options = OptionsOf(editor);
				var snapshot = document.CreateDocumentSnapshot();
				await service.UpsertDocumentAsync(id, snapshot.Text, CancellationToken.None);
				if (await features.CompleteTypingAsync(id, caret, ch, options, CancellationToken.None) is not { Edits.Count: > 0 } result || editor.Document != document)
					return;
				var edits = result.Edits.Select(edit => (Start: snapshot.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column),
					End: snapshot.GetOffset(edit.Span.End.Line, edit.Span.End.Column), Text: edit.NewText)).OrderByDescending(edit => edit.Start).ToArray();
				// Who types on before the answer still gets it, as long as everything it changes lies before what was typed since. What
				// belongs behind the caret, such as the end of a block, then goes behind that too.
				bool unchanged = document.Version.Equals(version);
				int typedEnd = caret, behind = 0;
				if (!unchanged) {
					if (edits.Any(edit => edit.End > caret))
						return;
					foreach (var change in version.GetChangesTo(document.Version)) {
						if (change.Offset < caret)
							return;
						typedEnd = change.GetNewOffset(typedEnd, AnchorMovementType.AfterInsertion);
					}
					if (result.CaretOffset is { } wanted)
						behind = caret + edits.Sum(edit => edit.Text.Length - (edit.End - edit.Start)) - wanted;
					if (behind < 0 || behind > 0 && (edits[0].End != caret || behind > edits[0].Text.Length))
						return;
				}
				using (document.OpenUndoGroup()) {
					if (behind > 0) {
						int current = editor.Caret.Offset;
						document.Insert(typedEnd, edits[0].Text[^behind..]);
						editor.Caret.Offset = current;
						edits[0].Text = edits[0].Text[..^behind];
					}
					foreach (var (start, end, text) in edits)
						document.Replace(start, end - start, text);
				}
				if (unchanged && result.CaretOffset is { } offset && offset <= document.TextLength)
					editor.Caret.Offset = offset;
			} catch (Exception ex) {
				LoggingService.Warn("Completing what was typed failed. " + ex.Message);
			}
		}
	}
}
