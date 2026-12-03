using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OpenDevelop.Terminal
{
	static class TerminalTextRenderer
	{
		public static void Draw(DrawingContext dc, string text, Point origin, CellFlags flags,
			Typeface regular, Typeface bold, Typeface italic, Typeface boldItalic, double size, Brush foreground, double pixelsPerDip)
		{
			bool isBold = (flags & CellFlags.Bold) != 0;
			bool isItalic = (flags & CellFlags.Italic) != 0;
			var face = isItalic ? (isBold ? boldItalic : italic) : (isBold ? bold : regular);
			var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, foreground, pixelsPerDip);
			if ((flags & CellFlags.Underline) != 0)
				formatted.SetTextDecorations(TextDecorations.Underline);
			bool faint = (flags & CellFlags.Faint) != 0;
			if (faint)
				dc.PushOpacity(0.5);
			dc.DrawText(formatted, origin);
			if (faint)
				dc.Pop();
		}
	}
}
