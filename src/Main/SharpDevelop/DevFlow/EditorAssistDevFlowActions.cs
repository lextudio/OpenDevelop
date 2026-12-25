using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.SharpDevelop.Editor;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class EditorAssistDevFlowActions
	{
		[DevFlowAction("od.editor.caret", Description = "The file and the caret line of the text editor in front")]
		public static string Caret()
		{
			var editor = SD.GetActiveViewContentService<ITextEditor>();
			return JsonSerializer.Serialize(editor == null
				? new { success = false, file = "", line = 0, text = "" }
				: new { success = true, file = editor.FileName.ToString(), line = editor.Caret.Line, text = editor.Document.GetText(editor.Document.GetLineByNumber(editor.Caret.Line)) });
		}

		[DevFlowAction("od.editor.complete", Description = "Ask the active editor for completion as Ctrl+Space does (the routed command of its text area); od.editor.completion-status reads the window. accept=true presses Tab in the text area while the window is open, which inserts the selected item")]
		public static string Complete(bool accept = false)
		{
			if (accept) {
				var editor = SD.GetActiveViewContentService<ITextEditor>();
				if (editor?.ActiveCompletionWindow == null || editor.GetService(typeof(TextArea)) is not TextArea target)
					return JsonSerializer.Serialize(new { success = false, error = "no completion window is open" });
				// The preview event is the one the window listens to: it handles the key before the text area indents.
				var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(target),
					System.Environment.TickCount, System.Windows.Input.Key.Tab) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
				target.RaiseEvent(key);
				return JsonSerializer.Serialize(new { success = key.Handled && editor.ActiveCompletionWindow == null });
			}
			var textArea = SD.GetActiveViewContentService<ITextEditor>()?.GetService(typeof(TextArea)) as TextArea;
			RoutedCommand command = textArea?.CommandBindings.OfType<CommandBinding>().Select(b => b.Command).OfType<RoutedCommand>()
				.FirstOrDefault(c => c.Name == "CtrlSpaceCompletion");
			if (command == null)
				return JsonSerializer.Serialize(new { success = false, error = "no active editor with completion" });
			command.Execute(null, textArea);
			return JsonSerializer.Serialize(new { success = true });
		}

		static System.Windows.Documents.FlowDocument FindFlowDocument(object content)
		{
			object current = content;
			for (int depth = 0; depth < 8 && current != null; depth++) {
				switch (current) {
					case System.Windows.Documents.FlowDocument document: return document;
					case System.Windows.Controls.FlowDocumentScrollViewer viewer: current = viewer.Document; break;
					case System.Windows.Controls.Primitives.Popup popup: current = popup.Child; break;
					case System.Windows.Controls.Decorator decorator: current = decorator.Child; break;
					case System.Windows.Controls.ContentControl control: current = control.Content; break;
					default: return null;
				}
			}
			return null;
		}

		static int CountColoredRuns(System.Windows.Documents.BlockCollection blocks)
		{
			int count = 0;
			foreach (var block in blocks)
				if (block is System.Windows.Documents.Paragraph paragraph)
					foreach (var inline in paragraph.Inlines)
						if (inline is System.Windows.Documents.Run run && run.ReadLocalValue(System.Windows.Documents.TextElement.ForegroundProperty) != System.Windows.DependencyProperty.UnsetValue)
							count++;
			return count;
		}

		[DevFlowAction("od.editor.tooltip", Description = "The tooltip the active editor shows for an offset, asked as hovering asks: handled says whether one is there, text is a text one's content, type any other's type")]
		public static async Task<string> GetToolTip(int offset)
		{
			try {
				var editor = SD.GetActiveViewContentService<ITextEditor>();
				if (editor == null)
					return JsonSerializer.Serialize(new { success = false, error = "no active editor" });
				var request = new ToolTipRequestEventArgs(editor) { LogicalPosition = editor.Document.GetLocation(offset) };
				ToolTipRequestService.RequestToolTip(request);
				object content = request.ContentToShow;
				if (content == null) {
					foreach (var getContent in request.AsyncContent) {
						content = await getContent(CancellationToken.None);
						if (content != null)
							break;
					}
				}
				// A rich tooltip (a popup over a FlowDocument, as the language service's quick info is) reports its text and how many
				// of its runs carry their own colour, so a test can tell a classified signature from plain text.
				var document = FindFlowDocument(content);
				string documentText = document == null ? null : new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd).Text;
				int coloredRuns = document == null ? 0 : CountColoredRuns(document.Blocks);
				return JsonSerializer.Serialize(new { success = true, handled = content != null, text = content as string ?? documentText, type = content?.GetType().Name, coloredRuns });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}
	}
}
