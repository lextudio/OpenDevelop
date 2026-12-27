using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Lets the controls draw themselves for the LibreWinForms host, and draws what they cannot (see
/// <c>DesignerHostService.PaintStandardControl</c>).</summary>
static class DesignerControlPainter
{
	/// <summary>The children to paint, the one at the back first: WinForms has the front one at index 0. Only the selected page of a
	/// TabControl is there to be seen. A control that belongs to the form is seen even when its Visible is false, but one that its parent made
	/// for itself, such as a scroll bar that a grid does not need, is not.</summary>
	public static IEnumerable<Control> BackToFront(Control parent) => parent.Controls.Cast<Control>().Reverse()
		.Where(child => child.Site != null || IsToBeShown(child))
		.Where(child => child is not TabPage page || parent is not TabControl tabs || tabs.SelectedTab == null || tabs.SelectedTab == page);

	/// <summary>The lines between the cells of a table, which only the designer shows.</summary>
	public static void PaintCells(TableLayoutPanel table, Graphics graphics)
	{
		using var line = new Pen(SystemColors.ControlDark, 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
		var area = table.DisplayRectangle;
		var x = table.RightToLeft == RightToLeft.Yes ? area.Right : area.Left;
		foreach (var width in table.GetColumnWidths().SkipLast(1)) {
			// In the middle of a pixel, or the line would be two pixels wide and pale.
			x += table.RightToLeft == RightToLeft.Yes ? -width : width;
			graphics.DrawLine(line, x + 0.5f, 0, x + 0.5f, table.Height - 1);
		}
		var y = area.Top;
		foreach (var height in table.GetRowHeights().SkipLast(1)) {
			y += height;
			graphics.DrawLine(line, 0, y + 0.5f, table.Width - 1, y + 0.5f);
		}
	}

	/// <summary>Text in lines, broken at the width of its place, and placed as a whole.</summary>
	public static void Text(Graphics graphics, string text, Font font, Brush brush, Rectangle place, ContentAlignment alignment, bool wrap = true)
	{
		if (text.Length == 0 || place.Width <= 0 || place.Height <= 0) return;
		var lines = new List<string>();
		foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n')) {
			var line = "";
			foreach (var word in wrap ? paragraph.Split(' ') : [paragraph]) {
				var longer = line.Length == 0 ? word : line + " " + word;
				if (line.Length > 0 && graphics.MeasureString(longer, font).Width > place.Width + 2) {
					lines.Add(line);
					line = word;
				} else line = longer;
			}
			lines.Add(line);
		}
		var lineHeight = font.Height;
		var top = alignment switch {
			ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight => place.Y,
			ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight => place.Bottom - lines.Count * lineHeight,
			_ => place.Y + (place.Height - lines.Count * lineHeight) / 2
		};
		// A text that is too high shows its beginning.
		top = Math.Max(place.Y, top);
		var state = graphics.Save();
		graphics.SetClip(place, CombineMode.Intersect);
		foreach (var line in lines) {
			if (top >= place.Bottom) break;
			var width = (int)Math.Ceiling(graphics.MeasureString(line, font).Width);
			var left = alignment switch {
				ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight => place.Right - width,
				ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter => place.X + (place.Width - width) / 2,
				_ => place.X
			};
			if (line.Length > 0) graphics.DrawString(line, font, brush, new PointF(Math.Max(place.X, left), top));
			top += lineHeight;
		}
		graphics.Restore(state);
	}

	/// <summary>Whether the control is visible as soon as its parents are: they never are, since the form is not shown.</summary>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DesiredVisibility")]
	static extern bool IsToBeShown(Control control);

	/// <summary>What LibreWinForms calls for each control of a window: the background, the border and OnPaint.</summary>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "PaintPortableClientAndFrame")]
	static extern void PaintClientAndFrame(Control control, Graphics graphics, Rectangle clip);

	/// <summary>The part of a control inside of its border, which is the place of its children.</summary>
	[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_PortableClientBoundsInWindow")]
	public static extern Rectangle ClientBounds(Control control);

	/// <summary>Lets a control draw itself, as in the running program, without its children. In place of one whose code fails, Windows
	/// Forms draws a red cross from the second time on.</summary>
	public static void PaintItself(Control control, Graphics graphics, Rectangle bounds)
	{
		var state = graphics.Save();
		try {
			try {
				PaintClientAndFrame(control, graphics, bounds);
			} catch (Exception) {
				graphics.Restore(state);
				state = graphics.Save();
				PaintClientAndFrame(control, graphics, bounds);
			}
		} catch (Exception) {
			// Nothing in one control keeps the others from being drawn.
		} finally {
			graphics.Restore(state);
		}
	}

	/// <summary>Draws the border that LibreWinForms leaves out, and a line around what has no border and would not be seen on the form.</summary>
	public static void PaintOutline(Control control, Graphics graphics, Pen border, Rectangle bounds)
	{
		// A page is seen by the frame of its TabControl, which draws nothing as long as it has no pages.
		if (control is UpDownBase { BorderStyle: not BorderStyle.None } or PictureBox { BorderStyle: BorderStyle.None } or Panel { BorderStyle: BorderStyle.None } and not TabPage or TabControl { TabCount: 0 })
			Frame(graphics, border, bounds);
	}

	static void Frame(Graphics graphics, Pen border, Rectangle bounds)
		=> graphics.DrawRectangle(border, bounds.X, bounds.Y, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));

	public static void PaintListBorder(ListBox list, Graphics graphics, Color back, Pen border, Rectangle bounds)
	{
		if (list.BorderStyle == BorderStyle.None) return;
		using var inner = new Pen(back, 1);
		if (list.BorderStyle == BorderStyle.Fixed3D) Frame(graphics, inner, Rectangle.Inflate(bounds, -1, -1));
		Frame(graphics, border, bounds);
	}

	/// <summary>A combo box whose list is always open. It has no button, and its value stands above the list.</summary>
	public static void PaintOpenList(ComboBox box, Graphics graphics, Font font, Brush background, Brush foreground, Pen border, Rectangle bounds)
	{
		graphics.FillRectangle(background, bounds);
		var edit = new Rectangle(0, 0, bounds.Width, Math.Min(bounds.Height, font.Height + 8));
		Frame(graphics, border, edit);
		if (bounds.Height > edit.Height + 4) Frame(graphics, border, Rectangle.FromLTRB(0, edit.Bottom, bounds.Width, bounds.Height));
		Text(graphics, box.Text ?? "", font, foreground, Rectangle.Inflate(edit, -3, -1), ContentAlignment.MiddleLeft, wrap: false);
	}

	public static void PaintLink(LinkLabel link, Graphics graphics, Font font, Pen border, Rectangle bounds)
	{
		if (link.BorderStyle != BorderStyle.None) Frame(graphics, border, bounds);
		var place = new Rectangle(link.Padding.Left, link.Padding.Top, bounds.Width - link.Padding.Horizontal, bounds.Height - link.Padding.Vertical);
		// Where the running program has it.
		if (!link.UseCompatibleTextRendering) place = Rectangle.FromLTRB(place.Left + 3, place.Top, place.Right, place.Bottom);
		// The size of such a label comes from its text, measured in another way: it must not break here.
		var wrap = !link.AutoSize || link.MaximumSize.Width > 0;
		var text = link.UseMnemonic ? DesignerImagePainter.WithoutMnemonic(link.Text) : link.Text ?? "";
		using var brush = new SolidBrush(link.LinkColor);
		using var underlined = link.LinkBehavior is LinkBehavior.NeverUnderline or LinkBehavior.HoverUnderline ? null : new Font(font, font.Style | FontStyle.Underline);
		Text(graphics, text, underlined ?? font, brush, place, link.TextAlign, wrap);
	}
}
