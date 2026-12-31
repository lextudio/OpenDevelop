using System.IO;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Editor;

namespace ICSharpCode.SharpDevelop.Editor;

/// <summary>
/// Applies a complete text replacement through an open editor where possible. This is project/UI
/// plumbing, deliberately independent of whichever language service produced the replacement.
/// </summary>
public static class EditorFileOperations
{
	public static void OpenAndReplaceText(string filePath, string newText) => OpenAndReplaceText(filePath, newText, switchToOpenedView: true);

	/// <param name="switchToOpenedView">False for a change of several files: the document in front stays there.</param>
	public static void OpenAndReplaceText(string filePath, string newText, bool switchToOpenedView)
	{
		var viewContent = SD.FileService.OpenFile(FileName.Create(filePath), switchToOpenedView);
		var editor = viewContent?.GetService<ITextEditor>();
		if (editor != null) {
			ReplaceText(editor, newText);
		} else {
			File.WriteAllText(filePath, newText);
		}
	}

	/// <summary>Gives the editor another text as one step for Undo. Only what differs is replaced: a breakpoint or a bookmark inside a
	/// replaced text is deleted, so a replacement of the whole text would take all of them away.</summary>
	public static void ReplaceText(ITextEditor editor, string newText)
	{
		using (editor.Document.OpenUndoGroup()) {
			if (editor.Document is TextDocument document)
				// As when a file of this size is loaded again: finding the places of the marks in a larger one takes too long.
				DocumentReload.ReplaceChangedPart(document, newText, moveAnchors: newText.Length <= 3_000_000 && document.TextLength <= 3_000_000);
			else
				editor.Document.Text = newText;
		}
	}
}
