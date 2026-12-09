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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// Menu command to reformat selected code or whole document according to formatter settings.
	/// </summary>
	[Contribution]
	public class ReformatSelection : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.TextAreaContextMenu.Reformat}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu.WithPriority(100)],
			ItemId = "Reformat",
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "I"),
		};

		/// <summary>
		/// Starts the command.
		/// </summary>
		protected override void Run(IClientContext context)
		{
			// Formatting must not block the UI thread on the language service; see
			// roslyn-host-process.md §5.1 and the same pattern in FindReferencesCommand.
			// The editor context menu passes its editor as the owner; with a designer as the active view
			// content there is no ITextEditor on the active view.
			_ = RunAsync(SDExtensibilityHost.CallerOf(context) as ITextEditor ?? SD.GetActiveViewContentService<ITextEditor>());
		}

		async Task RunAsync(ITextEditor editor)
		{
			if (editor == null)
				return;
			
			var registry = SD.GetService<LanguageServiceRegistry>();
			if (registry == null || !registry.TryGetProtocol(editor.FileName, out var protocol)) {
				editor.Language.FormattingStrategy.FormatLines(editor);
				return;
			}

			var documentId = new ICSharpCode.SharpDevelop.LanguageServices.DocumentId(editor.FileName);
			TextSpan? selection = null;
			if (editor.SelectionLength > 0) {
				var start = editor.Document.GetLocation(editor.SelectionStart);
				var end = editor.Document.GetLocation(editor.SelectionStart + editor.SelectionLength);
				selection = new TextSpan(
					new TextPosition(start.Line, start.Column),
					new TextPosition(end.Line, end.Column));
			}

			try {
				var document = new ICSharpCode.SharpDevelop.LanguageServices.Protocol.TextDocumentIdentifier(editor.FileName);
				await protocol.TextDocumentDidChangeAsync(document, editor.Document.Text, CancellationToken.None);
				var edits = (await protocol.TextDocumentFormattingAsync(document, selection, CancellationToken.None)).Value;
				foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
					int startOffset = editor.Document.GetOffset(edit.Span.Start.Line, edit.Span.Start.Column);
					int endOffset = editor.Document.GetOffset(edit.Span.End.Line, edit.Span.End.Column);
					editor.Document.Replace(startOffset, endOffset - startOffset, edit.NewText);
				}
			} catch (Exception ex) {
				LoggingService.Warn("Format failed for '" + editor.FileName + "'. " + ex.Message);
			}
		}
	}
}
