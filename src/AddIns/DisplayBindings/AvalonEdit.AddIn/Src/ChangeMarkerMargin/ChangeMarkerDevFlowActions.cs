using System.Linq;
using System.Text.Json;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Widgets.MyersDiff;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	[DevFlowUIThread]
	public static class ChangeMarkerDevFlowActions
	{
		[DevFlowAction("od.editor.change-markers", Description = "The lines of the active editor that the change marker margin marks as different from the committed version")]
		public static string ChangeMarkers()
		{
			var editor = (SD.GetActiveViewContentService<ITextEditor>()?.GetService(typeof(CodeEditor)) as CodeEditor)?.PrimaryTextEditor;
			var watcher = editor?.TextArea.LeftMargins.OfType<ChangeMarkerMargin>().FirstOrDefault()?.ChangeWatcher;
			if (watcher == null)
				return JsonSerializer.Serialize(new { success = false, error = "The active view has no change marker margin." });
			return JsonSerializer.Serialize(new {
				success = true,
				markers = Enumerable.Range(1, editor.Document.LineCount)
					.Select(line => new { line, change = watcher.GetChange(line).Change.ToString() })
					.Where(marker => marker.change != nameof(ChangeType.None)).ToArray()
			});
		}
	}
}
