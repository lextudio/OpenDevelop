using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ICSharpCode.SharpDevelop.Designer.Surface;

/// <summary>
/// Draws the title bar of a <see cref="DesignerDeviceKind.DesktopWindow"/> preview in one platform's
/// standard style. Every UI framework's designer shares it: the hosts only describe the window
/// (title and caption buttons, see <see cref="ICSharpCode.SharpDevelop.Designer.Remote.DesignerWindowChrome"/>).
/// All lengths are device-independent pixels at 100% and are multiplied by the canvas scale; the
/// caption is not interactive (the whole title bar is hit-test invisible).
/// </summary>
public static class DesignerWindowFrame
{
	/// <summary>The colours of one style in one theme.</summary>
	public sealed record Palette(Brush TitleBar, Brush Title, Brush Glyph, Brush Edge, Brush ButtonFill);

	static SolidColorBrush Rgb(byte r, byte g, byte b, byte a = 0xFF)
	{
		var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
		brush.Freeze();
		return brush;
	}

	static readonly Palette WindowsLight = new(Rgb(0xF3, 0xF3, 0xF3), Rgb(0x1A, 0x1A, 0x1A), Rgb(0x1A, 0x1A, 0x1A), Rgb(0xC4, 0xC4, 0xC4), Rgb(0, 0, 0, 0));
	static readonly Palette WindowsDark = new(Rgb(0x20, 0x20, 0x20), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xFF, 0xFF, 0xFF), Rgb(0x45, 0x45, 0x45), Rgb(0, 0, 0, 0));
	static readonly Palette GnomeLight = new(Rgb(0xEB, 0xEB, 0xED), Rgb(0x2E, 0x2E, 0x32), Rgb(0x2E, 0x2E, 0x32), Rgb(0xC0, 0xC0, 0xC4), Rgb(0x00, 0x00, 0x00, 0x14));
	static readonly Palette GnomeDark = new(Rgb(0x30, 0x30, 0x30), Rgb(0xFF, 0xFF, 0xFF), Rgb(0xFF, 0xFF, 0xFF), Rgb(0x1E, 0x1E, 0x1E), Rgb(0xFF, 0xFF, 0xFF, 0x1A));
	static readonly Palette MacLight = new(Rgb(0xEC, 0xEC, 0xEC), Rgb(0x4D, 0x4D, 0x4D), Rgb(0x4D, 0x4D, 0x4D), Rgb(0xB9, 0xB9, 0xB9), Rgb(0, 0, 0, 0));
	static readonly Palette MacDark = new(Rgb(0x2D, 0x2D, 0x2D), Rgb(0xDD, 0xDD, 0xDD), Rgb(0xDD, 0xDD, 0xDD), Rgb(0x10, 0x10, 0x10), Rgb(0, 0, 0, 0));

	static readonly Brush MacClose = Rgb(0xFF, 0x5F, 0x57);
	static readonly Brush MacMinimize = Rgb(0xFE, 0xBC, 0x2E);
	static readonly Brush MacZoom = Rgb(0x28, 0xC8, 0x40);
	static readonly Brush MacDisabledLight = Rgb(0xCF, 0xCF, 0xCF);
	static readonly Brush MacDisabledDark = Rgb(0x55, 0x55, 0x55);

	public static Palette PaletteFor(DesignerWindowStyle style, bool dark) => style switch {
		DesignerWindowStyle.Gnome => dark ? GnomeDark : GnomeLight,
		DesignerWindowStyle.MacOS => dark ? MacDark : MacLight,
		_ => dark ? WindowsDark : WindowsLight,
	};

	/// <summary>The window's top corner radius: 8 on Windows 11, 12 for libadwaita, 10 on macOS.</summary>
	public static double CornerRadius(DesignerWindowStyle style) => style switch {
		DesignerWindowStyle.Gnome => 12,
		DesignerWindowStyle.MacOS => 10,
		_ => 8,
	};

	/// <summary>The title bar's content for <paramref name="chrome"/>, sized <paramref name="width"/> by
	/// <paramref name="height"/> surface pixels at canvas <paramref name="scale"/>.</summary>
	public static FrameworkElement CreateCaption(DesignerDeviceChrome chrome, Palette palette, double width, double height, double scale)
	{
		if (chrome == null)
			throw new ArgumentNullException(nameof(chrome));
		scale = scale > 0 ? scale : 1;
		var grid = new Grid { Width = Math.Max(0, width), Height = Math.Max(0, height), IsHitTestVisible = false, ClipToBounds = true };
		var title = new TextBlock {
			Text = chrome.Title,
			Foreground = palette.Title,
			VerticalAlignment = VerticalAlignment.Center,
			TextTrimming = TextTrimming.CharacterEllipsis,
			IsHitTestVisible = false,
		};
		switch (chrome.WindowStyle) {
			case DesignerWindowStyle.Gnome: {
				// libadwaita: bold centred title and a round flat Close button. GNOME's default
				// decoration layout ("appmenu:close") shows no minimize or maximize button.
				title.FontSize = Math.Max(6, 14 * scale);
				title.FontWeight = FontWeights.Bold;
				title.HorizontalAlignment = HorizontalAlignment.Center;
				var buttons = Row(HorizontalAlignment.Right, new Thickness(0, 0, 9 * scale, 0));
				double size = 24 * scale;
				if (chrome.CloseBox) buttons.Children.Add(RoundButton(size, 0, palette, Close(palette.Glyph, 8 * scale, scale)));
				title.Margin = new Thickness(ButtonsWidth(buttons) + 12 * scale, 0, ButtonsWidth(buttons) + 12 * scale, 0);
				grid.Children.Add(title);
				grid.Children.Add(buttons);
				break;
			}
			case DesignerWindowStyle.MacOS: {
				// macOS: the traffic lights on the left; an absent button is drawn disabled, as AppKit does.
				title.FontSize = Math.Max(6, 13 * scale);
				title.FontWeight = FontWeights.SemiBold;
				title.HorizontalAlignment = HorizontalAlignment.Center;
				var lights = Row(HorizontalAlignment.Left, new Thickness(9 * scale, 0, 0, 0));
				var disabled = ReferenceEquals(palette, MacDark) ? MacDisabledDark : MacDisabledLight;
				double diameter = 12 * scale;
				lights.Children.Add(Light(diameter, chrome.CloseBox ? MacClose : disabled, 8 * scale));
				lights.Children.Add(Light(diameter, chrome.MinimizeBox ? MacMinimize : disabled, 8 * scale));
				lights.Children.Add(Light(diameter, chrome.MaximizeBox ? MacZoom : disabled, 0));
				double side = 9 * scale + diameter * 3 + 16 * scale + 8 * scale;
				title.Margin = new Thickness(side, 0, side, 0);
				grid.Children.Add(title);
				grid.Children.Add(lights);
				break;
			}
			default: {
				// Windows 11: title at the left, 46x32 flat caption buttons with thin glyphs at the right.
				// A window without minimize and maximize keeps only Close, like a dialog.
				title.FontSize = Math.Max(6, 12 * scale);
				title.HorizontalAlignment = HorizontalAlignment.Left;
				var buttons = Row(HorizontalAlignment.Right, new Thickness(0));
				double buttonWidth = 46 * scale;
				double glyph = 10 * scale;
				if (chrome.MinimizeBox || chrome.MaximizeBox) {
					buttons.Children.Add(CaptionCell(buttonWidth, height, Minimize(chrome.MinimizeBox ? palette.Glyph : Dimmed(palette.Glyph), glyph, scale)));
					buttons.Children.Add(CaptionCell(buttonWidth, height, Maximize(chrome.MaximizeBox ? palette.Glyph : Dimmed(palette.Glyph), glyph, scale)));
				}
				if (chrome.CloseBox)
					buttons.Children.Add(CaptionCell(buttonWidth, height, Close(palette.Glyph, glyph, scale)));
				title.Margin = new Thickness(12 * scale, 0, ButtonsWidth(buttons) + 8 * scale, 0);
				grid.Children.Add(title);
				grid.Children.Add(buttons);
				break;
			}
		}
		return grid;
	}

	static StackPanel Row(HorizontalAlignment alignment, Thickness margin) => new() {
		Orientation = Orientation.Horizontal,
		HorizontalAlignment = alignment,
		VerticalAlignment = VerticalAlignment.Center,
		Margin = margin,
		IsHitTestVisible = false,
	};

	static double ButtonsWidth(StackPanel row)
	{
		double total = 0;
		foreach (FrameworkElement child in row.Children)
			total += child.Width + child.Margin.Left + child.Margin.Right;
		return total;
	}

	static Brush Dimmed(Brush brush)
	{
		var dimmed = brush.Clone();
		dimmed.Opacity = 0.35;
		dimmed.Freeze();
		return dimmed;
	}

	static FrameworkElement CaptionCell(double width, double height, UIElement glyph) => new Grid {
		Width = width,
		Height = height,
		IsHitTestVisible = false,
		Children = { glyph },
	};

	static FrameworkElement RoundButton(double size, double rightGap, Palette palette, UIElement glyph) => new Border {
		Width = size,
		Height = size,
		CornerRadius = new CornerRadius(size / 2),
		Background = palette.ButtonFill,
		Margin = new Thickness(0, 0, rightGap, 0),
		IsHitTestVisible = false,
		Child = glyph,
	};

	static FrameworkElement Light(double diameter, Brush fill, double rightGap) => new Ellipse {
		Width = diameter,
		Height = diameter,
		Fill = fill,
		Margin = new Thickness(0, 0, rightGap, 0),
		IsHitTestVisible = false,
	};

	static Path Glyph(Geometry data, Brush stroke, double size, double scale) => new() {
		Data = data,
		Stroke = stroke,
		StrokeThickness = Math.Max(0.75, scale),
		Width = size,
		Height = size,
		Stretch = Stretch.None,
		HorizontalAlignment = HorizontalAlignment.Center,
		VerticalAlignment = VerticalAlignment.Center,
		SnapsToDevicePixels = true,
		IsHitTestVisible = false,
	};

	static UIElement Minimize(Brush stroke, double size, double scale) =>
		Glyph(new LineGeometry(new Point(0, size / 2), new Point(size, size / 2)), stroke, size, scale);

	static UIElement Maximize(Brush stroke, double size, double scale) =>
		Glyph(new RectangleGeometry(new Rect(0.5, 0.5, Math.Max(0, size - 1), Math.Max(0, size - 1)), size * 0.1, size * 0.1), stroke, size, scale);

	static UIElement Close(Brush stroke, double size, double scale)
	{
		var cross = new GeometryGroup();
		cross.Children.Add(new LineGeometry(new Point(0, 0), new Point(size, size)));
		cross.Children.Add(new LineGeometry(new Point(size, 0), new Point(0, size)));
		return Glyph(cross, stroke, size, scale);
	}
}
