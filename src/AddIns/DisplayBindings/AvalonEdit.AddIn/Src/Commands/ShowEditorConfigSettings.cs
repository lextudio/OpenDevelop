using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.EditorConfigResolver;

namespace ICSharpCode.AvalonEdit.AddIn.Commands
{
	/// <summary>
	/// EditorConfig: Show Effective Settings. Read-only: resolves the active document's .editorconfig again and
	/// explains which values apply, which are left to language services, and where each came from.
	/// </summary>
	public class ShowEditorConfigSettings : AbstractMenuCommand
	{
		public override void Run()
		{
			var fileName = SD.Workbench.ActiveViewContent?.PrimaryFileName;
			string report = EditorConfigReport.Format(new EditorConfigResolver().Resolve(fileName?.ToString()));
			SD.MessageService.ShowMessage(report, "EditorConfig: Effective Settings");
		}
	}

	/// <summary>DevFlow access to the same report.</summary>
	[LeXtudio.DevFlow.Agent.Core.DevFlowUIThread]
	public static class EditorConfigDevFlowActions
	{
		/// <param name="path">A document path; empty means the active document.</param>
		[Microsoft.Maui.DevFlow.Agent.Core.DevFlowAction("od.editorconfig.effective-settings", Description = "Resolve .editorconfig for a document path (default: the active document) and report the effective values, ignored keys, diagnostics and sources")]
		public static string EffectiveSettings(string path)
		{
			if (string.IsNullOrEmpty(path))
				path = SD.Workbench.ActiveViewContent?.PrimaryFileName?.ToString();
			var c = new EditorConfigResolver().Resolve(path);
			return System.Text.Json.JsonSerializer.Serialize(new {
				document = c.DocumentPath,
				properties = c.RawProperties,
				sources = c.Sources,
				diagnostics = c.Diagnostics,
				indentStyle = c.IndentStyle?.ToString(),
				indentSize = c.IndentSize,
				tabWidth = c.TabWidth,
				endOfLine = c.EndOfLine?.ToString(),
				charset = c.Charset,
				insertFinalNewline = c.InsertFinalNewline,
				trimTrailingWhitespace = c.TrimTrailingWhitespace,
			}, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
		}
	}
}
