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
	/// The empty window that Windows shows until WPF has drawn the first picture gets the background of the window; it was white.
	/// A window without an icon gets that of the main window, or it would show the one of dotnet.exe, which runs the IDE.
	/// </summary>
	static class WindowsTitleBar
	{
		const int UseImmersiveDarkMode = 20;
		const int CaptionColor = 35;
		const int TextColor = 36;
		const uint DefaultColor = 0xFFFFFFFF;
		const int EraseBackground = 0x14; // WM_ERASEBKGND
		const int WindowPosChanged = 0x47; // WM_WINDOWPOSCHANGED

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
					FillUntilFirstPicture(window);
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

		static void FillUntilFirstPicture(Window window)
		{
			if (HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) is not { } source)
				return;
			source.AddHook(Fill);
			window.ContentRendered += Stop;

			void Stop(object sender, EventArgs e)
			{
				window.ContentRendered -= Stop;
				source.RemoveHook(Fill);
			}

			IntPtr Fill(IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
			{
				if (message == EraseBackground && FillClient(handle, wParam, window.Background)) {
					handled = true;
					return 1;
				}
				// Windows asks for the background only some time after it has shown the window.
				if (message == WindowPosChanged && IsWindowVisible(handle)) {
					var dc = GetDC(handle);
					FillClient(handle, dc, window.Background);
					ReleaseDC(handle, dc);
				}
				return IntPtr.Zero;
			}
		}

		static bool FillClient(IntPtr window, IntPtr dc, Brush background)
		{
			if (ColorOf(background) is not (var color and not DefaultColor) || !GetClientRect(window, out var client))
				return false;
			var brush = CreateSolidBrush(color);
			FillRect(dc, ref client, brush);
			DeleteObject(brush);
			return true;
		}

		static uint ColorOf(string key) => ColorOf(Application.Current.TryFindResource(key));

		static uint ColorOf(object brush)
			=> brush is SolidColorBrush { Color: { A: 255 } color } ? (uint)(color.R | color.G << 8 | color.B << 16) : DefaultColor;

		static void Set(IntPtr window, int attribute, uint value) => DwmSetWindowAttribute(window, attribute, ref value, sizeof(uint));

		[DllImport("dwmapi.dll")]
		static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

		struct Rect
		{
			public int Left, Top, Right, Bottom;
		}

		[DllImport("user32.dll")]
		static extern bool GetClientRect(IntPtr window, out Rect client);

		[DllImport("user32.dll")]
		static extern bool IsWindowVisible(IntPtr window);

		[DllImport("user32.dll")]
		static extern IntPtr GetDC(IntPtr window);

		[DllImport("user32.dll")]
		static extern int ReleaseDC(IntPtr window, IntPtr dc);

		[DllImport("user32.dll")]
		static extern int FillRect(IntPtr dc, ref Rect area, IntPtr brush);

		[DllImport("gdi32.dll")]
		static extern IntPtr CreateSolidBrush(uint color);

		[DllImport("gdi32.dll")]
		static extern bool DeleteObject(IntPtr handle);
	}
}
