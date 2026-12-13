using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Reads the Text Editor colours of a Visual Studio .vssettings file (Tools &gt; Import and Export Settings) into a
	/// <see cref="CustomSyntaxTheme"/>: each display item becomes TextMate token rules, workbench colours, or a Roslyn
	/// classification colour (semanticTokenColors) for the semantic layer.
	/// </summary>
	public static class VSSettingsThemeImporter
	{
		/// <summary>The Fonts and Colors category of the Text Editor.</summary>
		const string TextEditorCategory = "{A27B4E24-A735-4D1D-B8E7-9716E1E3D8E0}";

		/// <summary>
		/// Display items coloured by TextMate scopes. Later rules win, so the specific items come after the general ones.
		/// Also the list of items a user can recolour (CustomSyntaxThemes overrides).
		/// </summary>
		internal static readonly (string Item, string[] Scopes)[] TokenItems = {
			("Identifier", new[] { "variable", "meta.definition.variable.name", "support.variable" }),
			("Keyword", new[] { "keyword", "storage.type", "storage.modifier", "constant.language", "variable.language" }),
			("Keyword - Control", new[] { "keyword.control" }),
			("Operator", new[] { "keyword.operator", "punctuation.accessor" }),
			("Punctuation", new[] { "punctuation" }),
			("Number", new[] { "constant.numeric" }),
			("String", new[] { "string", "punctuation.definition.string" }),
			("String - Verbatim", new[] { "string.quoted.double.verbatim", "string.quoted.verbatim" }),
			("String - Escape Character", new[] { "constant.character.escape" }),
			("Comment", new[] { "comment", "punctuation.definition.comment" }),
			("Preprocessor Keyword", new[] { "meta.preprocessor", "keyword.preprocessor", "keyword.other.preprocessor", "punctuation.separator.hash" }),
			("Excluded Code", new[] { "comment.preprocessed", "meta.preprocessor.region.name" }),
			("XML Doc Comment", new[] { "comment.block.documentation", "comment.line.triple-slash" }),
			("XML Doc Tag", new[] { "comment.block.documentation entity.name.tag", "comment.block.documentation punctuation.definition.tag", "comment.line.triple-slash entity.name.tag" }),
			("XML Doc Attribute", new[] { "comment.block.documentation entity.other.attribute-name", "comment.line.triple-slash entity.other.attribute-name" }),
			("type", new[] { "entity.name.type", "support.type", "support.class" }),
			("class name", new[] { "entity.name.type.class", "support.class" }),
			("interface name", new[] { "entity.name.type.interface" }),
			("struct name", new[] { "entity.name.type.struct" }),
			("enum name", new[] { "entity.name.type.enum" }),
			("delegate name", new[] { "entity.name.type.delegate" }),
			("type parameter name", new[] { "entity.name.type.type-parameter" }),
			("namespace name", new[] { "entity.name.type.namespace", "entity.name.namespace" }),
			("method name", new[] { "entity.name.function", "support.function" }),
			("field name", new[] { "entity.name.variable.field", "variable.other.field" }),
			("property name", new[] { "entity.name.variable.property", "variable.other.property" }),
			("event name", new[] { "entity.name.variable.event" }),
			("enum member name", new[] { "entity.name.variable.enum-member", "variable.other.enummember" }),
			("constant name", new[] { "variable.other.constant" }),
			("parameter name", new[] { "entity.name.variable.parameter", "variable.parameter" }),
			("local name", new[] { "entity.name.variable.local", "variable.other.readwrite" }),
			("label name", new[] { "entity.name.label" }),
			("XML Name", new[] { "entity.name.tag" }),
			("XML Attribute", new[] { "entity.other.attribute-name" }),
			("XML Attribute Value", new[] { "string.quoted.double.xml", "string.quoted.single.xml", "string.quoted.double.html" }),
			("XML Delimiter", new[] { "punctuation.definition.tag" }),
			("XML Comment", new[] { "comment.block.xml", "comment.block.html" }),
			("XML CData Section", new[] { "string.unquoted.cdata" }),
			("HTML Element Name", new[] { "entity.name.tag.html" }),
			("HTML Attribute Name", new[] { "entity.other.attribute-name.html" }),
			("CSS Selector", new[] { "entity.name.tag.css", "entity.other.attribute-name.class.css" }),
			("CSS Property Name", new[] { "support.type.property-name.css" }),
			("CSS Property Value", new[] { "support.constant.property-value.css" }),
		};

		/// <summary>Display items that are Roslyn classifications, kept for the semantic layer by classification name.</summary>
		static readonly string[] SemanticItems = {
			"class name", "record class name", "interface name", "struct name", "record struct name", "enum name", "delegate name",
			"type parameter name", "namespace name", "method name", "extension method name", "field name", "property name",
			"event name", "enum member name", "constant name", "parameter name", "local name", "label name", "static symbol",
			"Keyword - Control", "operator - overloaded", "string - escape character", "preprocessor text",
		};

		/// <summary>Reads <paramref name="file"/>; null with <paramref name="error"/> when it has no Text Editor colours.</summary>
		public static ImportedTheme Read(string file, out string error)
		{
			XDocument document;
			try {
				document = XDocument.Load(file);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) {
				error = ex.Message;
				return null;
			}
			return Read(document, Path.GetFileNameWithoutExtension(file), out error);
		}

		public static ImportedTheme Read(XDocument document, string name, out string error)
		{
			var category = document.Descendants("Category")
				.FirstOrDefault(c => string.Equals((string)c.Attribute("GUID"), TextEditorCategory, StringComparison.OrdinalIgnoreCase));
			var items = category?.Element("Items")?.Elements("Item")
				.Where(i => i.Attribute("Name") != null)
				.GroupBy(i => (string)i.Attribute("Name"), StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => new ItemColour(Colour(g.Last(), "Foreground"), Colour(g.Last(), "Background"),
					string.Equals((string)g.Last().Attribute("BoldFont"), "Yes", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
			if (items == null || items.Count == 0) {
				error = "The file has no Text Editor colours (Fonts and Colors > Text Editor).";
				return null;
			}
			return Build(items, name, null, out error);
		}

		/// <summary>
		/// The theme of Visual Studio display items ("Plain Text", "Comment", "class name" ...) with their colours ("#RRGGBB",
		/// null when automatic). The side is the Plain Text background's, else <paramref name="darkWithoutBackground"/>, else light.
		/// </summary>
		internal static ImportedTheme Build(IReadOnlyDictionary<string, ItemColour> items, string name, bool? darkWithoutBackground, out string error)
		{
			items.TryGetValue("Plain Text", out var plain);
			bool dark = plain.Background != null ? IsDark(plain.Background) : darkWithoutBackground ?? false;

			var colors = new JsonObject();
			Set(colors, "editor.foreground", plain.Foreground);
			Set(colors, "editor.background", plain.Background);
			if (items.TryGetValue("Selected Text", out var selected))
				Set(colors, "editor.selectionBackground", selected.Background);
			if (items.TryGetValue("Line Number", out var lineNumber)) {
				Set(colors, "editorLineNumber.foreground", lineNumber.Foreground);
				Set(colors, "editorGutter.background", lineNumber.Background);
			}
			if (items.TryGetValue("Current line (Extended)", out var currentLine))
				Set(colors, "editor.lineHighlightBorder", currentLine.Foreground);
			if (items.TryGetValue("Brace Matching (Rectangle)", out var brace))
				Set(colors, "editorBracketMatch.background", brace.Background);

			var tokenColors = new JsonArray();
			foreach (var (itemName, scopes) in TokenItems) {
				if (items.TryGetValue(itemName, out var item) && Settings(item) is JsonObject settings)
					tokenColors.Add(new JsonObject { ["name"] = itemName, ["scope"] = new JsonArray(scopes.Select(s => (JsonNode)s).ToArray()), ["settings"] = settings });
			}

			var semantic = new JsonObject();
			foreach (string itemName in SemanticItems) {
				if (items.TryGetValue(itemName, out var item) && Settings(item) is JsonObject settings)
					semantic[itemName.ToLowerInvariant()] = settings;
			}

			if (tokenColors.Count == 0 && colors.Count == 0) {
				error = "The Text Editor colours in the file are all automatic.";
				return null;
			}
			error = null;
			return new ImportedTheme(name, dark, tokenColors, colors, semantic);
		}

		/// <summary>Reads and saves it as a new custom theme of its side, based on the Visual Studio built-in theme of that side.</summary>
		public static CustomSyntaxTheme Import(string file, string name, out string error)
		{
			var imported = Read(file, out error);
			if (imported == null)
				return null;
			return CustomSyntaxThemes.Create(string.IsNullOrWhiteSpace(name) ? imported.Name : name,
				(imported.Dark ? TextMateSharp.Grammars.ThemeName.VisualStudioDark : TextMateSharp.Grammars.ThemeName.VisualStudioLight).ToString(),
				imported.Dark, imported.TokenColors, imported.Colors, imported.SemanticTokenColors);
		}

		static JsonObject Settings(ItemColour item)
		{
			var settings = new JsonObject();
			Set(settings, "foreground", item.Foreground);
			if (item.Bold)
				settings["fontStyle"] = "bold";
			return settings.Count == 0 ? null : settings;
		}

		static void Set(JsonObject target, string key, string value)
		{
			if (value != null)
				target[key] = value;
		}

		/// <summary>
		/// "#RRGGBB" of a COLORREF attribute ("0x00BBGGRR"); null when it is automatic or default (a non-zero high byte) or
		/// cannot be read.
		/// </summary>
		internal static string Colour(XElement item, string attribute)
		{
			string text = (string)item.Attribute(attribute);
			if (string.IsNullOrEmpty(text))
				return null;
			if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
				text = text.Substring(2);
			if (!uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value) || (value >> 24) != 0)
				return null;
			uint r = value & 0xFF, g = (value >> 8) & 0xFF, b = (value >> 16) & 0xFF;
			return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
		}

		internal static bool IsDark(string rgb)
		{
			int r = Convert.ToInt32(rgb.Substring(1, 2), 16), g = Convert.ToInt32(rgb.Substring(3, 2), 16), b = Convert.ToInt32(rgb.Substring(5, 2), 16);
			return 0.2126 * r + 0.7152 * g + 0.0722 * b < 128;
		}
	}

	/// <summary>The colours of one Visual Studio display item: "#RRGGBB", or null when automatic.</summary>
	internal readonly record struct ItemColour(string Foreground, string Background, bool Bold);

	/// <summary>What <see cref="VSSettingsThemeImporter.Read(string, out string)"/> found, before it is saved.</summary>
	public sealed class ImportedTheme
	{
		public ImportedTheme(string name, bool dark, JsonArray tokenColors, JsonObject colors, JsonObject semanticTokenColors)
		{
			Name = name;
			Dark = dark;
			TokenColors = tokenColors;
			Colors = colors;
			SemanticTokenColors = semanticTokenColors;
		}

		public string Name { get; }
		public bool Dark { get; }
		public JsonArray TokenColors { get; }
		public JsonObject Colors { get; }
		/// <summary>Roslyn classification name (lower case, as Visual Studio names the display item) to settings.</summary>
		public JsonObject SemanticTokenColors { get; }
	}
}
