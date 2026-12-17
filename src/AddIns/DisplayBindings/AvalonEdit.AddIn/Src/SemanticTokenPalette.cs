using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows.Media;
using OpenDevelop.Extensibility;
using TextMateSharp.Themes;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The colour of each semantic token type under one syntax theme. In order: the custom theme's Visual Studio
	/// classification colour ("class name" ...), then the theme's TextMate rule for the token's scopes, then the fixed
	/// light or dark table of <see cref="LanguageServiceSemanticColorizer"/>.
	/// </summary>
	sealed class SemanticTokenPalette
	{
		/// <summary>Token type to the Visual Studio display items (first found wins) and the TextMate scopes (first matched wins).</summary>
		internal static readonly Dictionary<string, (string[] Items, string[] Scopes)> Map = new(StringComparer.Ordinal) {
			["namespace"] = (new[] { "namespace name" }, new[] { "entity.name.type.namespace", "entity.name.namespace" }),
			["module"] = (new[] { "module name", "class name" }, new[] { "entity.name.type.module", "entity.name.type.class", "entity.name.type" }),
			["class"] = (new[] { "class name" }, new[] { "entity.name.type.class", "entity.name.type" }),
			["interface"] = (new[] { "interface name" }, new[] { "entity.name.type.interface", "entity.name.type" }),
			["delegate"] = (new[] { "delegate name" }, new[] { "entity.name.type.delegate", "entity.name.type" }),
			["struct"] = (new[] { "struct name" }, new[] { "entity.name.type.struct", "entity.name.type" }),
			["enum"] = (new[] { "enum name" }, new[] { "entity.name.type.enum", "entity.name.type" }),
			["type"] = (new[] { "class name" }, new[] { "entity.name.type" }),
			["typeParameter"] = (new[] { "type parameter name" }, new[] { "entity.name.type.type-parameter", "entity.name.type.parameter", "entity.name.type" }),
			["method"] = (new[] { "method name" }, new[] { "entity.name.function.member", "entity.name.function" }),
			["function"] = (new[] { "method name" }, new[] { "entity.name.function" }),
			["extensionMethod"] = (new[] { "extension method name", "method name" }, new[] { "entity.name.function.member", "entity.name.function" }),
			["property"] = (new[] { "property name" }, new[] { "variable.other.property" }),
			["field"] = (new[] { "field name" }, new[] { "variable.other.field", "variable.other.property" }),
			["event"] = (new[] { "event name" }, new[] { "variable.other.event", "variable.other.property" }),
			["enumMember"] = (new[] { "enum member name" }, new[] { "variable.other.enummember", "variable.other.constant" }),
			["constant"] = (new[] { "constant name" }, new[] { "variable.other.constant" }),
			["parameter"] = (new[] { "parameter name" }, new[] { "variable.parameter" }),
			["variable"] = (new[] { "local name" }, new[] { "variable.other.readwrite", "variable" }),
			["excludedCode"] = (new[] { "excluded code" }, new[] { ExcludedCodeScope }),
			["label"] = (new[] { "label name" }, new[] { "entity.name.label" }),
		};

		const string ExcludedCodeScope = "comment.preprocessed";

		static readonly ConcurrentDictionary<string, SemanticTokenPalette> palettes = new(StringComparer.Ordinal);

		readonly SyntaxThemeSelection selection;
		readonly JsonObject customColours;
		readonly Theme textMateTheme;
		readonly Dictionary<string, SemanticTokenStyle> styles = new(StringComparer.Ordinal);

		SemanticTokenPalette(SyntaxThemeSelection selection, JsonObject customColours, Theme textMateTheme)
		{
			this.selection = selection;
			this.customColours = customColours;
			this.textMateTheme = textMateTheme;
		}

		/// <summary>The palette of the syntax theme in use; one per theme version, built once.</summary>
		public static SemanticTokenPalette Current => For(TextMateThemes.Current);

		public static SemanticTokenPalette For(SyntaxThemeSelection selection)
			=> palettes.GetOrAdd(selection.Key, _ => {
				// Only the newest version of a custom theme stays (the key carries its file time).
				int at = selection.Key.IndexOf('@');
				if (at > 0)
					foreach (string stale in palettes.Keys.Where(k => k != selection.Key && k.StartsWith(selection.Key.Substring(0, at + 1), StringComparison.Ordinal)))
						palettes.TryRemove(stale, out SemanticTokenPalette _);
				Theme theme = null;
				try {
					theme = TextMateGrammarService.GetTheme(selection);
				} catch (Exception ex) {
					AddInLog.Log.Warn("Cannot read the syntax theme for semantic colours: " + ex.Message);
				}
				return new SemanticTokenPalette(selection, selection.SemanticTokenColors, theme);
			});

		/// <summary>The style of <paramref name="type"/>; null when nothing colours it.</summary>
		public SemanticTokenStyle Get(string type, bool dark)
		{
			lock (styles) {
				if (!styles.TryGetValue(type, out var style))
					styles[type] = style = Resolve(type, dark);
				return style;
			}
		}

		SemanticTokenStyle Resolve(string type, bool dark)
		{
			if (Map.TryGetValue(type, out var mapping)) {
				if (customColours != null)
					foreach (string item in mapping.Items)
						if (customColours[item] is JsonObject settings && FromSettings(settings) is { } custom)
							return custom;
				if (textMateTheme != null)
					foreach (string scope in mapping.Scopes)
						if (FromTextMate(scope) is { } themed)
							return themed;
			}
			var fallback = LanguageServiceSemanticColorizer.DefaultBrush(type, dark);
			return fallback == null ? null : new SemanticTokenStyle(fallback, false);
		}

		static SemanticTokenStyle FromSettings(JsonObject settings)
		{
			var brush = ParseBrush((string)settings["foreground"]);
			if (brush == null)
				return null;
			return new SemanticTokenStyle(brush, ((string)settings["fontStyle"])?.Contains("bold", StringComparison.OrdinalIgnoreCase) == true);
		}

		SemanticTokenStyle FromTextMate(string scope)
		{
			var rule = MatchRule(textMateTheme, scope);
			if (rule == null)
				return null;
			var brush = ParseBrush(textMateTheme.GetColor(rule.foreground));
			if (brush == null)
				return null;
			bool bold = (int)rule.fontStyle > 0 && rule.fontStyle.HasFlag(FontStyle.Bold);
			return new SemanticTokenStyle(brush, bold);
		}

		/// <summary>The most specific rule with a foreground; a rule that matches only a parent scope still counts, as in VS Code.</summary>
		internal static ThemeTrieElementRule MatchRule(Theme theme, string scope)
		{
			var rule = Match(scope);
			// Code that is off must not look like a comment: only a rule of its own counts, else it is gray.
			return rule != null && scope == ExcludedCodeScope && rule.foreground == Match("comment")?.foreground ? null : rule;

			ThemeTrieElementRule Match(string name) => theme.Match(new List<string> { name }).LastOrDefault(r => r.foreground > 0);
		}

		internal static Brush ParseBrush(string colour)
		{
			if (string.IsNullOrEmpty(colour) || colour[0] != '#' || (colour.Length != 7 && colour.Length != 9))
				return null;
			if (!uint.TryParse(colour.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
				return null;
			byte a = colour.Length == 9 ? (byte)(value & 0xFF) : (byte)0xFF;
			if (colour.Length == 9)
				value >>= 8;
			var brush = new SolidColorBrush(Color.FromArgb(a, (byte)(value >> 16), (byte)(value >> 8), (byte)value));
			brush.Freeze();
			return brush;
		}

		public override string ToString() => selection.Key;
	}

	sealed record SemanticTokenStyle(Brush Brush, bool Bold);
}
