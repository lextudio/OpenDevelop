using System;
using System.Windows.Media;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>What kind of device a design preview represents, for chrome defaults.</summary>
public enum DesignerDeviceKind
{
	/// <summary>A desktop application's window frame: title bar and thin outer border.</summary>
	DesktopWindow,
	Phone,
	Tablet,
}

/// <summary>The camera cut-out drawn over the top of the screen.</summary>
public enum DesignerNotchKind
{
	None,
	Notch,
	Island,
}

/// <summary>
/// Optional device body drawn around a design preview by <see cref="DesignSurface"/>: a rounded
/// frame in the device's own shape, the screen silhouette (including a notch or Dynamic Island
/// cut-out), and the home indicator. The backend supplies it; null means the plain bitmap the
/// canvas has always drawn, so every other designer is unaffected.
/// <para>
/// The screen silhouette is an image (alpha = visible screen) because the exact per-device shape
/// (corner radii, island position) is not exposed as numbers by the platform; without one the
/// canvas falls back to <see cref="ScreenCornerRadius"/>. All lengths are in design units and
/// scale with the canvas zoom.
/// </para>
/// </summary>
public sealed class DesignerDeviceChrome
{
	public DesignerDeviceKind Kind { get; init; } = DesignerDeviceKind.Phone;

	/// <summary>Screen corner radius in design units (e.g. 55 on a modern iPhone, 18 on an iPad,
	/// 0 on a home-button iPhone).</summary>
	public double ScreenCornerRadius { get; init; } = 44;

	/// <summary>Body thickness around the screen, in design units (about 5 on an iPhone, 12 on
	/// an iPad).</summary>
	public double BezelThickness { get; init; } = 6;

	/// <summary>Camera cut-out drawn over the page: Dynamic Island, notch, or none (iPad and
	/// home-button iPhones).</summary>
	public DesignerNotchKind Notch { get; init; } = DesignerNotchKind.None;

	/// <summary>Draws the iOS home indicator over the bottom of the design.</summary>
	public bool HomeIndicator { get; init; } = true;

	public Brush BodyBrush { get; init; } =
		new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1E));

	public Brush EdgeBrush { get; init; } =
		new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3C));

	public Brush HomeIndicatorBrush { get; init; } =
		new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));

	/// <summary>Caption text for <see cref="DesignerDeviceKind.DesktopWindow"/>.</summary>
	public string Title { get; init; } = "Desktop preview";

	/// <summary>Whose window frame a <see cref="DesignerDeviceKind.DesktopWindow"/> imitates.</summary>
	public DesignerWindowStyle WindowStyle { get; init; } = DesignerWindowStyle.Windows;

	/// <summary>Caption buttons of a <see cref="DesignerDeviceKind.DesktopWindow"/>.</summary>
	public bool MinimizeBox { get; init; } = true;
	public bool MaximizeBox { get; init; } = true;
	public bool CloseBox { get; init; } = true;

	readonly double? titleBarHeight;

	/// <summary>Height of the desktop title bar in design units; by default the height of
	/// <see cref="WindowStyle"/>'s own title bar. Ignored by device frames.</summary>
	public double TitleBarHeight {
		get => titleBarHeight ?? DefaultTitleBarHeight(WindowStyle);
		init => titleBarHeight = value;
	}

	/// <summary>Title bar heights of each platform's standard window, in device-independent pixels:
	/// Windows 11 caption (32), libadwaita header bar (46) and the macOS title bar (28).</summary>
	public static double DefaultTitleBarHeight(DesignerWindowStyle style) => style switch {
		DesignerWindowStyle.Gnome => 46,
		DesignerWindowStyle.MacOS => 28,
		_ => 32,
	};

	/// <summary>
	/// The desktop frame for a window the host described. The look is the designed framework's
	/// convention (<see cref="DesignerWindowChrome.Platform"/>) unless the user chose, in
	/// Tools &gt; Options, to draw every frame in the style of the operating system the IDE runs on.
	/// </summary>
	/// <returns>null when the user turned window frames off, or <paramref name="window"/> is null.</returns>
	public static DesignerDeviceChrome? ForWindow(DesignerWindowChrome? window) =>
		window == null || !DesignerWindowChromeOptions.Show ? null : ForWindow(window, DesignerWindowChromeOptions.FollowsSystem);

	/// <summary><see cref="ForWindow(DesignerWindowChrome)"/> with the Options choice given explicitly.</summary>
	public static DesignerDeviceChrome ForWindow(DesignerWindowChrome window, bool followSystem)
	{
		if (window == null)
			throw new ArgumentNullException(nameof(window));
		var style = followSystem ? SystemWindowStyle() : StyleOf(window.Platform);
		return new DesignerDeviceChrome {
			Kind = DesignerDeviceKind.DesktopWindow,
			WindowStyle = style,
			ScreenCornerRadius = 0,
			BezelThickness = 1,
			HomeIndicator = false,
			Title = window.Title ?? "",
			MinimizeBox = window.MinimizeBox,
			MaximizeBox = window.MaximizeBox,
			CloseBox = window.CloseBox,
		};
	}

	/// <summary>The style of a <see cref="DesignerWindowChrome.Platform"/> value; unknown values are Windows.</summary>
	public static DesignerWindowStyle StyleOf(string? platform) => platform switch {
		DesignerWindowChromePlatforms.Gnome => DesignerWindowStyle.Gnome,
		DesignerWindowChromePlatforms.MacOS => DesignerWindowStyle.MacOS,
		_ => DesignerWindowStyle.Windows,
	};

	/// <summary>The style of the operating system the IDE runs on (GNOME's for Linux).</summary>
	public static DesignerWindowStyle SystemWindowStyle() =>
		OperatingSystem.IsMacOS() ? DesignerWindowStyle.MacOS
		: OperatingSystem.IsLinux() ? DesignerWindowStyle.Gnome
		: DesignerWindowStyle.Windows;

	/// <summary>The <see cref="DesignerWindowChrome.Platform"/> value of the IDE's own operating system.</summary>
	public static string SystemPlatform() => SystemWindowStyle() switch {
		DesignerWindowStyle.MacOS => DesignerWindowChromePlatforms.MacOS,
		DesignerWindowStyle.Gnome => DesignerWindowChromePlatforms.Gnome,
		_ => DesignerWindowChromePlatforms.Windows,
	};
}

/// <summary>The window frames a <see cref="DesignerDeviceKind.DesktopWindow"/> preview can imitate.</summary>
public enum DesignerWindowStyle
{
	/// <summary>Windows 11: title on the left, 46-pixel-wide caption buttons on the right.</summary>
	Windows,
	/// <summary>GNOME (libadwaita header bar): centred bold title, round close button on the right.</summary>
	Gnome,
	/// <summary>macOS: centred title, the three traffic lights on the left.</summary>
	MacOS,
}
