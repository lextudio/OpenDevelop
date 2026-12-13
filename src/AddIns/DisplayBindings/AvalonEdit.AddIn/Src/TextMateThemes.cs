// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;
using TextMateSharp.Grammars;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// The built-in TextMate colour themes a user can pick for syntax highlighting, one for each IDE
	/// appearance. A stored name that is unknown, or belongs to the other appearance, falls back to the
	/// default so a hand-edited or outdated setting can never leave an editor without colours.
	/// </summary>
	public static class TextMateThemes
	{
		public const string DefaultLight = nameof(ThemeName.LightPlus);
		public const string DefaultDark = nameof(ThemeName.DarkPlus);

		static bool IsLight(ThemeName theme) => theme.ToString().Contains("Light", StringComparison.Ordinal);

		/// <summary>Themes meant for a light editor background, by <see cref="ThemeName"/> name.</summary>
		public static IReadOnlyList<string> Light { get; } = Enum.GetValues(typeof(ThemeName)).Cast<ThemeName>().Where(IsLight).Select(t => t.ToString()).OrderBy(n => n, StringComparer.Ordinal).ToArray();

		/// <summary>Themes meant for a dark editor background, by <see cref="ThemeName"/> name.</summary>
		public static IReadOnlyList<string> Dark { get; } = Enum.GetValues(typeof(ThemeName)).Cast<ThemeName>().Where(t => !IsLight(t)).Select(t => t.ToString()).OrderBy(n => n, StringComparer.Ordinal).ToArray();

		public static ThemeName Resolve(string name, bool dark)
		{
			if (Enum.TryParse(name, out ThemeName theme) && Enum.IsDefined(typeof(ThemeName), theme) && IsLight(theme) != dark)
				return theme;
			return dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
		}

		/// <summary>The Syntax Theme list of one side: the built-in themes, then the user's custom ones.</summary>
		public static IReadOnlyList<(string Value, string Label)> Entries(bool dark)
		{
			var entries = (dark ? Dark : Light).Select(n => (n, n)).ToList();
			try {
				entries.AddRange(CustomSyntaxThemes.List(dark).Select(t => (t.OptionValue, t.Name + " (custom)")));
			} catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) {
				AddInLog.Log.Warn("Cannot list the custom syntax themes: " + ex.Message);
			}
			return entries;
		}

		/// <summary>The theme a stored option value selects for one side, built-in or custom; the side's default otherwise.</summary>
		public static SyntaxThemeSelection Select(string value, bool dark)
		{
			if (value != null && value.StartsWith(CustomSyntaxThemes.OptionPrefix, StringComparison.Ordinal)) {
				string id = value.Substring(CustomSyntaxThemes.OptionPrefix.Length);
				// The editor asks on every refresh: reuse the flattened theme until its file changes.
				string key = value + "@" + CustomSyntaxThemes.LastWriteTimeUtc(id).Ticks;
				var cached = lastCustom;
				if (cached != null && cached.Key == key && cached.Dark == dark)
					return cached;
				var custom = CustomSyntaxThemes.Find(id);
				if (custom != null && custom.Dark == dark) {
					try {
						var flattened = CustomSyntaxThemes.Flatten(custom, out ThemeName baseTheme);
						return lastCustom = new SyntaxThemeSelection(key, baseTheme, CustomSyntaxThemes.ToRawTheme(flattened), custom.EffectiveSemanticTokenColors, dark);
					} catch (Exception ex) {
						AddInLog.Log.Warn($"Cannot use the custom syntax theme '{custom.Name}': {ex.Message}");
					}
				} else {
					AddInLog.Log.Warn($"The custom syntax theme '{id}' is missing; using the default {(dark ? "dark" : "light")} theme.");
				}
				var fallback = dark ? ThemeName.DarkPlus : ThemeName.LightPlus;
				return new SyntaxThemeSelection(fallback.ToString(), fallback, null, null, dark);
			}
			var builtIn = Resolve(value, dark);
			return new SyntaxThemeSelection(builtIn.ToString(), builtIn, null, null, dark);
		}

		static SyntaxThemeSelection lastCustom;

		public static SyntaxThemeSelection Current {
			get {
				bool dark = IdeThemeService.CurrentTheme == IdeThemeService.Dark;
				var options = CodeEditorOptions.Instance;
				return Select(dark ? options.DarkSyntaxTheme : options.LightSyntaxTheme, dark);
			}
		}
	}

	/// <summary>
	/// The syntax theme in use: a built-in one, or a custom one flattened onto its base (<see cref="CustomTheme"/> set).
	/// <see cref="Key"/> changes when either changes, so cached registries are rebuilt.
	/// </summary>
	public sealed class SyntaxThemeSelection
	{
		public SyntaxThemeSelection(string key, ThemeName baseTheme, TextMateSharp.Themes.IRawTheme customTheme,
			System.Text.Json.Nodes.JsonObject semanticTokenColors = null, bool dark = false)
		{
			Key = key;
			BaseTheme = baseTheme;
			CustomTheme = customTheme;
			SemanticTokenColors = semanticTokenColors;
			Dark = dark;
		}

		/// <summary>The custom theme's Visual Studio classification colours ("class name" ...); null for a built-in theme.</summary>
		public System.Text.Json.Nodes.JsonObject SemanticTokenColors { get; }
		public bool Dark { get; }

		public string Key { get; }
		public ThemeName BaseTheme { get; }
		public TextMateSharp.Themes.IRawTheme CustomTheme { get; }
	}
}
