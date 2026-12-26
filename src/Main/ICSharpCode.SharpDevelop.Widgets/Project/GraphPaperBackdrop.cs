using System.Windows;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Widgets
{
	/// <summary>
	/// The empty area around a design: graph paper, with a line every <see cref="Spacing"/> pixels and a stronger one every
	/// <see cref="StrongEvery"/> lines. It is drawn directly rather than as a brush, because LibreWPF (measured on macOS) paints no
	/// TileBrush used as the background of a Panel or Border, tiled or not. The paper stays as it is when the design is zoomed or
	/// panned: it says nothing about design units.
	/// </summary>
	sealed class GraphPaperBackdrop : FrameworkElement
	{
		public static readonly DependencyProperty BackgroundProperty = Register(nameof(Background));
		public static readonly DependencyProperty LineBrushProperty = Register(nameof(LineBrush));
		public static readonly DependencyProperty StrongLineBrushProperty = Register(nameof(StrongLineBrush));

		static DependencyProperty Register(string name) => DependencyProperty.Register(name, typeof(Brush), typeof(GraphPaperBackdrop),
			new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

		const double Spacing = 12;
		const int StrongEvery = 5;

		public GraphPaperBackdrop()
		{
			IsHitTestVisible = false;
			SnapsToDevicePixels = true;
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

		static void DrawLines(DrawingContext drawingContext, Brush brush, Size size, bool strong)
		{
			if (brush == null)
				return;
			// Filled rectangles: a pen would spread each line over two pixels.
			for (var i = 0; i * Spacing < size.Width; i++)
				if (i % StrongEvery == 0 == strong)
					drawingContext.DrawRectangle(brush, null, new Rect(i * Spacing, 0, 1, size.Height));
			for (var i = 0; i * Spacing < size.Height; i++)
				if (i % StrongEvery == 0 == strong)
					drawingContext.DrawRectangle(brush, null, new Rect(0, i * Spacing, size.Width, 1));
		}
	}
}
