#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;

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

		/// <summary>The last completion or formatting of a document, and the closing braces that completions put in.</summary>
		sealed class State
		{
			public Task Last = Task.CompletedTask;
			public readonly List<(ITextAnchor Open, ITextAnchor Start, ITextAnchor End)> Braces = new();
			/// <summary>The places of the completions that are not finished.</summary>
			public readonly List<Place> Waiting = new();
		}

		/// <summary>Where a character was typed. Who types on before the answer still gets it: what was typed since lies between the two.</summary>
		sealed class Place
		{
			public Place(IDocument document, int offset)
			{
				Caret = document.CreateAnchor(offset);
				Caret.MovementType = AnchorMovementType.BeforeInsertion;
				TypedEnd = document.CreateAnchor(offset);
			}

			public ITextAnchor Caret { get; }
			public ITextAnchor TypedEnd { get; set; }
			public bool IsDeleted => Caret.IsDeleted || TypedEnd.IsDeleted;
		}

		static readonly ConditionalWeakTable<IDocument, State> states = new();

		/// <summary>How often the service is asked again because the text in front changed.</summary>
		const int Tries = 3;

		/// <summary>
		/// The same with the service at hand. Completions of a document, and the formatting in <see cref="FormatAsync"/>, come one after the
		/// other: each needs the text that the one before made, such as the place of a closing brace for the indentation of the next line.
		/// </summary>
		public static async Task CompleteAsync(ITextEditor editor, ILanguageService service, ILanguageServerFeatures features, char ch)
		{
			var document = editor.Document;
			var state = states.GetValue(document, _ => new State());
			var before = state.Last;
			var done = new TaskCompletionSource();
			state.Last = done.Task;
			var place = new Place(document, editor.Caret.Offset);
			state.Waiting.Add(place);
			try {
				var isBroken = ch == '\n' ? LineBreakBefore(document, editor.Caret.Offset) : () => true;
				await before;
				// Another change in front of the caret, such as the formatting of the line above, makes the answer old: ask again.
				for (int i = 0; i < Tries; i++) {
					// Without the line break there is nothing left to complete.
					if (editor.Document != document || place.IsDeleted || !isBroken() || !state.Waiting.Contains(place))
						return;
					if (await TryCompleteAsync(editor, document, service, features, ch, place, state))
						return;
				}
			} catch (Exception ex) {
				LoggingService.Warn("Completing what was typed failed. " + ex.Message);
			} finally {
				state.Waiting.Remove(place);
				done.SetResult();
			}
		}

		/// <summary>False when the text changed in the meantime.</summary>
		static async Task<bool> TryCompleteAsync(ITextEditor editor, IDocument document, ILanguageService service, ILanguageServerFeatures features, char ch,
			Place place, State state)
		{
			string TextAsTyped() => document.Text.Remove(place.Caret.Offset, place.TypedEnd.Offset - place.Caret.Offset);

			var id = new DocumentId(editor.FileName);
			int caret = place.Caret.Offset;
			var snapshot = new TextDocument(TextAsTyped());
			await service.UpsertDocumentAsync(id, snapshot.Text, CancellationToken.None);
			var result = await features.CompleteTypingAsync(id, caret, ch, OptionsOf(editor), CancellationToken.None);
			if (result is not { Edits.Count: > 0 } || editor.Document != document || place.IsDeleted)
				return true;
			if (place.Caret.Offset != caret || TextAsTyped() != snapshot.Text)
				return false;
			var edits = result.Edits.Select(edit => (Start: snapshot.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column),
				End: snapshot.GetOffset(edit.Span.End.Line, edit.Span.End.Column), Text: edit.NewText)).OrderByDescending(edit => edit.Start).ToArray();
			var typedEnd = place.TypedEnd;
			bool typedOn = typedEnd.Offset > caret, atCaret = editor.Caret.Offset == caret;
			if (typedOn && edits[0].End > caret)
				return true;
			// What belongs behind the caret, such as the end of a block, goes behind what was typed since.
			int behind = result.CaretOffset is { } wanted ? caret + edits.Sum(edit => edit.Text.Length - (edit.End - edit.Start)) - wanted : 0;
			if (edits[0].End != caret || behind < 0 || behind > edits[0].Text.Length) {
				if (typedOn && behind != 0)
					return true;
				behind = 0;
			}
			string end = edits[0].Text[^behind..];
			var open = end.Trim() == "}" ? OpenBraceBefore(document, edits[0].Start) : null;
			using (document.OpenUndoGroup()) {
				if (behind > 0) {
					edits[0].Text = edits[0].Text[..^behind];
					// The user was faster and wrote the end of the block.
					if (open == null || !Braces(editor, caret, typedEnd.Offset).Closes) {
						// Not a part of what was typed since, for the completions that wait.
						document.Insert(typedEnd.Offset, end, AnchorMovementType.BeforeInsertion);
						if (open != null)
							Remember(document, state, open, typedEnd.Offset + end.LastIndexOf('}'));
					}
				}
				foreach (var (start, stop, text) in edits)
					document.Replace(start, stop - start, text);
			}
			if (!typedOn && atCaret && result.CaretOffset is { } offset && offset <= document.TextLength)
				editor.Caret.Offset = offset;
			return true;
		}

		/// <summary>Formats what was typed (a closing brace, a semicolon) where the server offers to.</summary>
		public static async Task FormatAsync(ITextEditor editor, ILanguageService service, ILanguageServerFeatures features, char ch)
		{
			var document = editor.Document;
			var state = states.GetValue(document, _ => new State());
			var before = state.Last;
			var done = new TaskCompletionSource();
			state.Last = done.Task;
			try {
				var typedEnd = document.CreateAnchor(editor.Caret.Offset);
				typedEnd.MovementType = AnchorMovementType.BeforeInsertion;
				await before;
				for (int i = 0; i < Tries; i++) {
					if (editor.Document != document || typedEnd.IsDeleted || typedEnd.Offset == 0 || document.GetCharAt(typedEnd.Offset - 1) != ch)
						return;
					int end = typedEnd.Offset;
					var version = document.Version;
					var snapshot = new TextDocument(document.Text);
					var documentId = new DocumentId(editor.FileName);
					await service.UpsertDocumentAsync(documentId, snapshot.Text, CancellationToken.None);
					var answer = await features.FormatOnTypeAsync(documentId, end, ch, OptionsOf(editor), CancellationToken.None);
					if (answer.Count == 0 || editor.Document != document)
						return;
					var edits = answer.Select(edit => (Start: snapshot.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column),
						End: snapshot.GetOffset(edit.Span.End.Line, edit.Span.End.Column), Text: edit.NewText)).OrderByDescending(edit => edit.Start).ToArray();
					// Who types on before the answer still gets it: only what changed in front makes it old. Then ask again.
					if (version.GetChangesTo(document.Version).Any(change => change.Offset < end) || !document.Version.Equals(version) && edits.Any(edit => edit.End > end))
						continue;
					using (document.OpenUndoGroup()) {
						foreach (var (start, stop, text) in edits)
							document.Replace(start, stop - start, text);
					}
					return;
				}
			} catch (Exception ex) {
				LoggingService.Warn("Formatting while typing failed. " + ex.Message);
			} finally {
				done.SetResult();
			}
		}

		/// <summary>Tells later whether the line break in front of the line is still there. That others were removed does not matter.</summary>
		static Func<bool> LineBreakBefore(IDocument document, int offset)
		{
			if (document.GetLineByOffset(offset).PreviousLine is not { } previous)
				return () => false;
			var start = document.CreateAnchor(previous.EndOffset);
			var end = document.CreateAnchor(previous.EndOffset + previous.DelimiterLength);
			start.SurviveDeletion = end.SurviveDeletion = true;
			start.MovementType = AnchorMovementType.AfterInsertion;
			end.MovementType = AnchorMovementType.BeforeInsertion;
			return () => end.Offset > start.Offset && document.GetText(start.Offset, end.Offset - start.Offset).Contains('\n');
		}

		static ITextAnchor? OpenBraceBefore(IDocument document, int offset)
		{
			while (offset > 0 && char.IsWhiteSpace(document.GetCharAt(offset - 1)))
				offset--;
			return offset > 0 && document.GetCharAt(offset - 1) == '{' ? document.CreateAnchor(offset) : null;
		}

		static void Remember(IDocument document, State state, ITextAnchor open, int brace)
		{
			var start = document.CreateAnchor(brace);
			var end = document.CreateAnchor(brace + 1);
			// Once the brace is deleted these two never enclose another one.
			start.MovementType = AnchorMovementType.AfterInsertion;
			end.MovementType = AnchorMovementType.BeforeInsertion;
			state.Braces.RemoveAll(other => !IsThere(other));
			state.Braces.Add((open, start, end));
		}

		static bool IsThere((ITextAnchor Open, ITextAnchor Start, ITextAnchor End) brace)
			=> !brace.Open.IsDeleted && !brace.Start.IsDeleted && !brace.End.IsDeleted && brace.End.Offset == brace.Start.Offset + 1;

		/// <summary>Whether the braces between the offsets close a block that began before, and whether they leave one open. Those of strings and comments do not count.</summary>
		static (bool Closes, bool Opens) Braces(ITextEditor editor, int start, int end)
		{
			var kinds = editor.GetService(typeof(ITextKindService)) as ITextKindService;
			int depth = 0;
			bool closes = false;
			for (int offset = start; offset < end; offset++) {
				char c = editor.Document.GetCharAt(offset);
				if (c is not ('{' or '}') || kinds?.IsStringOrComment(offset) == true)
					continue;
				if (c == '{')
					depth++;
				else if (depth > 0)
					depth--;
				else
					closes = true;
			}
			return (closes, depth > 0);
		}

		/// <summary>
		/// Goes over the closing brace that a completion put in, when the user types it and only white space lies in between, as in
		/// Visual Studio; the empty lines in front of it go. A brace that the user wrote stays, and so does one that is needed for another block.
		/// </summary>
		/// <returns>True when the character must not be typed any more.</returns>
		public static bool TypeOver(ITextEditor editor, char ch)
		{
			if (ch != '}' || editor.SelectionLength > 0 || !states.TryGetValue(editor.Document, out var state))
				return false;
			var document = editor.Document;
			int caret = editor.Caret.Offset, brace = caret;
			while (brace < document.TextLength && char.IsWhiteSpace(document.GetCharAt(brace)))
				brace++;
			int index = state.Braces.FindIndex(other => IsThere(other) && other.Start.Offset == brace);
			if (index < 0 || document.GetCharAt(brace) != '}' || state.Braces[index].Open.Offset > caret || Braces(editor, state.Braces[index].Open.Offset, caret).Opens)
				return false;
			state.Braces.RemoveAt(index);
			var line = document.GetLineByOffset(caret);
			var braceLine = document.GetLineByOffset(brace);
			// On a line of its own the brace keeps its place.
			bool isBlank = string.IsNullOrWhiteSpace(document.GetText(line.Offset, caret - line.Offset)) && string.IsNullOrWhiteSpace(document.GetText(braceLine.Offset, brace - braceLine.Offset));
			int from = isBlank ? line.Offset : caret, to = isBlank ? braceLine.Offset : brace;
			// Nothing is left to complete on the lines that go. For the others the brace is one that was typed.
			state.Waiting.RemoveAll(place => place.IsDeleted || isBlank && place.Caret.Offset >= from && place.Caret.Offset < to);
			var typedOver = state.Waiting.Where(place => place.TypedEnd.Offset >= caret && place.TypedEnd.Offset <= brace).ToArray();
			if (to > from)
				document.Remove(from, to - from);
			editor.Caret.Offset = brace + 1 - Math.Max(0, to - from);
			foreach (var place in typedOver)
				place.TypedEnd = document.CreateAnchor(editor.Caret.Offset);
			return true;
		}
	}
}
