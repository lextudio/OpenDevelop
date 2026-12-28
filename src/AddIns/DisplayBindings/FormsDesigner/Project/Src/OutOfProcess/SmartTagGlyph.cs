// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ICSharpCode.FormsDesigner.OutOfProcess
{
	/// <summary>Opens the tasks of a component: a small box with an arrow, as Windows Forms draws it, in a larger area for the mouse.
	/// Its colors do not follow the theme, as those of the form beside it do not.</summary>
	sealed class SmartTagGlyph : Border
	{
		static readonly Brush Line = Frozen(0x71, 0x6F, 0x65), Arrow = Frozen(0x42, 0x42, 0x42), Hover = Frozen(0xC9, 0xDE, 0xF5);
		static readonly Geometry Closed = Geometry.Parse("M 3 1 L 6.5 4.5 L 3 8 Z"), Open = Geometry.Parse("M 6 1 L 2.5 4.5 L 6 8 Z");

		readonly Path arrow = new() { Fill = Arrow, Data = Closed };

		public SmartTagGlyph()
		{
			Width = Height = 16;
			Background = Brushes.Transparent;
			Cursor = Cursors.Hand;
			SnapsToDevicePixels = true;
			var box = new Border {
				Width = 11, Height = 11, Background = Brushes.White, BorderBrush = Line, BorderThickness = new Thickness(1),
				// On whole pixels, which the middle is not.
				Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = arrow
			};
			Child = box;
			MouseEnter += (_, _) => box.Background = Hover;
			MouseLeave += (_, _) => box.Background = Brushes.White;
		}

		public bool IsOpen {
			set => arrow.Data = value ? Open : Closed;
		}

		static Brush Frozen(byte red, byte green, byte blue)
		{
			var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
			brush.Freeze();
			return brush;
		}
	}
}
