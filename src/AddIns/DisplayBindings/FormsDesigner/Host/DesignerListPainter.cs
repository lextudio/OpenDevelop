using System.Drawing;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Draws the items of a list whose own code draws them in the running program, for the LibreWinForms host (see
/// <c>DesignerHostService.PaintStandardControl</c>).</summary>
static class DesignerListPainter
{
	static void Clipped(Graphics graphics, Rectangle clip, Action draw)
	{
		var state = graphics.Save();
		graphics.SetClip(clip, System.Drawing.Drawing2D.CombineMode.Intersect);
		draw();
		graphics.Restore(state);
	}

	/// <summary>One line of text that is cut off at the edge of its place.</summary>
	static void Text(Graphics graphics, string? text, Font font, Brush brush, Rectangle place, HorizontalAlignment alignment = HorizontalAlignment.Left)
	{
		if (String.IsNullOrEmpty(text) || place.Width <= 0 || place.Height <= 0) return;
		var size = graphics.MeasureString(text, font);
		var left = alignment switch {
			HorizontalAlignment.Right => place.Right - size.Width,
			HorizontalAlignment.Center => place.X + (place.Width - size.Width) / 2,
			_ => place.X
		};
		Clipped(graphics, place, () => graphics.DrawString(text, font, brush, new PointF(Math.Max(place.X, left), place.Y + Math.Max(0, (place.Height - size.Height) / 2))));
	}

	public static void PaintListBox(ListBox list, Graphics graphics, Font font, Brush foreground, Rectangle bounds) => Clipped(graphics, Rectangle.Inflate(bounds, -1, -1), () => {
		var height = Math.Max(font.Height, list.ItemHeight);
		for (var i = 0; i < list.Items.Count && 2 + i * height < bounds.Height; i++)
			Text(graphics, list.GetItemText(list.Items[i]), font, foreground, new Rectangle(2, 2 + i * height, bounds.Width - 3, height));
	});
}
