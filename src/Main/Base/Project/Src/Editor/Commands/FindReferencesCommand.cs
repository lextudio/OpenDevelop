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

// Symbol-search UI is backend-neutral; C#/VB use Roslyn and LSP-backed languages use the
// standard textDocument/references request through ILanguageService.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor.Dialogs;
using ICSharpCode.SharpDevelop.Editor.Search;
using ICSharpCode.SharpDevelop.LanguageServices;
using SemanticLanguageService = ICSharpCode.SharpDevelop.LanguageServices.ILanguageService;
using TextLocation = ICSharpCode.AvalonEdit.Document.TextLocation;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// Finds every reference to the symbol at the caret across the whole solution and shows
	/// them in the Search Results pad.
	/// </summary>
	[Contribution]
	public class FindReferencesCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.Refactoring.FindReferencesCommand}") {
			Placements = [
				CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "GotoDefinition").WithPriority(80),
				CommandPlacement.KnownPlacements.EntityContextMenu.WithInsertPosition(insertAfter: "Rename").WithPriority(40),
			],
			ItemId = "FindReferences",
			Icon = "Icons.16x16.SelectionArrow",
			Shortcut = new CommandShortcut(ModifierKey.None, "F12"),
		};

		protected override void Run(IClientContext context)
		{
			// The editor context menu passes its editor as the owner. The active view is not that
			// editor when a designer (WinForms Form1.cs) is the active view content and has no ITextEditor.
			var editor = SDExtensibilityHost.CallerOf(context) as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null || editor.FileName == null)
				return;
			_ = RunAsync(editor);
		}

		async Task RunAsync(ITextEditor editor)
		{
			string fileName = editor.FileName.ToString();
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(editor.FileName, out var service))
				return;

			// In a large solution the search takes a minute or more.
			var cancellation = new CancellationTokenSource();
			using var progress = SD.StatusBar.CreateCancellableProgressMonitor(cancellation);
			progress.TaskName = StringParser.Parse("${res:SharpDevelop.Refactoring.FindReferences}");
			progress.Progress = double.NaN;
			SymbolReferencesResult result;
			try {
				var id = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(fileName);
				await service.UpsertDocumentAsync(id, editor.Document.Text, CancellationToken.None);
				result = await service.FindReferencesAsync(id, editor.Caret.Offset, cancellation.Token);
			} catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
				return;
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, "${res:SharpDevelop.Refactoring.FindReferencesError}");
				return;
			}
			if (result == null)
				return;

			var matches = result.References.Select(target => ToSearchResultMatch(target, editor)).Where(m => m != null).ToArray();
			string title = StringParser.Parse("${res:SharpDevelop.Refactoring.FindReferences}") + " '" + result.Subject + "'";
			SearchResultsHost.Current.ShowSearchResults(title, matches);
			SearchResultsHost.Current.BringToFront();
		}

		internal static SearchResultMatch ToSearchResultMatch(NavigationTarget target, ITextEditor activeEditor)
			=> ToSearchResultMatch(target, activeEditor.FileName, () => activeEditor.Document.Text);

		/// <summary>The search result for a place a language service gave, with the text of its line, or null when the file cannot be
		/// read. The text of <paramref name="openFile"/> comes from <paramref name="openText"/>, because it may not be saved.</summary>
		public static SearchResultMatch ToSearchResultMatch(NavigationTarget target, FileName openFile, Func<string> openText)
		{
			if (string.IsNullOrEmpty(target.FileName) || target.Span == null)
				return null;

			var span = target.Span.Value;
			string text;
			try {
				text = FileName.Create(target.FileName) == openFile
					? openText()
					: File.ReadAllText(target.FileName);
			} catch (IOException) {
				return null;
			} catch (UnauthorizedAccessException) {
				return null;
			}
			int startOffset = GetOffset(text, span.Start.Line, span.Start.Column);
			int endOffset = GetOffset(text, span.End.Line, span.End.Column);

			return new SearchResultMatch(
				FileName.Create(target.FileName),
				new TextLocation(span.Start.Line, span.Start.Column),
				new TextLocation(span.End.Line, span.End.Column),
				startOffset, Math.Max(0, endOffset - startOffset),
				LineOf(text, startOffset, endOffset), defaultTextColor: null);
		}

		/// <summary>The line that begins the match, with the match in bold, as a text search shows it.</summary>
		static RichText LineOf(string text, int startOffset, int endOffset)
		{
			int start = startOffset == 0 ? 0 : text.LastIndexOf('\n', startOffset - 1) + 1;
			int end = text.IndexOfAny(['\r', '\n'], startOffset);
			if (end < 0)
				end = text.Length;
			var model = new RichTextModel();
			if (Math.Min(end, endOffset) > startOffset)
				model.SetFontWeight(startOffset - start, Math.Min(end, endOffset) - startOffset, System.Windows.FontWeights.Bold);
			return new RichText(text[start..end], model);
		}

		internal static int GetOffset(string text, int requestedLine, int requestedColumn)
		{
			int line = 1;
			int offset = 0;
			while (offset < text.Length && line < requestedLine) {
				if (text[offset++] == '\n')
					line++;
			}
			return Math.Min(text.Length, offset + Math.Max(0, requestedColumn - 1));
		}
	}

	/// <summary>
	/// Renames the symbol at the caret across the whole solution, via the shared
	/// <see cref="ILanguageService"/> contract (Roslyn for C#/VB, the equivalent LSP request for
/// other languages) rather than talking to a live backend symbol directly - the modern
	/// replacement for the deleted NRefactory-era ResolveResult-based RenameSymbolCommand/
	/// FindReferenceService.RenameSymbol.
	/// </summary>
	[Contribution]
	public class RenameSymbolCommand : MainThreadCommand
	{
		protected override bool ChangesText => true;

		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.Refactoring.RenameCommand}") {
			Placements = [CommandPlacement.KnownPlacements.SearchMenu.WithInsertPosition(insertAfter: "FindReferences").WithPriority(90)],
			ItemId = "Rename",
			EnabledWhen = ShellExtension.NotDecompiled,
			Shortcut = new CommandShortcut(ModifierKey.Control, "R"),
		};

		protected override void Run(IClientContext context)
		{
			// The editor context menu passes its editor as the owner. The active view is not that
			// editor when a designer (WinForms Form1.cs) is the active view content and has no ITextEditor.
			var editor = SDExtensibilityHost.CallerOf(context) as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null || editor.FileName == null)
				return;
			_ = RunAsync(editor);
		}

		async Task RunAsync(ITextEditor editor)
		{
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetService(editor.FileName, out var service))
				return;

			var id = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(editor.FileName.ToString());
			string oldName;
			SymbolKindInfo kind;
			try {
				await service.UpsertDocumentAsync(id, editor.Document.Text, CancellationToken.None);
				oldName = await service.GetSymbolNameAsync(id, editor.Caret.Offset, CancellationToken.None);
				kind = await service.GetSymbolKindAsync(id, editor.Caret.Offset, CancellationToken.None);
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, "${res:SharpDevelop.Refactoring.RenameError}");
				return;
			}
			if (oldName == null)
				return;

			// Per-keystroke validation must not call the language service: RenameSymbolDialog's
			// validator is synchronous, so awaiting there means blocking the UI thread on every
			// character typed - and a cross-process round trip once the service moves out
			// (doc/technotes/roslyn-host-process.md §5.1). Shape is checked locally as you type;
			// the authoritative check happens once, below, before anything is renamed.
			var dialog = new RenameSymbolDialog(name => IsIdentifierShaped(name, oldName)) {
				Owner = SD.Workbench.MainWindow,
				OldSymbolName = oldName,
				NewSymbolName = oldName,
				HasOverloadChoice = CanHaveOverloads(kind)
			};
			if (dialog.ShowDialog() != true)
				return;

			// The real check, once, off the keystroke path: this is what rejects a language keyword
			// or anything else the local shape test cannot know about.
			if (!await IsValidIdentifierAsync(service, id, dialog.NewSymbolName)) {
				SD.MessageService.ShowError(StringParser.Parse("${res:SharpDevelop.Refactoring.InvalidIdentifier}", new StringTagPair("Name", dialog.NewSymbolName)));
				return;
			}

			try {
				var editsByFile = await service.RenameSymbolAsync(
					id, editor.Caret.Offset, dialog.NewSymbolName, CancellationToken.None,
					dialog.RenameOverloads, dialog.RenameInStrings, dialog.RenameInComments);
				if (editsByFile.Count == 0)
					SD.StatusBar.SetMessage(StringParser.Format("${res:SharpDevelop.Refactoring.RenameNoChanges}", oldName), highlighted: true);
				foreach (var pair in editsByFile)
					ApplyEdits(pair.Key, pair.Value);
			} catch (Exception ex) {
				SD.MessageService.ShowException(ex, "${res:SharpDevelop.Refactoring.RenameError}");
			}
		}

		/// <summary>
		/// Whether <paramref name="name"/> has the shape of an identifier, decided locally so the
		/// rename dialog can validate on every keystroke without calling the language service.
		///
		/// Deliberately not the full answer: it accepts language keywords, which the service-side
		/// check above rejects. That split is the point - this one is on the typing path and must
		/// be instant, while the exact answer is needed only once, before the rename runs.
		///
		/// "-" and "." are part of a name only where <paramref name="oldName"/> has them (CSS, Dockerfile stages).
		/// </summary>
		public static bool IsIdentifierShaped(string name, string oldName)
		{
			if (string.IsNullOrEmpty(name))
				return false;
			if (!char.IsLetter(name[0]) && name[0] != '_')
				return false;
			for (int i = 1; i < name.Length; i++) {
				if (!char.IsLetterOrDigit(name[i]) && name[i] != '_' && !(name[i] is '-' or '.' && oldName.Contains(name[i])))
					return false;
			}
			return true;
		}

		/// <summary>Not a local variable, a parameter or a type. A language server tells no kinds, and does not take the choice either.</summary>
		internal static bool CanHaveOverloads(SymbolKindInfo kind) => kind is { IsMember: true };

		static Task<bool> IsValidIdentifierAsync(SemanticLanguageService service, ICSharpCode.SharpDevelop.LanguageServices.DocumentId id, string name)
		{
			return string.IsNullOrEmpty(name) ? Task.FromResult(false) : service.IsValidIdentifierAsync(id, name, CancellationToken.None);
		}

		/// <summary>
		/// Applies edits through the editor (in an open document) or straight to disk, matching
		/// <see cref="EditorFileOperations.OpenAndReplaceText"/>'s behavior - left dirty like any
		/// other in-editor edit so a multi-file rename surfaces every touched file for the user to
		/// review/undo/save.
		/// </summary>
		internal static void ApplyEdits(string fileName, IReadOnlyList<TextEdit> edits)
		{
			if (edits.Count == 0)
				return;

			if (!File.Exists(fileName))
				return;
			// The editor's text when the file is open: the edits count in it, and it may be ahead of the file on disk.
			string text = SD.FileService.GetFileContent(FileName.Create(fileName)).Text;

			foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
				int start = FindReferencesCommand.GetOffset(text, edit.Span.Start.Line, edit.Span.Start.Column);
				int end = FindReferencesCommand.GetOffset(text, edit.Span.End.Line, edit.Span.End.Column);
				text = text.Substring(0, start) + edit.NewText + text.Substring(end);
			}

			EditorFileOperations.OpenAndReplaceText(fileName, text, switchToOpenedView: false);
		}
	}
}
