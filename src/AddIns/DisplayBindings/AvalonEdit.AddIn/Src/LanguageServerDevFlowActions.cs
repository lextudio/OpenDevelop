// DevFlow access to what a language server adds to the active editor, for integration tests.

using System.Linq;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Documents;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using ICSharpCode.AvalonEdit.Folding;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	[DevFlowUIThread]
	public static class LanguageServerDevFlowActions
	{
		[DevFlowAction("od.editor.language-server", Description = "What a language server shows in the active editor: the number of highlighted occurrences, the link and inlay hint texts, the foldings, and the open parameter help (overload texts, the bold parameter, the selected overload)")]
		public static string GetState()
		{
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			if ((editor as AvalonEditTextEditorAdapter)?.TextEditor is not CodeEditorView view)
				return JsonSerializer.Serialize(new { success = false, error = "No active code editor." });
			var decorations = view.LanguageServerDecorations;
			var insight = editor.ActiveInsightWindow;
			return JsonSerializer.Serialize(new {
				success = true,
				highlights = decorations.HighlightCount,
				links = decorations.LinkTexts.ToArray(),
				hints = decorations.HintTexts.ToArray(),
				foldings = (view.TextArea.GetService(typeof(FoldingManager)) as FoldingManager)?.AllFoldings
					.Select(f => new { start = view.Document.GetLineByOffset(f.StartOffset).LineNumber, end = view.Document.GetLineByOffset(f.EndOffset).LineNumber }).ToArray(),
				signatures = insight?.Items.Select(item => item.Header is TextBlock header ? string.Concat(header.Inlines.OfType<Run>().Select(run => run.Text)) : null).ToArray(),
				activeParameter = insight?.SelectedItem?.Header is TextBlock active ? active.Inlines.OfType<Run>().ElementAtOrDefault(1)?.Text : null,
				selectedSignature = insight == null ? -1 : insight.Items.IndexOf(insight.SelectedItem),
			});
		}
	}
}
