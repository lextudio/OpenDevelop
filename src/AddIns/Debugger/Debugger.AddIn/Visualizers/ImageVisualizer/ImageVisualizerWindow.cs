// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;

namespace Debugger.AddIn.Visualizers.ImageVisualizer
{
	/// <summary>The image visualizer: the picture a byte array holds (PNG, JPEG, GIF, BMP, TIFF...), with its size.</summary>
	public sealed class ImageVisualizerWindow : Window
	{
		public ImageVisualizerWindow(string title, byte[] bytes, string error = null)
		{
			Title = title;
			Style = GlobalStyles.WindowStyle;
			WindowStartupLocation = WindowStartupLocation.CenterScreen;
			Width = 640;
			Height = 480;

			BitmapSource image = error == null ? Decode(bytes) : null;
			if (image != null) {
				PixelWidth = image.PixelWidth;
				PixelHeight = image.PixelHeight;
				Description = StringParser.Parse("${res:Debugger.Visualizer.ImageSize}",
					new StringTagPair("Width", PixelWidth.ToString()), new StringTagPair("Height", PixelHeight.ToString()),
					new StringTagPair("Bytes", bytes.Length.ToString("N0")));
			} else {
				Description = error ?? StringParser.Parse("${res:Debugger.Visualizer.NotAnImage}");
			}

			var picture = new Image { Source = image, Stretch = Stretch.None, SnapsToDevicePixels = true };
			RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
			var scroller = new ScrollViewer {
				Content = picture, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				Background = ThemeBrush.Get(SystemColors.ControlBrushKey), Margin = new Thickness(2),
			};
			var close = new Button { Content = StringParser.Parse("${res:Global.Close}"), Margin = new Thickness(4), Style = GlobalStyles.ButtonStyle, IsCancel = true };
			close.Click += (_, _) => Close();
			var bar = new DockPanel { Children = { close, new TextBlock { Text = Description, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0), TextWrapping = TextWrapping.Wrap } } };
			DockPanel.SetDock(close, Dock.Right);
			DockPanel.SetDock(bar, Dock.Top);
			Content = new DockPanel { Margin = new Thickness(2), Children = { bar, scroller } };
		}

		/// <summary>The picture's size in pixels; 0 when the bytes are not one.</summary>
		public int PixelWidth { get; }
		public int PixelHeight { get; }

		/// <summary>The line above the picture: its size, or why there is none.</summary>
		public string Description { get; }

		static BitmapSource Decode(byte[] bytes)
		{
			if (bytes == null || bytes.Length == 0)
				return null;
			try {
				var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
				frame.Freeze();
				return frame;
			} catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or IOException) {
				return null;
			}
		}
	}
}
