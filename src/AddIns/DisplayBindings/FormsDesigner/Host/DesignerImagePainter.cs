using System.Drawing;
using System.Drawing.Drawing2D;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Draws the images of the controls for the LibreWinForms host, whose frame is painted by hand (see
/// <c>DesignerHostService.PaintStandardControl</c>). The places follow the controls' own painting: PictureBox.ImageRectangleFromSizeMode,
/// Label.CalcImageRenderBounds, ButtonBaseAdapter.LayoutTextAndImage and ControlPaint.CalculateBackgroundImageRectangle.</summary>
static class DesignerImagePainter
{
	const ContentAlignment AnyLeft = ContentAlignment.TopLeft | ContentAlignment.MiddleLeft | ContentAlignment.BottomLeft;
	const ContentAlignment AnyRight = ContentAlignment.TopRight | ContentAlignment.MiddleRight | ContentAlignment.BottomRight;
	const ContentAlignment AnyTop = ContentAlignment.TopLeft | ContentAlignment.TopCenter | ContentAlignment.TopRight;
	const ContentAlignment AnyBottom = ContentAlignment.BottomLeft | ContentAlignment.BottomCenter | ContentAlignment.BottomRight;

	/// <summary>The text as it is shown: "&amp;File" is File with a key of its own, and "&amp;&amp;" is one &amp;.</summary>
	public static string WithoutMnemonic(string? text) => (text ?? "").Replace("&&", "\0").Replace("&", "").Replace('\0', '&');

	static bool HasPixels(Image? image) => image is { Width: > 0, Height: > 0 };

	/// <summary>The image, cut off at the edges of <paramref name="clip"/>.</summary>
	static void Draw(Graphics graphics, Image image, Rectangle place, Rectangle clip)
	{
		if (place.Width <= 0 || place.Height <= 0 || clip.Width <= 0 || clip.Height <= 0) return;
		var state = graphics.Save();
		graphics.SetClip(clip, CombineMode.Intersect);
		graphics.DrawImage(image, place);
		graphics.Restore(state);
	}

	static Rectangle Centered(Size size, Rectangle area)
		=> new(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);

	static Size Fitted(Size image, Size area)
	{
		var ratio = Math.Min((float)area.Width / image.Width, (float)area.Height / image.Height);
		return new Size((int)(image.Width * ratio), (int)(image.Height * ratio));
	}

	static Rectangle Align(Size size, Rectangle area, ContentAlignment alignment) => new(
		(alignment & AnyLeft) != 0 ? area.X : (alignment & AnyRight) != 0 ? area.Right - size.Width : area.X + (area.Width - size.Width) / 2,
		(alignment & AnyTop) != 0 ? area.Y : (alignment & AnyBottom) != 0 ? area.Bottom - size.Height : area.Y + (area.Height - size.Height) / 2,
		size.Width, size.Height);

	public static void PaintBackground(Image? image, ImageLayout layout, Graphics graphics, Rectangle bounds)
	{
		if (!HasPixels(image) || bounds.Width <= 0 || bounds.Height <= 0) return;
		if (layout == ImageLayout.Tile) {
			using var brush = new TextureBrush(image!, WrapMode.Tile);
			graphics.FillRectangle(brush, bounds);
			return;
		}
		Draw(graphics, image!, layout switch {
			ImageLayout.Stretch => bounds,
			ImageLayout.Zoom => Centered(Fitted(image!.Size, bounds.Size), bounds),
			// An image that is larger than the control starts at its corner.
			ImageLayout.Center => new Rectangle(bounds.X + Math.Max(0, (bounds.Width - image!.Width) / 2), bounds.Y + Math.Max(0, (bounds.Height - image.Height) / 2), image.Width, image.Height),
			_ => new Rectangle(bounds.Location, image!.Size)
		}, bounds);
	}

	public static void PaintPictureBox(PictureBox picture, Graphics graphics, Pen border, Rectangle bounds)
	{
		var client = bounds;
		if (picture.BorderStyle != BorderStyle.None) {
			graphics.DrawRectangle(border, 0, 0, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
			client = Rectangle.Inflate(bounds, picture.BorderStyle == BorderStyle.Fixed3D ? -2 : -1, picture.BorderStyle == BorderStyle.Fixed3D ? -2 : -1);
		}
		if (picture.Image is not { } image || !HasPixels(image)) return;
		var padding = picture.Padding;
		var area = new Rectangle(client.X + padding.Left, client.Y + padding.Top, client.Width - padding.Horizontal, client.Height - padding.Vertical);
		Draw(graphics, image, picture.SizeMode switch {
			PictureBoxSizeMode.StretchImage => area,
			PictureBoxSizeMode.CenterImage => Centered(image.Size, area),
			// As PictureBox does it: without the padding.
			PictureBoxSizeMode.Zoom => Centered(Fitted(image.Size, client.Size), client),
			_ => new Rectangle(area.Location, image.Size)
		}, client);
	}

	public static void PaintLabel(Label label, Graphics graphics, Rectangle bounds)
	{
		if (label.Image is not { } image || !HasPixels(image)) return;
		var area = new Rectangle(label.Padding.Left, label.Padding.Top, bounds.Width - label.Padding.Horizontal, bounds.Height - label.Padding.Vertical);
		var place = Align(image.Size, area, label.ImageAlign);
		// Two pixels from the left and the top, four from the right and the bottom.
		place.Offset((label.ImageAlign & AnyLeft) != 0 ? 2 : (label.ImageAlign & AnyRight) != 0 ? -4 : 0,
			(label.ImageAlign & AnyTop) != 0 ? 2 : (label.ImageAlign & AnyBottom) != 0 ? -4 : 0);
		Draw(graphics, image, place, bounds);
	}

	/// <summary>Image and text of a button, a check box, an option button or an item of a strip.</summary>
	public static void PaintImageAndText(Graphics graphics, Rectangle area, Image image, Size imageSize, string text, Font font, Brush brush,
		TextImageRelation relation, ContentAlignment imageAlign, ContentAlignment textAlign)
	{
		if (!HasPixels(image)) imageSize = Size.Empty;
		var textSize = text.Length == 0 ? Size.Empty : Size.Ceiling(graphics.MeasureString(text, font));
		var (imageArea, textArea) = (area, area);
		if (relation != TextImageRelation.Overlay && !textSize.IsEmpty && !imageSize.IsEmpty) {
			var beside = relation is TextImageRelation.ImageBeforeText or TextImageRelation.TextBeforeImage;
			var imageFirst = relation is TextImageRelation.ImageBeforeText or TextImageRelation.ImageAboveText;
			var (start, end) = beside ? (area.Left, area.Right) : (area.Top, area.Bottom);
			var (imageLength, textLength) = beside ? (imageSize.Width, textSize.Width) : (imageSize.Height, textSize.Height);
			var (before, after) = beside ? (AnyLeft, AnyRight) : (AnyTop, AnyBottom);
			// Something aligned to its own edge takes no more than its size there. Otherwise both stand together in the middle.
			var split = (imageAlign & (imageFirst ? before : after)) != 0 ? (imageFirst ? start + imageLength : end - imageLength)
				: (textAlign & (imageFirst ? after : before)) != 0 ? (imageFirst ? end - textLength : start + textLength)
				: start + Math.Max(0, (end - start - imageLength - textLength) / 2) + (imageFirst ? imageLength : textLength);
			var first = beside ? Rectangle.FromLTRB(start, area.Top, split, area.Bottom) : Rectangle.FromLTRB(area.Left, start, area.Right, split);
			var second = beside ? Rectangle.FromLTRB(split, area.Top, end, area.Bottom) : Rectangle.FromLTRB(area.Left, split, area.Right, end);
			(imageArea, textArea) = imageFirst ? (first, second) : (second, first);
		}
		if (!imageSize.IsEmpty) Draw(graphics, image, Align(imageSize, imageArea, imageAlign), area);
		if (!textSize.IsEmpty) {
			var place = Align(textSize, textArea, textAlign);
			graphics.DrawString(text, font, brush, new PointF(Math.Max(area.X, place.X), Math.Max(area.Y, place.Y)));
		}
	}

	public static Image? ImageOf(ImageList? list, string? key, int index)
	{
		if (list == null) return null;
		if (!String.IsNullOrEmpty(key)) index = list.Images.IndexOfKey(key);
		return index >= 0 && index < list.Images.Count ? list.Images[index] : null;
	}

	/// <summary>The items of a tool, menu or status strip where the strip has placed them; false when it has none.</summary>
	public static bool PaintItems(ToolStrip strip, Graphics graphics, Pen border, Brush foreground)
	{
		// The designer's own items, such as the one for a new item, belong to no form.
		var items = strip.Items.Cast<ToolStripItem>().Where(item => item.Site != null).ToList();
		foreach (var item in items) {
			if (!item.Available || item.Bounds is not { Width: > 0, Height: > 0 } bounds) continue;
			var state = graphics.Save();
			graphics.TranslateTransform(bounds.X, bounds.Y);
			PaintItem(strip, item, graphics, border, foreground, new Rectangle(Point.Empty, bounds.Size));
			graphics.Restore(state);
		}
		return items.Count > 0;
	}

	static void PaintItem(ToolStrip strip, ToolStripItem item, Graphics graphics, Pen border, Brush foreground, Rectangle bounds)
	{
		var font = item.Font ?? strip.Font;
		if (item is ToolStripSeparator) {
			if (bounds.Width <= bounds.Height) graphics.DrawLine(border, bounds.Width / 2, 3, bounds.Width / 2, Math.Max(3, bounds.Height - 4));
			else graphics.DrawLine(border, 3, bounds.Height / 2, Math.Max(3, bounds.Width - 4), bounds.Height / 2);
			return;
		}
		if (item is ToolStripControlHost) {
			graphics.FillRectangle(Brushes.White, bounds);
			graphics.DrawRectangle(border, 0, 0, bounds.Width - 1, bounds.Height - 1);
			graphics.DrawString(item.Text ?? "", font, foreground, new PointF(2, Math.Max(0, (bounds.Height - font.Height) / 2f)));
			return;
		}
		PaintBackground(item.BackgroundImage, item.BackgroundImageLayout, graphics, bounds);
		var area = Rectangle.Inflate(bounds, -2, -1);
		if (item is ToolStripDropDownButton or ToolStripSplitButton) {
			area.Width = Math.Max(0, area.Width - 9);
			var middle = bounds.Height / 2;
			for (var row = 0; row < 3; row++)
				graphics.DrawLine(border, area.Right + 1 + row, middle - 1 + row, area.Right + 6 - row, middle - 1 + row);
		}
		var image = item.DisplayStyle is ToolStripItemDisplayStyle.Image or ToolStripItemDisplayStyle.ImageAndText ? item.Image : null;
		var text = item.DisplayStyle is ToolStripItemDisplayStyle.Text or ToolStripItemDisplayStyle.ImageAndText ? WithoutMnemonic(item.Text) : "";
		if (HasPixels(image))
			PaintImageAndText(graphics, area, image!, item.ImageScaling == ToolStripItemImageScaling.SizeToFit ? strip.ImageScalingSize : image!.Size,
				text, font, foreground, item.TextImageRelation, item.ImageAlign, item.TextAlign);
		else if (text.Length > 0) {
			var place = Align(Size.Ceiling(graphics.MeasureString(text, font)), area, item.TextAlign);
			graphics.DrawString(text, font, foreground, new PointF(Math.Max(area.X, place.X), place.Y));
		}
	}
}
