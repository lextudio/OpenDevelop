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
			// Report the layout the change produces, not the one from before it.
			if (enabled.HasValue)
				editor?.UpdateLayout();
			var minimap = Find<EditorMinimap>(editor);
			var view = editor?.TextArea.TextView;
			// Where the minimap sits, in the editor's coordinates: between the text and the vertical scroll bar.
			var vertical = FindAll<System.Windows.Controls.Primitives.ScrollBar>(editor).FirstOrDefault(b => b.Orientation == System.Windows.Controls.Orientation.Vertical);
			var horizontal = FindAll<System.Windows.Controls.Primitives.ScrollBar>(editor).FirstOrDefault(b => b.Orientation == System.Windows.Controls.Orientation.Horizontal);
			object Bounds(FrameworkElement e) => e == null || editor == null || !e.IsVisible ? null
				: e.TransformToAncestor(editor).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)) is var r
					? new { left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom } : null;
			return JsonSerializer.Serialize(new {
				option = CodeEditorOptions.Instance.ShowMinimap,
				editorOption = editor != null && EditorMinimap.GetIsShown(editor),
				visible = minimap?.IsVisible ?? false,
				captured = minimap?.IsMouseCaptured ?? false,
				width = minimap?.ActualWidth ?? 0,
				height = minimap?.ActualHeight ?? 0,
				offset = editor?.VerticalOffset ?? 0,
				firstLine = view != null && view.VisualLinesValid ? view.VisualLines.FirstOrDefault()?.FirstDocumentLine.LineNumber : null,
				minimapBounds = Bounds(minimap),
				textBounds = Bounds(view),
				verticalScrollBarBounds = Bounds(vertical),
				horizontalScrollBarBounds = Bounds(horizontal),
				lastLine = view != null && view.VisualLinesValid ? view.VisualLines.LastOrDefault()?.LastDocumentLine.LineNumber : null
			});
		}

		static System.Collections.Generic.IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
		{
			if (root == null) yield break;
			if (root is T match) yield return match;
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
				foreach (var child in FindAll<T>(VisualTreeHelper.GetChild(root, i)))
					yield return child;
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
