// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Rendering;

namespace Debugger.AddIn.Service
{
	enum InlineBubbleKind
	{
		/// <summary>A value.</summary>
		Value,
		/// <summary>A value that is not what it was at the last stop.</summary>
		Changed,
		/// <summary>How long the program ran.</summary>
		Time
	}

	/// <summary>
	/// A text of the debugger's within the editor, in a tinted bubble so that it is not taken for code. The tint lies on the
	/// editor's own background and the text has the editor's own colour, which suits every theme and syntax colouring.
	/// </summary>
	sealed class InlineBubble : Border
	{
		readonly TextBlock label;
		readonly Color tint;

		public InlineBubble(TextEditor editor, InlineBubbleKind kind, string text)
		{
			Kind = kind;
			tint = kind switch {
				InlineBubbleKind.Changed => Color.FromArgb(0x58, 0xF0, 0x80, 0x00),
				InlineBubbleKind.Time => Color.FromArgb(0x30, 0x20, 0xA0, 0x70),
				_ => Color.FromArgb(0x30, 0x50, 0x80, 0xB8),
			};
			label = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
			IsHitTestVisible = false;
			CornerRadius = new CornerRadius(4);
			// Hides the highlighting of the current line, which would mix with the tint.
			SetBinding(BackgroundProperty, new Binding(nameof(editor.Background)) { Source = editor });
			Child = new Border {
				CornerRadius = CornerRadius, Padding = new Thickness(5, 0, 5, 0), Child = label,
				Background = Frozen(tint), BorderThickness = new Thickness(1),
				BorderBrush = Frozen(Color.FromArgb(0x80, tint.R, tint.G, tint.B)),
			};
		}

		public InlineBubbleKind Kind { get; }

		public string Text => label.Text;

		/// <summary>The colours seen, for tests: the text's, and the tint on the editor's background.</summary>
		internal (Color Text, Color Background) Colors
		{
			get {
				var under = (Background as SolidColorBrush)?.Color ?? System.Windows.Media.Colors.White;
				byte Mix(byte over, byte below) => (byte)Math.Round(below + (over - below) * tint.A / 255.0);
				return ((TextElement.GetForeground(label) as SolidColorBrush)?.Color ?? System.Windows.Media.Colors.Black,
					Color.FromRgb(Mix(tint.R, under.R), Mix(tint.G, under.G), Mix(tint.B, under.B)));
			}
		}

		/// <summary>
		/// Puts the bubble at a position of the view's, at most <paramref name="width"/> wide and as high as a line, and returns
		/// the width it takes.
		/// </summary>
		public double Place(TextView view, Point position, double width)
		{
			// Smaller than the code, which leaves room for the edge; the editor may have been zoomed since.
			label.FontSize = TextElement.GetFontSize(view) * 0.85;
			Height = view.DefaultLineHeight;
			MaxWidth = Math.Max(0, width);
			Canvas.SetLeft(this, position.X);
			Canvas.SetTop(this, position.Y);
			Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			return DesiredSize.Width;
		}

		static Brush Frozen(Color color)
		{
			var brush = new SolidColorBrush(color);
			brush.Freeze();
			return brush;
		}
	}
}
