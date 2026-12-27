using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Widgets
{
	/// <summary>
	/// The empty area around a design: graph paper, with a line every <see cref="Spacing"/> pixels and a stronger one every
	/// <see cref="StrongEvery"/> lines. It is drawn directly rather than as a brush, because LibreWPF (measured on macOS) paints no
	/// TileBrush used as the background of a Panel or Border, tiled or not. Two of its strong lines cross at <see cref="Origin"/>,
	/// the corner of the design. A zoom leaves the paper as it is: it says nothing about design units.
	/// </summary>
	sealed class GraphPaperBackdrop : FrameworkElement
	{
		public static readonly DependencyProperty BackgroundProperty = Register(nameof(Background));
		public static readonly DependencyProperty LineBrushProperty = Register(nameof(LineBrush));
		public static readonly DependencyProperty StrongLineBrushProperty = Register(nameof(StrongLineBrush));

		static DependencyProperty Register(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(GraphPaperBackdrop),
			new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

		public static readonly DependencyProperty OriginProperty = DependencyProperty.Register(nameof(Origin), typeof(Point), typeof(GraphPaperBackdrop),
			new FrameworkPropertyMetadata(default(Point), FrameworkPropertyMetadataOptions.AffectsRender));

		internal const double Spacing = 12;
		internal const int StrongEvery = 5;

		public GraphPaperBackdrop()
		{
			IsHitTestVisible = false;
			SnapsToDevicePixels = true;
		}

		/// <summary>Where two strong lines cross. Whole pixels, so that the lines stay sharp.</summary>
		public Point Origin {
			get => (Point)GetValue(OriginProperty);
			set => SetValue(OriginProperty, new Point(Math.Round(value.X), Math.Round(value.Y)));
		}

		/// <summary>The places of the lines on a length, when one of the strong ones is at <paramref name="origin"/>.</summary>
		internal static IEnumerable<(double At, bool Strong)> Lines(double origin, double length)
		{
			const double period = Spacing * StrongEvery;
			// The strong line before the start, or at it.
			var first = origin - Math.Ceiling(origin / period) * period;
			for (var i = 0; first + i * Spacing < length; i++)
				if (first + i * Spacing >= 0)
					yield return (first + i * Spacing, i % StrongEvery == 0);
		}

		public Brush Background {
			get => (Brush)GetValue(BackgroundProperty);
			set => SetValue(BackgroundProperty, value);
		}

		public Brush LineBrush {
			get => (Brush)GetValue(LineBrushProperty);
			set => SetValue(LineBrushProperty, value);
		}

		public Brush StrongLineBrush {
			get => (Brush)GetValue(StrongLineBrushProperty);
			set => SetValue(StrongLineBrushProperty, value);
		}

		protected override void OnRender(DrawingContext drawingContext)
		{
			var size = RenderSize;
			if (size.Width <= 0 || size.Height <= 0)
				return;
			if (Background != null)
				drawingContext.DrawRectangle(Background, null, new Rect(size));
			// The strong lines last, so that no fine line interrupts them.
			DrawLines(drawingContext, LineBrush, size, strong: false);
			DrawLines(drawingContext, StrongLineBrush, size, strong: true);
		}

		void DrawLines(DrawingContext drawingContext, Brush brush, Size size, bool strong)
		{
			if (brush == null)
				return;
			// Filled rectangles: a pen would spread each line over two pixels.
			foreach (var line in Lines(Origin.X, size.Width))
				if (line.Strong == strong)
					drawingContext.DrawRectangle(brush, null, new Rect(line.At, 0, 1, size.Height));
			foreach (var line in Lines(Origin.Y, size.Height))
				if (line.Strong == strong)
					drawingContext.DrawRectangle(brush, null, new Rect(0, line.At, size.Width, 1));
		}
	}
}
