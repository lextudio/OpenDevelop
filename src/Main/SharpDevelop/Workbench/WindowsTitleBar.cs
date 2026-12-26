using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Gives the title bars that Windows draws the colors of the IDE theme. Windows 11 takes the exact colors; Windows 10 knows
	/// only its own light and dark title bar, and its first versions not even that: they refuse the call and stay as they are.
	/// A window without an icon gets that of the main window, or it would show the one of dotnet.exe, which runs the IDE.
	/// </summary>
	static class WindowsTitleBar
	{
		const int UseImmersiveDarkMode = 20;
		const int CaptionColor = 35;
		const int TextColor = 36;
		const uint DefaultColor = 0xFFFFFFFF;

		static readonly ConditionalWeakTable<Window, object> known = new();

		/// <summary>From now on every window has them, dialogs and those of add-ins included.</summary>
		public static void Connect()
		{
			if (!OperatingSystem.IsWindows())
				return;
			// The first layout comes before the window is shown, so its title bar is never seen in other colors.
			EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => {
				if (sender is Window window && !known.TryGetValue(window, out object _) && Apply(window)) {
					known.Add(window, window.GetType());
					window.Icon ??= Application.Current.MainWindow?.Icon;
				}
			}));
			IdeThemeService.ThemeChanged += (_, _) => ApplyToAll();
			SystemParameters.StaticPropertyChanged += (_, e) => {
				if (e.PropertyName == nameof(SystemParameters.HighContrast))
					ApplyToAll();
			};
		}

		static void ApplyToAll()
		{
			foreach (Window window in Application.Current.Windows)
				Apply(window);
		}

		static bool Apply(Window window)
		{
			var handle = new WindowInteropHelper(window).Handle;
			if (handle == IntPtr.Zero)
				return false;
			// Under high contrast the colors are the user's.
			bool themed = !SystemParameters.HighContrast;
			Set(handle, UseImmersiveDarkMode, themed && IdeThemeService.CurrentTheme == IdeThemeService.Dark ? 1u : 0u);
			Set(handle, CaptionColor, themed ? ColorOf("WindowBackground") : DefaultColor);
			Set(handle, TextColor, themed ? ColorOf("Foreground") : DefaultColor);
			return true;
		}

		static uint ColorOf(string key)
			=> Application.Current.TryFindResource(key) is SolidColorBrush { Color: var color } ? (uint)(color.R | color.G << 8 | color.B << 16) : DefaultColor;

		static void Set(IntPtr window, int attribute, uint value) => DwmSetWindowAttribute(window, attribute, ref value, sizeof(uint));

		[DllImport("dwmapi.dll")]
		static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);
	}
}
