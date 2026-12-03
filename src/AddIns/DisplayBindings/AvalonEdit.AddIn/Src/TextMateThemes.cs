// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.SharpDevelop.Workbench;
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

		/// <summary>The theme for the IDE's current appearance, from the editor options.</summary>
		public static ThemeName Current {
			get {
				bool dark = IdeThemeService.CurrentTheme == IdeThemeService.Dark;
				var options = CodeEditorOptions.Instance;
				return Resolve(dark ? options.DarkSyntaxTheme : options.LightSyntaxTheme, dark);
			}
		}
	}
}
