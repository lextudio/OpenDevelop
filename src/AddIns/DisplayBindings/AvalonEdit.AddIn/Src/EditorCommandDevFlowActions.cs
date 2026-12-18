// DevFlow access to the editing commands a key press runs in the AvalonEdit control, for integration tests. The text-input
// events that od.editor.type-text raises do not reach them: Tab, Shift+Tab, Enter and Undo are command bindings.

using System.Text.Json;
using System.Windows.Documents;
using System.Windows.Input;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	[DevFlowUIThread]
	public static class EditorCommandDevFlowActions
	{
		/// <param name="name">TabForward, TabBackward, EnterParagraphBreak, Undo or Redo.</param>
		/// <param name="caretOffset">Moves the caret first when it is 0 or more.</param>
		[DevFlowAction("od.editor.editing-command", Description = "Run an editing command (TabForward, TabBackward, EnterParagraphBreak, Undo, Redo) on the active editor's text area, the way its key binding does, and report the document text, the caret and whether the undo stack still has an entry; caretOffset >= 0 moves the caret first")]
		public static string EditingCommand(string name, int caretOffset = -1)
		{
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			var textArea = (editor as AvalonEditTextEditorAdapter)?.TextEditor?.TextArea;
			if (textArea == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active AvalonEdit text editor." });
			RoutedCommand command;
			switch (name) {
				case "TabForward": command = EditingCommands.TabForward; break;
				case "TabBackward": command = EditingCommands.TabBackward; break;
				case "EnterParagraphBreak": command = EditingCommands.EnterParagraphBreak; break;
				case "Undo": command = ApplicationCommands.Undo; break;
				case "Redo": command = ApplicationCommands.Redo; break;
				default: return JsonSerializer.Serialize(new { success = false, error = "Unknown command " + name });
			}
			if (caretOffset >= 0)
				textArea.Caret.Offset = System.Math.Min(caretOffset, textArea.Document.TextLength);
			bool canExecute = command.CanExecute(null, textArea);
			if (canExecute)
				command.Execute(null, textArea);
			return JsonSerializer.Serialize(new {
				success = true,
				executed = canExecute,
				text = textArea.Document.Text,
				caretOffset = textArea.Caret.Offset,
				canUndo = textArea.Document.UndoStack.CanUndo,
			});
		}

		[DevFlowAction("od.editor.select", Description = "Select length characters from the document offset start in the active text editor, as dragging over them does (the caret goes to the end of the selection), and report the selected text and the caret; length 0 only moves the caret")]
		public static string Select(int start, int length)
		{
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active text editor." });
			int documentLength = editor.Document.TextLength;
			if (start < 0 || length < 0 || start + length > documentLength)
				return JsonSerializer.Serialize(new { success = false, error = $"The range {start}+{length} is outside the document ({documentLength} characters)." });
			editor.Select(start, length);
			return JsonSerializer.Serialize(new { success = true, selectedText = editor.SelectedText, caretOffset = editor.Caret.Offset });
		}
	}
}
