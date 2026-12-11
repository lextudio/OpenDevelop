using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace OpenDevelop.Terminal
{
	/// <summary>
	/// User settings of the terminal, stored through the new API's settings (their old PropertyService values are moved over
	/// once by the IDE's <c>LegacySettingMigration</c>). The values are kept here, current through setting subscriptions, so
	/// that rendering reads them at once; a change made here applies at once and is stored in the background. The default
	/// shell lives in <see cref="TerminalShells"/>.
	/// </summary>
	static class TerminalSettings
	{
		// Not contributions: Tools > Options > Terminal (TerminalOptionsProvider) is the page that shows them.
		internal static Setting<bool> VisualBellSetting { get; } = Setting.Boolean("OpenDevelop.Terminal.VisualBell", "Flash the terminal when a program rings the bell", true);
		internal static Setting<string> FontFamilySetting { get; } = Setting.String("OpenDevelop.Terminal.FontFamily", "Font family", "");
		internal static Setting<decimal> FontSizeSetting { get; } = Setting.Decimal("OpenDevelop.Terminal.FontSize", "Font size (points)", (decimal)DefaultFontSize, 6, 48);
		internal static Setting<int> ScrollbackSetting { get; } = Setting.Integer("OpenDevelop.Terminal.ScrollbackLines", "Scrollback lines", 10_000, 0, 1_000_000);
		internal static Setting<string> DefaultShellSetting { get; } = Setting.String("OpenDevelop.Terminal.DefaultShell", "Default shell", "");

		static OpenDevelopExtensibility extensibility;
		static volatile bool visualBell = true;
		static volatile string fontFamily = "";
		static double fontSize = DefaultFontSize;
		static volatile int scrollbackLines = 10_000;
		static volatile string defaultShell = "";

		/// <summary>Reads the settings and follows them for the rest of the session; called once at startup.</summary>
		public static async Task InitializeAsync(OpenDevelopExtensibility value, CancellationToken cancellationToken)
		{
			extensibility = value;
			var settings = value.Settings();
			await settings.SubscribeAsync(VisualBellSetting, cancellationToken, v => visualBell = v);
			await settings.SubscribeAsync(FontFamilySetting, cancellationToken, v => fontFamily = v ?? "");
			await settings.SubscribeAsync(FontSizeSetting, cancellationToken, v => Volatile.Write(ref fontSize, (double)v));
			await settings.SubscribeAsync(ScrollbackSetting, cancellationToken, v => scrollbackLines = v);
			await settings.SubscribeAsync(DefaultShellSetting, cancellationToken, v => defaultShell = v ?? "");
		}

		static void Store<T>(Setting<T> setting, T value)
		{
			if (extensibility != null)
				extensibility.Settings().WriteValueAsync(setting, value, CancellationToken.None).FireAndForget();
		}

		internal static string DefaultShell {
			get => defaultShell;
			set {
				defaultShell = value ?? "";
				Store(DefaultShellSetting, defaultShell);
			}
		}

		/// <summary>Flash the terminal when a program rings the bell (BEL).</summary>
		public static bool VisualBell {
			get => visualBell;
			set {
				visualBell = value;
				Store(VisualBellSetting, value);
			}
		}

		/// <summary>The pre-OpenMono list; a stored value equal to it is treated as unset.</summary>
		public const string LegacyFontFamily = FontService.LegacyTerminalDefault;

		/// <summary>The first choice that exists on the machine wins; the list ends with fonts every platform here has.</summary>
		public const string DefaultFontFamily = FontService.TerminalDefaultFamily;

		/// <summary>A WPF font family list (comma separated, first available wins); blank or the old default means <see cref="DefaultFontFamily"/>.</summary>
		public static string FontFamily {
			get {
				var chosen = fontFamily;
				if (string.IsNullOrWhiteSpace(chosen) || string.Equals(chosen, LegacyFontFamily, StringComparison.OrdinalIgnoreCase))
					return DefaultFontFamily;
				return chosen;
			}
			set {
				fontFamily = (value ?? "").Trim();
				Store(FontFamilySetting, fontFamily);
			}
		}

		/// <summary>Raised on the UI thread after the options were saved; open views re-measure with the new font size.</summary>
		public static event Action Changed;

		public static double FontSize {
			get => Math.Clamp(Volatile.Read(ref fontSize), 6, 48);
			set {
				double clamped = Math.Clamp(value, 6, 48);
				Volatile.Write(ref fontSize, clamped);
				Store(FontSizeSetting, (decimal)clamped);
			}
		}

		/// <summary>Lines kept above the screen; applies to terminals started afterwards.</summary>
		public static int ScrollbackLines {
			get => scrollbackLines;
			set {
				scrollbackLines = Math.Clamp(value, 0, 1_000_000);
				Store(ScrollbackSetting, scrollbackLines);
			}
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
