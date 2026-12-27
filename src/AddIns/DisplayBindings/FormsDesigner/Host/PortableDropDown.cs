#if !MICROSOFT_WINFORMS
using System.ComponentModel;
using System.Drawing;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>The open menus of the design surface on LibreWinForms. The framework's designers open the dropdown of a selected item as
/// a window of its own, which this host has no use for: its frame is painted by hand. So the places of the items are worked out
/// here, for the picture, for the bounds that are reported and for the hit test alike.</summary>
static class PortableDropDown
{
	const int TextLeft = 28;
	const int TypeHereHeight = 22;

	public sealed record Places(Size Size, Rectangle TypeHere, Dictionary<ToolStripItem, Rectangle> Items);

	/// <summary>The menus to show for the selection, outermost first, with the name of the item (or the ContextMenuStrip) each belongs to.</summary>
	public static List<(string OwnerElementId, ToolStripDropDown DropDown)> OpenFor(object? selected)
	{
		var open = new List<(string, ToolStripDropDown)>();
		if (selected is ContextMenuStrip { Site.Name: { } name } strip) return [(name, strip)];
		if (selected is not ToolStripItem { Site.Name: { } itemName } item) return open;
		if (item is ToolStripDropDownItem own) open.Add((itemName, own.DropDown));
		var parent = item.Owner as ToolStripDropDown;
		for (var depth = 0; parent != null && depth < 32; depth++) {
			// A menu with a name of its own, which may also be the dropdown of an item.
			if (parent.Site?.Name is { } stripName) {
				open.Add((stripName, parent));
				break;
			}
			if (parent.OwnerItem is not { Site.Name: { } ownerName } owner) break;
			open.Add((ownerName, parent));
			parent = owner.Owner as ToolStripDropDown;
		}
		open.Reverse();
		return open;
	}

	static string Shortcut(ToolStripItem item)
	{
		if (item is not ToolStripMenuItem { ShowShortcutKeys: true } menu) return "";
		if (!String.IsNullOrEmpty(menu.ShortcutKeyDisplayString)) return menu.ShortcutKeyDisplayString;
		return menu.ShortcutKeys == Keys.None ? "" : TypeDescriptor.GetConverter(typeof(Keys)).ConvertToString(menu.ShortcutKeys) ?? "";
	}

	public static Places Arrange(ToolStripDropDown dropDown)
	{
		// The designers' own items, such as a "Type Here" of their own, belong to no form.
		var items = dropDown.Items.Cast<ToolStripItem>().Where(item => item.Site != null && item.Available).ToList();
		var width = 120;
		foreach (var item in items) {
			var font = item.Font ?? dropDown.Font;
			var shortcut = Shortcut(item);
			width = Math.Max(width, TextLeft + TextRenderer.MeasureText(DesignerImagePainter.WithoutMnemonic(item.Text), font).Width + 24
				+ (shortcut.Length == 0 ? 0 : TextRenderer.MeasureText(shortcut, font).Width + 16));
		}
		var places = new Dictionary<ToolStripItem, Rectangle>();
		var top = 2;
		foreach (var item in items) {
			var height = item is ToolStripSeparator ? 6 : Math.Max(22, (item.Font ?? dropDown.Font).Height + 6);
			places[item] = new Rectangle(2, top, width, height);
			top += height;
		}
		return new Places(new Size(width + 4, top + TypeHereHeight + 2),
			// Beside the column of the images, as the text of the items.
			new Rectangle(TextLeft - 4, top, width - TextLeft + 6, TypeHereHeight), places);
	}

	/// <summary>Where an item stands in its strip or menu.</summary>
	public static Rectangle BoundsOf(ToolStripItem item)
		=> item.Owner is ToolStripDropDown dropDown ? Arrange(dropDown).Items.GetValueOrDefault(item) : item.Bounds;

	public static IComponent? HitTest(ToolStripDropDown dropDown, Point point)
		=> Arrange(dropDown).Items.FirstOrDefault(place => place.Value.Contains(point)).Key;

	/// <summary>The corner of a menu, given that of the strip or menu its item is in.</summary>
	public static Point Location(ToolStripDropDown dropDown, Func<Control, Point> surfaceLocation)
	{
		// A context menu stands in the corner of the surface.
		if (dropDown is ContextMenuStrip || dropDown.OwnerItem is not { Owner: { } strip } owner) return Point.Empty;
		var (corner, bounds) = (surfaceLocation(strip), BoundsOf(owner));
		return strip is ToolStripDropDown || strip.Orientation == Orientation.Vertical
			? new Point(corner.X + bounds.Right, corner.Y + bounds.Top - 2)
			: new Point(corner.X + bounds.Left, corner.Y + bounds.Bottom);
	}

	public static Bitmap Paint(ToolStripDropDown dropDown, Places places, int scale)
	{
		var bitmap = new Bitmap(places.Size.Width * scale, places.Size.Height * scale);
		using var graphics = Graphics.FromImage(bitmap);
		if (scale > 1) graphics.ScaleTransform(scale, scale);
		using var background = new SolidBrush(dropDown.BackColor.IsEmpty ? SystemColors.Menu : dropDown.BackColor);
		using var foreground = new SolidBrush(dropDown.ForeColor.IsEmpty ? SystemColors.MenuText : dropDown.ForeColor);
		using var border = new Pen(SystemColors.ControlDark, 1);
		graphics.FillRectangle(background, 0, 0, places.Size.Width, places.Size.Height);
		foreach (var (item, bounds) in places.Items) {
			var middle = bounds.Y + bounds.Height / 2;
			if (item is ToolStripSeparator) {
				graphics.DrawLine(border, bounds.X + TextLeft, middle, bounds.Right - 4, middle);
				continue;
			}
			var font = item.Font ?? dropDown.Font;
			var line = bounds.Y + Math.Max(0, (bounds.Height - font.Height) / 2);
			if (item.DisplayStyle is ToolStripItemDisplayStyle.Image or ToolStripItemDisplayStyle.ImageAndText && item.Image is { Width: > 0, Height: > 0 } image)
				graphics.DrawImage(image, new Rectangle(bounds.X + 5, middle - 8, 16, 16));
			else if (item is ToolStripMenuItem { Checked: true }) {
				graphics.DrawLine(Pens.Black, bounds.X + 8, middle, bounds.X + 11, middle + 4);
				graphics.DrawLine(Pens.Black, bounds.X + 11, middle + 4, bounds.X + 18, middle - 4);
			}
			if (item.DisplayStyle is ToolStripItemDisplayStyle.Text or ToolStripItemDisplayStyle.ImageAndText)
				graphics.DrawString(DesignerImagePainter.WithoutMnemonic(item.Text), font, foreground, new PointF(bounds.X + TextLeft, line));
			if (Shortcut(item) is { Length: > 0 } shortcut)
				graphics.DrawString(shortcut, font, foreground, new PointF(bounds.Right - 16 - graphics.MeasureString(shortcut, font).Width, line));
			if (item is ToolStripDropDownItem { HasDropDownItems: true })
				for (var column = 0; column < 4; column++)
					graphics.DrawLine(Pens.Black, bounds.Right - 10 + column, middle - 3 + column, bounds.Right - 10 + column, middle + 3 - column);
		}
		graphics.DrawString("Type Here", dropDown.Font, Brushes.Gray, new PointF(places.TypeHere.X + 6, places.TypeHere.Y + 3));
		graphics.DrawRectangle(border, 0, 0, places.Size.Width - 1, places.Size.Height - 1);
		return bitmap;
	}
}
#endif
