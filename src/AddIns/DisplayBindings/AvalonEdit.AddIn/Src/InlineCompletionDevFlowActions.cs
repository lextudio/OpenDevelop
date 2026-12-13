using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Editing;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using ICSharpCode.SharpDevelop.Extensibility;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>The od.inline-completion.* actions: drive the ghost text of the active editor (doc/technotes/inline-completion.md).</summary>
	public static class InlineCompletionDevFlowActions
	{
		[DevFlowAction("od.inline-completion.sources", Description = "List the installed inline completion sources (id, display name) and the ones that apply to the active file")]
		public static Task<string> Sources() => SD.MainThread.InvokeAsync(() => {
			string file = ActiveTextArea(out _)?.Item2;
			var all = ExtensionInlineCompletionSource.All;
			return JsonSerializer.Serialize(new {
				success = true,
				file,
				sources = all.Select(s => new { id = s.Id, displayName = s.DisplayName, applies = file != null && s.AppliesTo(file) }),
			});
		});

		[DevFlowAction("od.inline-completion.request", Description = "Ask for inline completion at caretOffset (-1: the caret) of the active editor through the Alt+\\ command, wait up to timeoutSeconds, and report the suggestion shown")]
		public static async Task<string> RequestAsync(int caretOffset = -1, int timeoutSeconds = 60)
		{
			var started = await SD.MainThread.InvokeAsync(() => {
				var target = ActiveTextArea(out string error);
				if (target == null)
					return (false, error);
				TextArea textArea = target.Item1;
				if (caretOffset >= 0)
					textArea.Caret.Offset = Math.Min(caretOffset, textArea.Document.TextLength);
				if (!InlineCompletionController.RequestCommand.CanExecute(null, textArea))
					return (false, "The inline completion command is not available in this editor.");
				InlineCompletionController.RequestCommand.Execute(null, textArea);
				return (true, (string)null);
			});
			if (!started.Item1)
				return JsonSerializer.Serialize(new { success = false, error = started.Item2 });
			var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
			var watch = System.Diagnostics.Stopwatch.StartNew();
			while (true) {
				var state = await SD.MainThread.InvokeAsync(() => {
					var controller = Controller(out _);
					return (requesting: controller?.IsRequesting ?? false, suggestion: controller?.Suggestion);
				});
				if (!state.requesting || DateTime.UtcNow > deadline)
					return JsonSerializer.Serialize(new { success = state.suggestion != null, timedOut = state.requesting, suggestion = state.suggestion, milliseconds = watch.ElapsedMilliseconds });
				await Task.Delay(100);
			}
		}

		[DevFlowAction("od.inline-completion.accept", Description = "Accept the suggestion shown in the active editor, as Tab does, and report the document text and caret")]
		public static Task<string> Accept() => SD.MainThread.InvokeAsync(() => {
			var controller = Controller(out string error);
			if (controller == null)
				return JsonSerializer.Serialize(new { success = false, error });
			bool accepted = controller.Accept();
			var textArea = ActiveTextArea(out _).Item1;
			return JsonSerializer.Serialize(new { success = accepted, text = textArea.Document.Text, caretOffset = textArea.Caret.Offset, canUndo = textArea.Document.UndoStack.CanUndo });
		});

		static Tuple<TextArea, string> ActiveTextArea(out string error)
		{
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			var textArea = (editor as AvalonEditTextEditorAdapter)?.TextEditor?.TextArea;
			error = textArea == null ? "No active AvalonEdit text editor." : null;
			return textArea == null ? null : Tuple.Create(textArea, editor.FileName?.ToString());
		}

		static InlineCompletionController Controller(out string error)
		{
			var textArea = ActiveTextArea(out error)?.Item1;
			var controller = textArea?.TextView.GetService(typeof(InlineCompletionController)) as InlineCompletionController;
			if (textArea != null && controller == null)
				error = "The active editor has no inline completion.";
			return controller;
		}
	}
}
