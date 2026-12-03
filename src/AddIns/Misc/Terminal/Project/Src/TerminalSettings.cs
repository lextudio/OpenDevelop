using ICSharpCode.SharpDevelop;

namespace OpenDevelop.Terminal
{
	/// <summary>User settings of the terminal, stored in <c>SD.PropertyService</c>; the default shell lives in <see cref="TerminalShells"/>.</summary>
	static class TerminalSettings
	{
		const string FontSizeKey = "Terminal.FontSize";
		const string ScrollbackKey = "Terminal.ScrollbackLines";
		const string FontFamilyKey = "Terminal.FontFamily";
		const string VisualBellKey = "Terminal.VisualBell";

		/// <summary>Flash the terminal when a program rings the bell (BEL).</summary>
		public static bool VisualBell {
			get => SD.PropertyService.Get(VisualBellKey, true);
			set => SD.PropertyService.Set(VisualBellKey, value);
		}

		/// <summary>The pre-OpenMono list; a stored value equal to it is treated as unset.</summary>
		public const string LegacyFontFamily = FontService.LegacyTerminalDefault;

		/// <summary>The first choice that exists on the machine wins; the list ends with fonts every platform here has.</summary>
		public const string DefaultFontFamily = FontService.TerminalDefaultFamily;

		/// <summary>A WPF font family list (comma separated, first available wins); blank or the old default means <see cref="DefaultFontFamily"/>.</summary>
		public static string FontFamily {
			get {
				var chosen = SD.PropertyService.Get(FontFamilyKey, "");
				if (string.IsNullOrWhiteSpace(chosen) || string.Equals(chosen, LegacyFontFamily, StringComparison.OrdinalIgnoreCase))
					return DefaultFontFamily;
				return chosen;
			}
			set => SD.PropertyService.Set(FontFamilyKey, (value ?? "").Trim());
		}

		/// <summary>Raised on the UI thread after the options were saved; open views re-measure with the new font size.</summary>
		public static event Action Changed;

		public static double FontSize {
			get => Math.Clamp(SD.PropertyService.Get(FontSizeKey, DefaultFontSize), 6, 48);
			set => SD.PropertyService.Set(FontSizeKey, Math.Clamp(value, 6, 48));
		}

		/// <summary>Lines kept above the screen; applies to terminals started afterwards.</summary>
		public static int ScrollbackLines {
			get => Math.Clamp(SD.PropertyService.Get(ScrollbackKey, 10_000), 0, 1_000_000);
			set => SD.PropertyService.Set(ScrollbackKey, Math.Clamp(value, 0, 1_000_000));
		}

		public static void RaiseChanged() => Changed?.Invoke();

		public const double DefaultFontSize = 13;

		/// <summary>Zooms the terminal font by <paramref name="points"/> (0 puts it back to the default) and tells the open views.</summary>
		public static void Zoom(double points)
		{
			FontSize = points == 0 ? DefaultFontSize : FontSize + points;
			RaiseChanged();
		}
	}
}
