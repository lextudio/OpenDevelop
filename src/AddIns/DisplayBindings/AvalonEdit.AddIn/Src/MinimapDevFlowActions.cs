using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	[DevFlowUIThread]
	public static class MinimapDevFlowActions
	{
		[DevFlowAction("od.editor.minimap", Description = "Report the active editor minimap and its viewport; optionally change the editor option")]
		public static string Minimap(bool? enabled = null)
		{
			if (enabled.HasValue) CodeEditorOptions.Instance.ShowMinimap = enabled.Value;
			var editor = Find<CodeEditorView>(SD.Workbench.ActiveViewContent?.Control as DependencyObject);
			var minimap = Find<ICSharpCode.AvalonEdit.Minimap>(editor);
			var view = editor?.TextArea.TextView;
			return JsonSerializer.Serialize(new {
				option = CodeEditorOptions.Instance.ShowMinimap,
				editorOption = editor?.ShowMinimap,
				visible = minimap?.IsVisible ?? false,
				captured = minimap?.IsMouseCaptured ?? false,
				width = minimap?.ActualWidth ?? 0,
				height = minimap?.ActualHeight ?? 0,
				offset = editor?.VerticalOffset ?? 0,
				firstLine = view != null && view.VisualLinesValid ? view.VisualLines.FirstOrDefault()?.FirstDocumentLine.LineNumber : null,
				lastLine = view != null && view.VisualLinesValid ? view.VisualLines.LastOrDefault()?.LastDocumentLine.LineNumber : null
			});
		}

		static T Find<T>(DependencyObject root) where T : DependencyObject
		{
			if (root is T match) return match;
			if (root == null) return null;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
				var result = Find<T>(VisualTreeHelper.GetChild(root, i));
				if (result != null) return result;
			}
			return null;
		}
	}
}
