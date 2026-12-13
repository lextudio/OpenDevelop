using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;
using TextMateSharp.Grammars;
using TextMateSharp.Internal.Themes.Reader;
using TextMateSharp.Themes;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// A syntax theme the user made (by importing a .vssettings, for example): a built-in base theme and the user's
	/// changes on top of it. The file keeps only those two; <see cref="CustomSyntaxThemes.Flatten"/> builds the full theme
	/// when it is used, so a newer base theme reaches the custom one too.
	/// </summary>
	public sealed class CustomSyntaxTheme
	{
		public CustomSyntaxTheme(string id, string name, string baseTheme, bool dark, JsonArray tokenColors, JsonObject colors, JsonObject semanticTokenColors = null, JsonObject overrides = null)
		{
			SemanticTokenColors = semanticTokenColors ?? new JsonObject();
			Overrides = overrides ?? new JsonObject();
			Id = id ?? throw new ArgumentNullException(nameof(id));
			Name = string.IsNullOrWhiteSpace(name) ? id : name;
			BaseTheme = baseTheme ?? string.Empty;
			Dark = dark;
			TokenColors = tokenColors ?? new JsonArray();
			Colors = colors ?? new JsonObject();
		}

		/// <summary>The file name without extension; stable across renames.</summary>
		public string Id { get; }
		public string Name { get; }
		/// <summary>A <see cref="ThemeName"/> value.</summary>
		public string BaseTheme { get; }
		/// <summary>Which Syntax Theme list it belongs to.</summary>
		public bool Dark { get; }
		/// <summary>TextMate token rules in VS Code theme format, applied after the base theme's.</summary>
		public JsonArray TokenColors { get; }
		/// <summary>Workbench colours in VS Code theme format ("editor.background" ...), applied after the base theme's.</summary>
		public JsonObject Colors { get; }
		/// <summary>Colours of Roslyn classifications ("class name" ...), for the semantic layer; empty when the source had none.</summary>
		public JsonObject SemanticTokenColors { get; }
		/// <summary>
		/// The user's own colours per display item ("Comment", "class name" ...: VSSettingsThemeImporter.TokenItems), as
		/// { foreground, fontStyle }. Applied after everything else, to the TextMate rules and to the semantic colours.
		/// </summary>
		public JsonObject Overrides { get; }

		/// <summary>The semantic colours with the overrides on top, keyed by lower-case display item as the semantic layer reads them.</summary>
		public JsonObject EffectiveSemanticTokenColors {
			get {
				var merged = (JsonObject)SemanticTokenColors.DeepClone();
				foreach (var pair in Overrides)
					merged[pair.Key.ToLowerInvariant()] = pair.Value?.DeepClone();
				return merged;
			}
		}

		/// <summary>The value CodeEditorOptions stores for it.</summary>
		public string OptionValue => CustomSyntaxThemes.OptionPrefix + Id;
	}

	/// <summary>The custom syntax themes in the configuration directory (SyntaxThemes/*.json).</summary>
	public static class CustomSyntaxThemes
	{
		/// <summary>Marks a CodeEditorOptions syntax theme value as a custom theme id.</summary>
		public const string OptionPrefix = "custom:";

		static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

		/// <summary>The resource file of each built-in theme in TextMateSharp.Grammars.</summary>
		static readonly Dictionary<ThemeName, string> BuiltInFiles = new() {
			[ThemeName.Abbys] = "abyss-color-theme.json",
			[ThemeName.Dark] = "dark_vs.json",
			[ThemeName.DarkPlus] = "dark_plus.json",
			[ThemeName.DimmedMonokai] = "dimmed-monokai-color-theme.json",
			[ThemeName.KimbieDark] = "kimbie-dark-color-theme.json",
			[ThemeName.Light] = "light_vs.json",
			[ThemeName.LightPlus] = "light_plus.json",
			[ThemeName.OneDark] = "onedark-color-theme.json",
			[ThemeName.Monokai] = "monokai-color-theme.json",
			[ThemeName.QuietLight] = "quietlight-color-theme.json",
			[ThemeName.Red] = "Red-color-theme.json",
			[ThemeName.SolarizedDark] = "solarized-dark-color-theme.json",
			[ThemeName.SolarizedLight] = "solarized-light-color-theme.json",
			[ThemeName.TomorrowNightBlue] = "tomorrow-night-blue-color-theme.json",
			[ThemeName.HighContrastLight] = "hc_light.json",
			[ThemeName.HighContrastDark] = "hc_black.json",
			[ThemeName.Dracula] = "dracula-color-theme.json",
			[ThemeName.AtomOneLight] = "atom-one-light-color-theme.json",
			[ThemeName.AtomOneDark] = "atom-one-dark-color-theme.json",
			[ThemeName.VisualStudioLight] = "visual-studio-light-theme.json",
			[ThemeName.VisualStudioDark] = "visual-studio-dark-theme.json",
		};

		/// <summary>Where the themes live; tests point it elsewhere.</summary>
		public static string Directory {
			get => directory ??= Path.Combine(SD.PropertyService.ConfigDirectory.ToString(), "SyntaxThemes");
			set => directory = value;
		}
		static string directory;

		/// <summary>Raised after a theme is saved, renamed or deleted.</summary>
		public static event EventHandler Changed;

		/// <summary>Every custom theme of one side, by name.</summary>
		public static IReadOnlyList<CustomSyntaxTheme> List(bool dark)
			=> All().Where(t => t.Dark == dark).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

		public static IReadOnlyList<CustomSyntaxTheme> All()
		{
			if (!System.IO.Directory.Exists(Directory))
				return Array.Empty<CustomSyntaxTheme>();
			var themes = new List<CustomSyntaxTheme>();
			foreach (string file in System.IO.Directory.EnumerateFiles(Directory, "*.json")) {
				var theme = TryLoadFile(file);
				if (theme != null)
					themes.Add(theme);
			}
			return themes;
		}

		/// <summary>The theme with <paramref name="id"/>; null when there is none or it cannot be read.</summary>
		public static CustomSyntaxTheme Find(string id)
		{
			string file = PathFor(id);
			return file != null && File.Exists(file) ? TryLoadFile(file) : null;
		}

		/// <summary>When the theme's file last changed; used to notice an edit.</summary>
		public static DateTime LastWriteTimeUtc(string id)
		{
			string file = PathFor(id);
			return file != null && File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
		}

		/// <summary>Saves a new theme under a new id (an import never replaces one) and returns it.</summary>
		public static CustomSyntaxTheme Create(string name, string baseTheme, bool dark, JsonArray tokenColors, JsonObject colors, JsonObject semanticTokenColors = null, JsonObject overrides = null)
		{
			System.IO.Directory.CreateDirectory(Directory);
			string stem = Slug(name);
			string id = stem;
			for (int n = 2; File.Exists(Path.Combine(Directory, id + ".json")); n++)
				id = stem + "-" + n;
			var theme = new CustomSyntaxTheme(id, name, baseTheme, dark, tokenColors, colors, semanticTokenColors, overrides);
			Write(theme);
			return theme;
		}

		/// <summary>Gives the theme another name; its id, and so the option that selects it, stay.</summary>
		public static CustomSyntaxTheme Rename(string id, string name)
		{
			var theme = Find(id) ?? throw new FileNotFoundException("No custom syntax theme " + id);
			var renamed = new CustomSyntaxTheme(theme.Id, name, theme.BaseTheme, theme.Dark, theme.TokenColors, theme.Colors, theme.SemanticTokenColors, theme.Overrides);
			Write(renamed);
			return renamed;
		}

		/// <summary>
		/// What a copy of the syntax theme in use starts from: the custom theme itself for "custom:&lt;id&gt;[@time]", otherwise
		/// an empty theme on the built-in <paramref name="baseTheme"/>.
		/// </summary>
		public static CustomSyntaxTheme CopySource(string selectionKey, string baseTheme, bool dark)
		{
			if (selectionKey != null && selectionKey.StartsWith(OptionPrefix, StringComparison.Ordinal)) {
				string id = selectionKey.Substring(OptionPrefix.Length);
				int at = id.IndexOf('@');
				if (Find(at >= 0 ? id.Substring(0, at) : id) is CustomSyntaxTheme custom)
					return custom;
			}
			return new CustomSyntaxTheme("copy", baseTheme, baseTheme, dark, new JsonArray(), new JsonObject());
		}

		/// <summary>Replaces the theme's own per-item colours (<see cref="CustomSyntaxTheme.Overrides"/>).</summary>
		public static CustomSyntaxTheme SetOverrides(string id, JsonObject overrides)
		{
			var theme = Find(id) ?? throw new FileNotFoundException("No custom syntax theme " + id);
			var updated = new CustomSyntaxTheme(theme.Id, theme.Name, theme.BaseTheme, theme.Dark, theme.TokenColors, theme.Colors, theme.SemanticTokenColors, overrides);
			Write(updated);
			return updated;
		}

		public static void Delete(string id)
		{
			string file = PathFor(id);
			if (file != null && File.Exists(file)) {
				File.Delete(file);
				Changed?.Invoke(null, EventArgs.Empty);
			}
		}

		/// <summary>
		/// The full theme: the base theme's include chain with the deepest theme first, then the base, then
		/// <paramref name="theme"/>'s own rules. TextMateSharp resolves an include only one level deep and lets the included
		/// theme win on an equal scope, so the chain is merged here and the result has no include.
		/// </summary>
		public static JsonObject Flatten(CustomSyntaxTheme theme, out ThemeName baseTheme)
		{
			if (!Enum.TryParse(theme.BaseTheme, out baseTheme) || !BuiltInFiles.ContainsKey(baseTheme)) {
				var fallback = theme.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
				LoggingService.Warn($"Custom syntax theme '{theme.Name}': unknown base theme '{theme.BaseTheme}', using {fallback}.");
				baseTheme = fallback;
			}
			var tokenColors = new JsonArray();
			var colors = new JsonObject();
			AppendChain(LoadBuiltIn(BuiltInFiles[baseTheme]), tokenColors, colors, 0);
			Append(theme.TokenColors, theme.Colors, tokenColors, colors);
			foreach (var (item, scopes) in VSSettingsThemeImporter.TokenItems)
				if (theme.Overrides[item] is JsonObject settings)
					tokenColors.Add(new JsonObject {
						["name"] = item + " (override)",
						["scope"] = new JsonArray(scopes.Select(s => (JsonNode)s).ToArray()),
						["settings"] = settings.DeepClone(),
					});
			return new JsonObject {
				["name"] = theme.Name,
				["type"] = theme.Dark ? "dark" : "light",
				["colors"] = colors,
				["tokenColors"] = tokenColors,
			};
		}

		/// <summary>The theme TextMateSharp reads, from <see cref="Flatten"/>.</summary>
		public static IRawTheme ToRawTheme(JsonObject flattened)
		{
			using var reader = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(flattened.ToJsonString())));
			return ThemeReader.ReadThemeSync(reader);
		}

		/// <summary>Whether TextMateSharp ships <paramref name="theme"/> under the file this class expects.</summary>
		internal static bool HasBuiltInFile(ThemeName theme)
			=> BuiltInFiles.TryGetValue(theme, out string file) && typeof(RegistryOptions).Assembly.GetManifestResourceInfo(ResourcePrefix + file) != null;

		const string ResourcePrefix = "TextMateSharp.Grammars.Resources.Themes.";

		static JsonObject LoadBuiltIn(string file)
		{
			using var stream = typeof(RegistryOptions).Assembly.GetManifestResourceStream(ResourcePrefix + file.TrimStart('.', '/'))
				?? throw new FileNotFoundException("TextMateSharp has no theme " + file);
			return (JsonObject)JsonNode.Parse(stream, documentOptions: ReadOptions);
		}

		static void AppendChain(JsonObject theme, JsonArray tokenColors, JsonObject colors, int depth)
		{
			if (depth < 8 && theme["include"] is JsonValue include && include.TryGetValue(out string includeFile))
				AppendChain(LoadBuiltIn(includeFile), tokenColors, colors, depth + 1);
			Append(theme["tokenColors"] as JsonArray, theme["colors"] as JsonObject, tokenColors, colors);
		}

		static void Append(JsonArray fromTokens, JsonObject fromColors, JsonArray tokenColors, JsonObject colors)
		{
			if (fromTokens != null)
				foreach (var rule in fromTokens)
					tokenColors.Add(rule?.DeepClone());
			if (fromColors != null)
				foreach (var pair in fromColors)
					colors[pair.Key] = pair.Value?.DeepClone();
		}

		// The file of a theme id; null for an id that is not a plain file name, so no caller can reach outside Directory.
		static string PathFor(string id)
			=> string.IsNullOrEmpty(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..") || id.Contains('/') || id.Contains('\\')
				? null : Path.Combine(Directory, id + ".json");

		static CustomSyntaxTheme TryLoadFile(string file)
		{
			try {
				var json = (JsonObject)JsonNode.Parse(File.ReadAllText(file), documentOptions: ReadOptions);
				return new CustomSyntaxTheme(Path.GetFileNameWithoutExtension(file),
					(string)json["name"], (string)json["base"], json["dark"]?.GetValue<bool>() ?? false,
					json["tokenColors"] as JsonArray, json["colors"] as JsonObject, json["semanticTokenColors"] as JsonObject, json["overrides"] as JsonObject);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidCastException or InvalidOperationException or FormatException) {
				LoggingService.Warn($"Ignoring the custom syntax theme '{file}': {ex.Message}");
				return null;
			}
		}

		static void Write(CustomSyntaxTheme theme)
		{
			var json = new JsonObject {
				["name"] = theme.Name,
				["base"] = theme.BaseTheme,
				["dark"] = theme.Dark,
				["colors"] = theme.Colors.DeepClone(),
				["tokenColors"] = theme.TokenColors.DeepClone(),
				["semanticTokenColors"] = theme.SemanticTokenColors.DeepClone(),
				["overrides"] = theme.Overrides.DeepClone(),
			};
			string file = Path.Combine(Directory, theme.Id + ".json");
			string temp = file + ".tmp";
			File.WriteAllText(temp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
			File.Move(temp, file, overwrite: true);
			Changed?.Invoke(null, EventArgs.Empty);
		}

		static string Slug(string name)
		{
			var builder = new StringBuilder();
			foreach (char c in (name ?? string.Empty).Trim().ToLowerInvariant())
				builder.Append(char.IsLetterOrDigit(c) && c < 128 ? c : '-');
			string slug = builder.ToString().Trim('-');
			while (slug.Contains("--"))
				slug = slug.Replace("--", "-");
			return slug.Length == 0 ? "theme" : slug.Length > 40 ? slug.Substring(0, 40).TrimEnd('-') : slug;
		}
	}
}
