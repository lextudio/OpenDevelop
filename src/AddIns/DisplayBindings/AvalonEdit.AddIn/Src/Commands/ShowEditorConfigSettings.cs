using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.EditorConfigResolver;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.AvalonEdit.AddIn.Commands
{
	/// <summary>
	/// EditorConfig: Show Effective Settings. Read-only: resolves the active document's .editorconfig again and
	/// explains which values apply, which are left to language services, and where each came from.
	/// </summary>
	[Contribution]
	public sealed class ShowEditorConfigSettings : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.EditMenu.FormatMenu.ShowEditorConfigSettings}") {
			Placements = [CommandPlacement.KnownPlacements.EditFormatMenu],
			Order = 30,
			EnabledWhen = AvalonEditExtension.EditorActive,
			InsertBefore = AvalonEditExtension.FormatTail,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string fileName = await context.GetActiveDocumentPathAsync(cancellationToken);
			string report = EditorConfigReport.Format(new EditorConfigResolver().Resolve(fileName));
			await Extensibility.Shell().ShowPromptAsync(report, PromptOptions.InformationConfirm with { Title = StringParser.Parse("${res:XML.MainMenu.EditMenu.FormatMenu.ShowEditorConfigSettings}") }, cancellationToken);
		}
	}

	/// <summary>
	/// EditorConfig: Reload. Reads the active document's .editorconfig files again (they are resolved when the file is opened,
	/// never watched) and applies indentation and save rules. It does not touch the text or save anything.
	/// </summary>
	[Contribution]
	public sealed class ReloadEditorConfig : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.EditMenu.FormatMenu.ReloadEditorConfig}") {
			Placements = [CommandPlacement.KnownPlacements.EditFormatMenu],
			Order = 40,
			EnabledWhen = AvalonEditExtension.EditorActive,
			InsertBefore = AvalonEditExtension.FormatTail,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AvalonEditExtension.OnMainThread(Run);

		void Run()
		{
			var codeEditor = SD.Workbench.ActiveViewContent?.GetService<CodeEditor>();
			if (codeEditor != null && codeEditor.ReloadEditorConfiguration())
				SD.StatusBar.SetMessage(StringParser.Format("${res:EditorConfig.Reloaded}", codeEditor.FileName));
			else
				SD.StatusBar.SetMessage(StringParser.Parse("${res:EditorConfig.NoSavedFile}"));
		}
	}

	/// <summary>DevFlow access to the same report.</summary>
	[LeXtudio.DevFlow.Agent.Core.DevFlowUIThread]
	public static class EditorConfigDevFlowActions
	{
		/// <param name="path">An open document's path.</param>
		[Microsoft.Maui.DevFlow.Agent.Core.DevFlowAction("od.editorconfig.reload", Description = "Reload the .editorconfig of an open document (the EditorConfig: Reload command) and report the indentation its editor now uses")]
		public static string Reload(string path)
		{
			var viewContent = SD.FileService.GetOpenFile(FileName.Create(path));
			var codeEditor = viewContent?.GetService<CodeEditor>();
			if (codeEditor == null)
				return System.Text.Json.JsonSerializer.Serialize(new { success = false, error = "No code editor for " + path });
			if (!codeEditor.ReloadEditorConfiguration())
				return System.Text.Json.JsonSerializer.Serialize(new { success = false, error = "The document has no file name: " + path });
			var options = codeEditor.PrimaryTextEditor.TextArea.Options;
			return System.Text.Json.JsonSerializer.Serialize(new {
				success = true,
				convertTabsToSpaces = options.ConvertTabsToSpaces,
				indentationSize = options.IndentationSize,
				sameObjectAsIde = ReferenceEquals(options, ICSharpCode.AvalonEdit.AddIn.Options.CodeEditorOptions.Instance),
			});
		}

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
