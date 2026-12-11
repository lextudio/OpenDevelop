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
		[DevFlowAction("od.editor.complete", Description = "Ask the active editor for completion as Ctrl+Space does (the routed command of its text area); od.editor.completion-status reads the window")]
		public static string Complete()
		{
			var textArea = SD.GetActiveViewContentService<ITextEditor>()?.GetService(typeof(TextArea)) as TextArea;
			RoutedCommand command = textArea?.CommandBindings.OfType<CommandBinding>().Select(b => b.Command).OfType<RoutedCommand>()
				.FirstOrDefault(c => c.Name == "CtrlSpaceCompletion");
			if (command == null)
				return JsonSerializer.Serialize(new { success = false, error = "no active editor with completion" });
			command.Execute(null, textArea);
			return JsonSerializer.Serialize(new { success = true });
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
				if (content == null && !request.Handled) {
					foreach (var getContent in request.AsyncContent) {
						content = await getContent(CancellationToken.None);
						if (content != null)
							break;
					}
				}
				return JsonSerializer.Serialize(new { success = true, handled = content != null, text = content as string, type = content?.GetType().Name });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}
	}
}
