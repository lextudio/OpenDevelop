using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Reads the editor colours of a Visual Studio colour theme (.vstheme, as the Color Theme Designer writes it:
	/// Themes/Theme/Category/Color with Foreground and Background of Type CT_RAW and Source AARRGGBB). The display items
	/// are the ones a .vssettings carries, so the mapping is <see cref="VSSettingsThemeImporter.Build"/>'s. A .vstheme
	/// has no weight, so nothing is bold.
	/// </summary>
	public static class VSThemeImporter
	{
		// Theme ids a .vstheme names as its FallbackId (or its own GUID): Visual Studio's built-in Dark, and Light and Blue
		// (whose editors are light). Only used when the theme has no Plain Text background.
		static readonly string[] DarkThemeIds = { "{1ded0138-47ce-435e-84ef-9ec1f439b749}" };
		static readonly string[] LightThemeIds = { "{de3dbbcd-f642-433c-8353-8f1df4370aba}", "{a4d6a176-b948-4b29-8c66-53c97a1ed7d0}" };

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

		public static ImportedTheme Read(XDocument document, string fileName, out string error)
		{
			var theme = document.Descendants("Theme").FirstOrDefault();
			if (theme == null) {
				error = "The file has no Theme element: it is not a .vstheme.";
				return null;
			}
			// Editor colours live in the "Text Editor ..." categories; other categories colour the IDE itself and may
			// reuse a name such as "Plain Text", so they are read only when no editor category exists.
			var categories = theme.Elements("Category").ToList();
			var editor = categories.Where(c => ((string)c.Attribute("Name"))?.StartsWith("Text Editor", StringComparison.OrdinalIgnoreCase) == true).ToList();
			var items = new Dictionary<string, ItemColour>(StringComparer.OrdinalIgnoreCase);
			foreach (var color in (editor.Count > 0 ? editor : categories).Elements("Color")) {
				string name = (string)color.Attribute("Name");
				if (string.IsNullOrEmpty(name))
					continue;
				var foreground = Colour(color.Element("Foreground"));
				var background = Colour(color.Element("Background"));
				if (foreground == null && background == null)
					continue;
				items.TryGetValue(name, out var earlier);
				items[name] = new ItemColour(foreground ?? earlier.Foreground, background ?? earlier.Background, false);
			}
			if (items.Count == 0) {
				error = "The theme has no editor colours.";
				return null;
			}

			string themeName = (string)theme.Attribute("Name");
			return VSSettingsThemeImporter.Build(items, string.IsNullOrWhiteSpace(themeName) ? fileName : themeName, Side(theme), out error);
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

		static bool? Side(XElement theme)
		{
			foreach (string id in new[] { (string)theme.Attribute("FallbackId"), (string)theme.Attribute("GUID") }) {
				if (id == null)
					continue;
				if (DarkThemeIds.Contains(id, StringComparer.OrdinalIgnoreCase))
					return true;
				if (LightThemeIds.Contains(id, StringComparer.OrdinalIgnoreCase))
					return false;
			}
			return null;
		}

		/// <summary>"#RRGGBB" of a CT_RAW colour (Source "AARRGGBB"); null for any other type or a fully transparent one.</summary>
		internal static string Colour(XElement element)
		{
			if (element == null || !string.Equals((string)element.Attribute("Type"), "CT_RAW", StringComparison.OrdinalIgnoreCase))
				return null;
			string source = (string)element.Attribute("Source");
			if (source == null || source.Length != 8 || !uint.TryParse(source, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
				return null;
			if ((value >> 24) == 0)
				return null;
			return "#" + source.Substring(2).ToUpperInvariant();
		}
	}
}
