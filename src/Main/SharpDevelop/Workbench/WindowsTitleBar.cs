using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Platform;
using System.Windows.Platform.MacOS;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Gives the title bars that Windows draws the colors of the IDE theme. Windows 11 takes the exact colors; Windows 10 knows
	/// only its own light and dark title bar, and its first versions not even that: they refuse the call and stay as they are.
	/// On Linux, OpenAvalon draws the title bar in these colors where the desktop does not draw it (GNOME); an X11 desktop learns
	/// whether they are dark, and KDE keeps its own.
	/// On macOS, dialogs are light or dark with the theme; they followed the system. The main window sees to itself.
	/// The empty window that Windows shows until WPF has drawn the first picture gets the background of the window; it was white.
	/// A window without an icon gets that of the main window, or it would show the one of dotnet.exe, which runs the IDE.
	/// A dialog has no Minimize, as in Visual Studio: it would be gone, with the main window still waiting for it.
	/// </summary>
	static class WindowsTitleBar
	{
		const int UseImmersiveDarkMode = 20;
		const int CaptionColor = 35;
		const int TextColor = 36;
		const uint DefaultColor = 0xFFFFFFFF;
		const int EraseBackground = 0x14; // WM_ERASEBKGND
		const int WindowPosChanged = 0x47; // WM_WINDOWPOSCHANGED
		const int Owner = 4; // GW_OWNER
		const int Style = -16; // GWL_STYLE
		const int MinimizeBox = 0x20000; // WS_MINIMIZEBOX

		static readonly ConditionalWeakTable<Window, object> known = new();
		static bool connected;

		/// <summary>From now on every window has them, dialogs and those of add-ins included. The first can come before there is an Application.</summary>
		public static void Connect()
		{
			if (connected)
				return;
			connected = true;
			if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
				ConnectPortable();
				return;
			}
			if (!OperatingSystem.IsWindows())
				return;
			// The first layout comes before the window is shown, so its title bar is never seen in other colors.
			EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => {
				if (sender is Window window && !known.TryGetValue(window, out object _) && Apply(window)) {
					known.Add(window, window.GetType());
					window.Icon ??= Application.Current?.MainWindow?.Icon;
					FillUntilFirstPicture(window);
					RemoveMinimize(window);
				}
			}));
			IdeThemeService.ThemeChanged += (_, _) => ApplyToAll();
			SystemParameters.StaticPropertyChanged += (_, e) => {
				if (e.PropertyName == nameof(SystemParameters.HighContrast))
					ApplyToAll();
			};
		}

		static void ConnectPortable()
		{
			EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler((sender, _) => {
				if (sender is Window window && known.TryAdd(window, window.GetType()))
					ApplyPortable(window);
			}));
			IdeThemeService.ThemeChanged += (_, _) => {
				foreach (Window window in Application.Current.Windows)
					ApplyPortable(window);
			};
		}

		static void ApplyPortable(Window window)
		{
			if (OperatingSystem.IsMacOS()) {
				if (window is WpfWorkbench)
					return;
				MacWindow.SetAppearance(window, IdeThemeService.CurrentTheme == IdeThemeService.Dark ? MacAppearance.Dark : MacAppearance.Light);
			}
			WindowTitleBar.SetBackground(window, BackgroundOf(window) is SolidColorBrush { Color: { A: 255 } own } ? own : Find("WindowBackground"));
			WindowTitleBar.SetForeground(window, Find("Foreground"));

			Color? Find(string key)
				=> window.TryFindResource(key) is SolidColorBrush { Color: { A: 255 } color } ? color : null;
		}

		// A dialog shown without an owner has none for Windows either, but WPF has disabled the other windows before it shows it.
		static void RemoveMinimize(Window window)
		{
			if (window == Application.Current?.MainWindow)
				return;
			var handle = new WindowInteropHelper(window).Handle;
			bool isDialog = GetWindow(handle, Owner) != IntPtr.Zero
				|| Application.Current?.MainWindow is { } main && new WindowInteropHelper(main).Handle is var mainHandle && mainHandle != IntPtr.Zero && !IsWindowEnabled(mainHandle);
			if (isDialog)
				SetWindowLong(handle, Style, GetWindowLong(handle, Style) & ~MinimizeBox);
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
			uint background = ColorOf(BackgroundOf(window));
			Set(handle, CaptionColor, !themed ? DefaultColor : background != DefaultColor ? background : ColorOf(window.TryFindResource("WindowBackground")));
			Set(handle, TextColor, themed ? ColorOf(window.TryFindResource("Foreground")) : DefaultColor);
			return true;
		}

		/// <summary>The title bar goes on in the color of the dialog below it. Below that of the main window is the menu, which has the
		/// color of the theme's windows.</summary>
		static Brush BackgroundOf(Window window) => window is WpfWorkbench ? null : window.Background;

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
				// WPF presents from another thread: a fill can come after its picture and cover it, and WPF would then redraw only
				// what changes. No fill follows from here on, so one whole repaint is enough.
				if (!source.IsDisposed)
					InvalidateRect(source.Handle, IntPtr.Zero, false);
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
		static extern IntPtr GetWindow(IntPtr window, int command);

		[DllImport("user32.dll")]
		static extern bool IsWindowEnabled(IntPtr window);

		[DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
		static extern int GetWindowLong(IntPtr window, int index);

		[DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
		static extern int SetWindowLong(IntPtr window, int index, int value);

		[DllImport("user32.dll")]
		static extern bool InvalidateRect(IntPtr window, IntPtr rectangle, bool erase);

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
