using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>The od.syntax-theme.* actions: custom syntax themes (CustomSyntaxThemes) and the colour the editor draws.</summary>
	public static class SyntaxThemeDevFlowActions
	{
		[DevFlowAction("od.syntax-theme.list", Description = "List the custom syntax themes (id, name, side, option value) and the light and dark Syntax Theme options")]
		public static Task<string> List() => SD.MainThread.InvokeAsync(() => JsonSerializer.Serialize(new {
			success = true,
			light = CodeEditorOptions.Instance.LightSyntaxTheme,
			dark = CodeEditorOptions.Instance.DarkSyntaxTheme,
			themes = CustomSyntaxThemes.All().Select(t => new { id = t.Id, name = t.Name, dark = t.Dark, baseTheme = t.BaseTheme, value = t.OptionValue }),
		}));

		[DevFlowAction("od.syntax-theme.import", Description = "Import a .vssettings file, a .vstheme or a VS Code colour theme .json as a new custom syntax theme named name (empty: the theme's or the file's name); select=true also makes it the Syntax Theme of its side")]
		public static Task<string> Import(string path, string name = "", bool select = false) => SD.MainThread.InvokeAsync(() => {
			var theme = SyntaxThemeImport.Import(path, name, out string error);
			if (theme == null)
				return JsonSerializer.Serialize(new { success = false, error });
			if (select)
				Select(theme);
			return JsonSerializer.Serialize(new { success = true, id = theme.Id, name = theme.Name, dark = theme.Dark, value = theme.OptionValue, rules = theme.TokenColors.Count, colors = theme.Colors.Count, semantic = theme.SemanticTokenColors.Count });
		});

		[DevFlowAction("od.syntax-theme.copy-current", Description = "Save the syntax theme in use (built-in or custom) as a new custom theme named name, as the Copy current button does; select=true selects it")]
		public static Task<string> CopyCurrent(string name, bool select = false) => SD.MainThread.InvokeAsync(() => {
			var selection = TextMateThemes.Current;
			var source = CustomSyntaxThemes.CopySource(selection.Key, selection.BaseTheme.ToString(), selection.Dark);
			var theme = CustomSyntaxThemes.Create(name, source.BaseTheme, source.Dark, source.TokenColors, source.Colors, source.SemanticTokenColors, source.Overrides);
			if (select)
				Select(theme);
			return JsonSerializer.Serialize(new { success = true, id = theme.Id, name = theme.Name, dark = theme.Dark, baseTheme = theme.BaseTheme, value = theme.OptionValue });
		});

		[DevFlowAction("od.syntax-theme.set-colour", Description = "Give display item (Comment, Keyword, class name ...) of custom theme id its own colour (#RRGGBB; empty: the theme's) and weight, as the Edit colours dialog saves it")]
		public static Task<string> SetColour(string id, string item, string foreground = "", bool bold = false) => SD.MainThread.InvokeAsync(() => {
			var theme = CustomSyntaxThemes.Find(id);
			if (theme == null)
				return JsonSerializer.Serialize(new { success = false, error = "No custom syntax theme " + id });
			if (!VSSettingsThemeImporter.TokenItems.Any(t => t.Item == item))
				return JsonSerializer.Serialize(new { success = false, error = "Unknown item " + item + "; one of: " + string.Join(", ", VSSettingsThemeImporter.TokenItems.Select(t => t.Item)) });
			if (!string.IsNullOrWhiteSpace(foreground) && SemanticTokenPalette.ParseBrush(foreground.Trim()) == null)
				return JsonSerializer.Serialize(new { success = false, error = foreground + " is not #RRGGBB" });
			var overrides = (System.Text.Json.Nodes.JsonObject)theme.Overrides.DeepClone();
			var settings = SyntaxThemeColoursDialog.OverrideSettings(foreground, bold);
			if (settings == null)
				overrides.Remove(item);
			else
				overrides[item] = settings;
			theme = CustomSyntaxThemes.SetOverrides(id, overrides);
			return JsonSerializer.Serialize(new { success = true, overrides = theme.Overrides.ToJsonString() });
		});

		[DevFlowAction("od.syntax-theme.rename", Description = "Rename the custom syntax theme id")]
		public static Task<string> Rename(string id, string name) => SD.MainThread.InvokeAsync(() => {
			if (CustomSyntaxThemes.Find(id) == null)
				return JsonSerializer.Serialize(new { success = false, error = "No custom syntax theme " + id });
			var theme = CustomSyntaxThemes.Rename(id, name);
			return JsonSerializer.Serialize(new { success = true, id = theme.Id, name = theme.Name });
		});

		[DevFlowAction("od.syntax-theme.delete", Description = "Delete the custom syntax theme id")]
		public static Task<string> Delete(string id) => SD.MainThread.InvokeAsync(() => {
			bool existed = CustomSyntaxThemes.Find(id) != null;
			CustomSyntaxThemes.Delete(id);
			if (existed)
				CodeEditorOptions.Instance.ForgetSyntaxTheme(CustomSyntaxThemes.OptionPrefix + id);
			return JsonSerializer.Serialize(new { success = existed, deleted = existed });
		});

		[DevFlowAction("od.syntax-theme.select", Description = "Set the light (dark=false) or dark Syntax Theme option to value: a built-in theme name or custom:<id>")]
		public static Task<string> SelectValue(bool dark, string value) => SD.MainThread.InvokeAsync(() => {
			if (dark)
				CodeEditorOptions.Instance.DarkSyntaxTheme = value;
			else
				CodeEditorOptions.Instance.LightSyntaxTheme = value;
			return JsonSerializer.Serialize(new { success = true, selection = TextMateThemes.Current.Key });
		});

		[DevFlowAction("od.syntax-theme.color-at", Description = "Report the foreground colour and weight the active editor draws at offset, and the syntax theme in use")]
		public static Task<string> ColorAt(int offset) => SD.MainThread.InvokeAsync(() => {
			var editor = SD.Workbench.ActiveViewContent?.GetService(typeof(ITextEditor)) as ITextEditor;
			var textView = (editor as AvalonEditTextEditorAdapter)?.TextEditor?.TextArea?.TextView;
			if (textView == null)
				return JsonSerializer.Serialize(new { success = false, error = "No active AvalonEdit text editor." });
			var document = textView.Document;
			if (offset < 0 || offset >= document.TextLength)
				return JsonSerializer.Serialize(new { success = false, error = "offset is outside the document." });
			var line = document.GetLineByOffset(offset);
			textView.EnsureVisualLines();
			var visualLine = textView.GetOrConstructVisualLine(line);
			int column = offset - line.Offset;
			var element = visualLine.Elements.FirstOrDefault(e => e.RelativeTextOffset <= column && column < e.RelativeTextOffset + e.DocumentLength);
			var brush = element?.TextRunProperties.ForegroundBrush as SolidColorBrush;
			return JsonSerializer.Serialize(new {
				success = brush != null,
				text = document.GetText(offset, 1),
				foreground = brush == null ? null : $"#{brush.Color.R:X2}{brush.Color.G:X2}{brush.Color.B:X2}",
				weight = element?.TextRunProperties.Typeface.Weight.ToString(),
				selection = TextMateThemes.Current.Key,
			});
		});

		static void Select(CustomSyntaxTheme theme)
		{
			if (theme.Dark)
				CodeEditorOptions.Instance.DarkSyntaxTheme = theme.OptionValue;
			else
				CodeEditorOptions.Instance.LightSyntaxTheme = theme.OptionValue;
		}
	}
}
