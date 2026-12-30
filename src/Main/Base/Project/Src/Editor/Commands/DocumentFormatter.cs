using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// Formats a document and organizes its imports through its language service: for the menu commands, and before a save
	/// when Tools &gt; Options &gt; Text Editor &gt; Behavior asks for it.
	/// </summary>
	public static class DocumentFormatter
	{
		/// <summary>A save never waits longer than this for the language service; the file is then written as it is.</summary>
		static readonly TimeSpan saveTimeout = TimeSpan.FromSeconds(3);

		/// <summary>Whether File &gt; Save and Save All format the document first. Off by default.</summary>
		public static bool FormatOnSave {
			get => SD.PropertyService.Get("TextEditor.FormatOnSave", false);
			set => SD.PropertyService.Set("TextEditor.FormatOnSave", value);
		}

		/// <summary>Whether File &gt; Save and Save All remove unnecessary imports and sort the others first. Off by default.</summary>
		public static bool OrganizeImportsOnSave {
			get => SD.PropertyService.Get("TextEditor.OrganizeImportsOnSave", false);
			set => SD.PropertyService.Set("TextEditor.OrganizeImportsOnSave", value);
		}

		static bool HasSaveActions => FormatOnSave || OrganizeImportsOnSave;

		/// <summary>Formats <paramref name="selection"/>, or everything when it is null. False if no language service has the file.</summary>
		public static Task<bool> FormatAsync(ITextEditor editor, TextSpan? selection, CancellationToken cancellationToken)
			=> ApplyAsync(editor, async (protocol, document, _, options) => (await protocol.TextDocumentFormattingAsync(document, selection, cancellationToken, options)).Value, cancellationToken);

		/// <summary>Whether the editor's language indents lines by itself or a language service has the file.</summary>
		public static bool CanIndentLines(ITextEditor editor)
			=> editor?.Language?.FormattingStrategy is { } strategy
				&& (IndentsLines(strategy) || editor.FileName != null && SD.GetService<LanguageServiceRegistry>()?.TryGetService(editor.FileName, out _) == true);

		static bool IndentsLines(IFormattingStrategy strategy)
			=> strategy is not DefaultFormattingStrategy
				|| strategy.GetType().GetMethod(nameof(IFormattingStrategy.IndentLines), [typeof(ITextEditor), typeof(int), typeof(int)])?.DeclaringType != typeof(DefaultFormattingStrategy);

		/// <summary>Corrects the indentation of the lines, and nothing else, by the language itself or by its language service.</summary>
		public static void IndentLines(ITextEditor editor, int beginLine, int endLine)
		{
			var strategy = editor.Language.FormattingStrategy;
			if (IndentsLines(strategy)) {
				using (editor.Document.OpenUndoGroup())
					strategy.IndentLines(editor, beginLine, endLine);
			} else {
				IndentLinesAsync(editor, beginLine, endLine, CancellationToken.None).FireAndForget();
			}
		}

		internal static Task<bool> IndentLinesAsync(ITextEditor editor, int beginLine, int endLine, CancellationToken cancellationToken)
		{
			var lines = new TextSpan(new TextPosition(beginLine, 1), new TextPosition(endLine, editor.Document.GetLineByNumber(endLine).Length + 1));
			return ApplyAsync(editor, async (protocol, document, text, options) =>
				GetIndentation(text, (await protocol.TextDocumentFormattingAsync(document, lines, cancellationToken, options)).Value, beginLine, endLine), cancellationToken);
		}

		/// <summary>
		/// What <paramref name="edits"/> do to the white space at the start of these lines. Nothing when they change more than
		/// white space: then no line can be told from another.
		/// </summary>
		internal static IReadOnlyList<TextEdit> GetIndentation(string text, IReadOnlyList<TextEdit> edits, int beginLine, int endLine)
		{
			if (edits.Count == 0)
				return edits;
			var before = new TextDocument(text);
			var formatted = new TextDocument(text);
			Apply(formatted, edits);
			string after = formatted.Text;
			var result = new List<TextEdit>();
			int position = 0;
			foreach (var line in before.Lines) {
				bool isFirst = true;
				for (int i = line.Offset; i < line.EndOffset; i++) {
					if (char.IsWhiteSpace(text[i]))
						continue;
					while (position < after.Length && char.IsWhiteSpace(after[position]))
						position++;
					if (position == after.Length || after[position] != text[i])
						return [];
					if (isFirst && line.LineNumber >= beginLine && line.LineNumber <= endLine) {
						int start = formatted.GetLineByOffset(position).Offset;
						string indentation = after.Substring(start, position - start);
						if (string.IsNullOrWhiteSpace(indentation) && indentation != text.Substring(line.Offset, i - line.Offset))
							result.Add(new TextEdit(new TextSpan(new TextPosition(line.LineNumber, 1), new TextPosition(line.LineNumber, i - line.Offset + 1)), indentation));
					}
					isFirst = false;
					position++;
				}
			}
			return string.IsNullOrWhiteSpace(after.Substring(position)) ? result : [];
		}

		/// <summary>Whether the language formats text by itself; the default strategy does nothing.</summary>
		internal static bool FormatsLines(IFormattingStrategy strategy)
			=> strategy is not DefaultFormattingStrategy
				|| strategy.GetType().GetMethod(nameof(IFormattingStrategy.FormatLines), [typeof(ITextEditor)])?.DeclaringType != typeof(DefaultFormattingStrategy);

		static void Apply(IDocument document, IReadOnlyList<TextEdit> edits)
		{
			foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
				int start = document.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column);
				int end = document.GetOffset(edit.Span.End.Line, edit.Span.End.Column);
				document.Replace(start, end - start, edit.NewText);
			}
		}

		/// <summary>Removes the unnecessary imports and sorts the others. False if no language service has the file.</summary>
		public static Task<bool> OrganizeImportsAsync(ITextEditor editor, CancellationToken cancellationToken)
			=> ApplyAsync(editor, async (protocol, document, _, _) => (await protocol.RoslynOrganizeImportsAsync(document, cancellationToken)).Value, cancellationToken);

		static async Task<bool> ApplyAsync(ITextEditor editor, Func<IRoslynLanguageProtocol, TextDocumentIdentifier, string, TypingOptions, Task<IReadOnlyList<TextEdit>>> getEdits, CancellationToken cancellationToken)
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || editor.FileName == null || !registry.TryGetProtocol(editor.FileName, out var protocol))
				return false;

			// The second save action may come from a thread pool continuation.
			var (version, text, options) = await SD.MainThread.InvokeAsync(() => (editor.Document.Version, editor.Document.Text, TypingAssistance.OptionsOf(editor)));
			var document = new TextDocumentIdentifier(editor.FileName);
			await protocol.TextDocumentDidChangeAsync(document, text, cancellationToken);
			var edits = await getEdits(protocol, document, text, options);
			await SD.MainThread.InvokeAsync(() => {
				cancellationToken.ThrowIfCancellationRequested();
				// The edits are for the text that was sent: typing in the meantime wins.
				if (edits.Count == 0 || (version != null ? !IsSameVersion(version, editor.Document.Version) : editor.Document.Text != text))
					return;
				using (editor.Document.OpenUndoGroup())
					Apply(editor.Document, edits);
			});
			return true;
		}

		static bool IsSameVersion(ITextSourceVersion before, ITextSourceVersion now)
			=> now != null && now.BelongsToSameDocumentAs(before) && now.CompareAge(before) == 0;

		/// <summary>
		/// Runs <paramref name="save"/> for the user's Save or Save All: at once without save actions, else after they ran on
		/// the changed text editors among <paramref name="contents"/>. Saves that must be done when the call returns (before a
		/// build, when a document closes) do not come through here and write the text as it is.
		/// </summary>
		internal static void RunSave(IEnumerable<IViewContent> contents, Action save)
		{
			// A designer's view has no editor service of its own: the text behind it may be older than the design.
			var editors = !HasSaveActions ? Array.Empty<ITextEditor>() : contents.Where(content => content is { IsDirty: true })
				.Select(content => content.GetService<ITextEditor>()).Where(editor => editor?.FileName != null).Distinct().ToArray();
			if (editors.Length == 0)
				save();
			else
				RunSaveAsync(editors, save).FireAndForget();
		}

		static async Task RunSaveAsync(ITextEditor[] editors, Action save)
		{
			using (var timeout = new CancellationTokenSource(saveTimeout)) {
				foreach (var editor in editors) {
					try {
						// The language service may not react to the token: the save goes on regardless.
						await RunSaveActionsAsync(editor, timeout.Token).WaitAsync(timeout.Token);
					} catch (OperationCanceledException) {
						LoggingService.Warn("Saving '" + editor.FileName + "' without all save actions: the language service took too long.");
					} catch (Exception ex) {
						LoggingService.Warn("Save actions failed for '" + editor.FileName + "'. " + ex.Message);
					}
				}
			}
			await SD.MainThread.InvokeAsync(save);
		}

		static async Task RunSaveActionsAsync(ITextEditor editor, CancellationToken cancellationToken)
		{
			if (OrganizeImportsOnSave)
				await OrganizeImportsAsync(editor, cancellationToken);
			if (FormatOnSave)
				await FormatAsync(editor, null, cancellationToken);
		}
	}
}
