using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Reads a VS Code colour theme (.json: "tokenColors", "colors", "semanticTokenColors", "include") into a
	/// <see cref="CustomSyntaxTheme"/>. Includes are flattened here, the included theme first, as CustomSyntaxThemes does
	/// for the base chain. A theme inside a .vsix is not read: extract its .json first.
	/// </summary>
	public static class VSCodeThemeImporter
	{
		static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

		/// <summary>
		/// VS Code semantic token type to the Visual Studio display item the semantic layer looks up
		/// (SemanticTokenPalette.Map); C# and VB types only.
		/// </summary>
		static readonly Dictionary<string, string> SemanticItems = new(StringComparer.Ordinal) {
			["namespace"] = "namespace name",
			["class"] = "class name",
			["interface"] = "interface name",
			["struct"] = "struct name",
			["enum"] = "enum name",
			["delegate"] = "delegate name",
			["typeParameter"] = "type parameter name",
			["method"] = "method name",
			["function"] = "method name",
			["extensionMethod"] = "extension method name",
			["property"] = "property name",
			["field"] = "field name",
			["event"] = "event name",
			["enumMember"] = "enum member name",
			["constant"] = "constant name",
			["parameter"] = "parameter name",
			["variable"] = "local name",
			["label"] = "label name",
		};

		public static ImportedTheme Read(string file, out string error)
		{
			try {
				var tokenColors = new JsonArray();
				var colors = new JsonObject();
				var semantic = new JsonObject();
				var root = Load(file);
				string type = null;
				Append(root, file, tokenColors, colors, semantic, ref type, 0);
				if (tokenColors.Count == 0 && colors.Count == 0) {
					error = "The file has no tokenColors or colors: it is not a VS Code colour theme.";
					return null;
				}
				bool dark = type switch {
					"dark" or "hc" or "hcDark" or "vs-dark" or "hc-black" => true,
					"light" or "hcLight" or "vs" or "hc-light" => false,
					_ => IsDark((string)colors["editor.background"]),
				};
				string name = (string)root["name"] ?? (string)root["label"];
				error = null;
				return new ImportedTheme(string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(file) : name, dark, tokenColors, colors, semantic);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or InvalidCastException or FormatException) {
				error = ex.Message;
				return null;
			}
		}

		/// <summary>Reads and saves it as a new custom theme of its side, on top of Dark+ or Light+.</summary>
		public static CustomSyntaxTheme Import(string file, string name, out string error)
		{
			var imported = Read(file, out error);
			if (imported == null)
				return null;
			return CustomSyntaxThemes.Create(string.IsNullOrWhiteSpace(name) ? imported.Name : name,
				(imported.Dark ? TextMateSharp.Grammars.ThemeName.DarkPlus : TextMateSharp.Grammars.ThemeName.LightPlus).ToString(),
				imported.Dark, imported.TokenColors, imported.Colors, imported.SemanticTokenColors);
		}

		static JsonObject Load(string file)
			=> JsonNode.Parse(File.ReadAllText(file), documentOptions: ReadOptions) as JsonObject
				?? throw new FormatException(Path.GetFileName(file) + " is not a JSON object.");

		static void Append(JsonObject theme, string file, JsonArray tokenColors, JsonObject colors, JsonObject semantic, ref string type, int depth)
		{
			if (depth > 8)
				throw new FormatException("The theme includes itself or nests too deeply.");
			string directory = Path.GetDirectoryName(Path.GetFullPath(file));
			if (theme["include"] is JsonValue include && include.TryGetValue(out string includeFile)) {
				string path = Path.GetFullPath(Path.Combine(directory, includeFile));
				Append(Load(path), path, tokenColors, colors, semantic, ref type, depth + 1);
			}
			// The theme's own "type" wins over an included one's.
			if (theme["type"] is JsonValue typeValue && typeValue.TryGetValue(out string ownType))
				type = ownType;
			if (theme["colors"] is JsonObject ownColors)
				foreach (var pair in ownColors)
					colors[pair.Key] = pair.Value?.DeepClone();
			switch (theme["tokenColors"]) {
				case JsonArray rules:
					foreach (var rule in rules)
						tokenColors.Add(rule?.DeepClone());
					break;
				case JsonValue path when path.TryGetValue(out string rulesFile):
					// tokenColors may name a file of rules; only a JSON one is read (a .tmTheme plist is not).
					string rulesPath = Path.GetFullPath(Path.Combine(directory, rulesFile));
					if (!rulesPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
						throw new FormatException("tokenColors names " + rulesFile + ", which is not a JSON file.");
					var node = JsonNode.Parse(File.ReadAllText(rulesPath), documentOptions: ReadOptions);
					foreach (var rule in (node as JsonArray) ?? (node?["tokenColors"] as JsonArray) ?? new JsonArray())
						tokenColors.Add(rule?.DeepClone());
					break;
			}
			if (theme["semanticTokenColors"] is JsonObject semanticColors)
				foreach (var pair in semanticColors)
					if (SemanticItem(pair.Key) is string item && Settings(pair.Value) is JsonObject settings)
						semantic[item] = settings;
		}

		/// <summary>
		/// The display item of a selector: a bare type ("class") or one for C#/VB ("class:csharp"); a selector with
		/// modifiers ("variable.readonly") or another language gives null, because the semantic layer has neither.
		/// </summary>
		static string SemanticItem(string selector)
		{
			string type = selector;
			int colon = selector.IndexOf(':');
			if (colon >= 0) {
				string language = selector.Substring(colon + 1);
				if (language != "csharp" && language != "vb")
					return null;
				type = selector.Substring(0, colon);
			}
			if (type.Contains('.') || type == "*")
				return null;
			return SemanticItems.TryGetValue(type, out string item) ? item : null;
		}

		/// <summary>A semanticTokenColors value ("#rrggbb" or { foreground, bold, fontStyle }) as token rule settings.</summary>
		static JsonObject Settings(JsonNode value)
		{
			var settings = new JsonObject();
			if (value is JsonValue colour && colour.TryGetValue(out string text)) {
				settings["foreground"] = text;
			} else if (value is JsonObject style) {
				if ((string)style["foreground"] is string foreground)
					settings["foreground"] = foreground;
				bool bold = style["bold"] is JsonValue b && b.TryGetValue(out bool isBold) && isBold
					|| ((string)style["fontStyle"])?.Contains("bold", StringComparison.OrdinalIgnoreCase) == true;
				if (bold)
					settings["fontStyle"] = "bold";
			}
			return settings.Count == 0 ? null : settings;
		}

		static bool IsDark(string colour)
		{
			if (string.IsNullOrEmpty(colour) || colour[0] != '#' || colour.Length < 7)
				return false;
			int r = Convert.ToInt32(colour.Substring(1, 2), 16), g = Convert.ToInt32(colour.Substring(3, 2), 16), b = Convert.ToInt32(colour.Substring(5, 2), 16);
			return 0.2126 * r + 0.7152 * g + 0.0722 * b < 128;
		}
	}

	/// <summary>Imports a syntax theme file by its kind: a .vssettings, a .vstheme, or a VS Code theme .json.</summary>
	public static class SyntaxThemeImport
	{
		public const string FileFilter = "Syntax themes (*.vssettings;*.vstheme;*.json)|*.vssettings;*.vstheme;*.json|Visual Studio settings (*.vssettings)|*.vssettings|Visual Studio themes (*.vstheme)|*.vstheme|VS Code colour themes (*.json)|*.json|All files (*.*)|*.*";

		public static CustomSyntaxTheme Import(string file, string name, out string error)
		{
			string extension = Path.GetExtension(file);
			if (extension.Equals(".vsix", StringComparison.OrdinalIgnoreCase)) {
				error = "A .vsix is not read yet: extract the theme .json from its extension/themes folder and import that.";
				return null;
			}
			if (extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
				return VSCodeThemeImporter.Import(file, name, out error);
			if (extension.Equals(".vstheme", StringComparison.OrdinalIgnoreCase))
				return VSThemeImporter.Import(file, name, out error);
			return VSSettingsThemeImporter.Import(file, name, out error);
		}

		/// <summary>The name a file would be imported under: the theme's own name, or the file name.</summary>
		public static string DefaultName(string file)
		{
			if (Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
				return VSCodeThemeImporter.Read(file, out _)?.Name ?? Path.GetFileNameWithoutExtension(file);
			if (Path.GetExtension(file).Equals(".vstheme", StringComparison.OrdinalIgnoreCase))
				return VSThemeImporter.Read(file, out _)?.Name ?? Path.GetFileNameWithoutExtension(file);
			return Path.GetFileNameWithoutExtension(file);
		}
	}
}
