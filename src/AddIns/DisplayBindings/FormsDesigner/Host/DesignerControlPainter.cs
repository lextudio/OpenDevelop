using System.Drawing;
using System.Drawing.Drawing2D;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Draws the standard controls that are more than a box with a text, for the LibreWinForms host, whose frame is painted by
/// hand (see <c>DesignerHostService.PaintStandardControl</c>).</summary>
static class DesignerControlPainter
{
	const int MarkSize = 12;

	/// <summary>The children to paint, the one at the back first: WinForms has the front one at index 0. Only the selected page of a
	/// TabControl is there to be seen. The box and the buttons inside a NumericUpDown are drawn with it.</summary>
	public static IEnumerable<Control> BackToFront(Control parent) => parent is UpDownBase ? [] : parent.Controls.Cast<Control>().Reverse()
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

	public static ContentAlignment Aligned(HorizontalAlignment alignment, bool top) => (alignment, top) switch {
		(HorizontalAlignment.Center, true) => ContentAlignment.TopCenter,
		(HorizontalAlignment.Right, true) => ContentAlignment.TopRight,
		(_, true) => ContentAlignment.TopLeft,
		(HorizontalAlignment.Center, _) => ContentAlignment.MiddleCenter,
		(HorizontalAlignment.Right, _) => ContentAlignment.MiddleRight,
		_ => ContentAlignment.MiddleLeft
	};

	/// <summary>Reaches the protected OnPaint of another control.</summary>
	sealed class Painter : Control
	{
		public void Paint(Control control, PaintEventArgs e) => InvokePaint(control, e);
	}

	static Painter? painter;

	/// <summary>Lets a control draw itself, as in the running program. False when its code fails; what it drew until then stays.</summary>
	public static bool PaintItself(Control control, Graphics graphics, Rectangle bounds)
	{
		var state = graphics.Save();
		try {
			using var e = new PaintEventArgs(graphics, bounds);
			(painter ??= new Painter()).Paint(control, e);
			return true;
		} catch (Exception) {
			return false;
		} finally {
			graphics.Restore(state);
		}
	}

	static void Frame(Graphics graphics, Pen border, Rectangle bounds)
		=> graphics.DrawRectangle(border, bounds.X, bounds.Y, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));

	/// <summary>The same border for every list, also in place of the sunken one that a list with columns has drawn.</summary>
	public static void PaintListBorder(ListBox list, Graphics graphics, Color back, Pen border, Rectangle bounds)
	{
		if (list.BorderStyle == BorderStyle.None) return;
		using var inner = new Pen(back, 1);
		if (list.BorderStyle == BorderStyle.Fixed3D) Frame(graphics, inner, Rectangle.Inflate(bounds, -1, -1));
		Frame(graphics, border, bounds);
	}

	/// <summary>A small triangle that points down, or up, left or right.</summary>
	static void Arrow(Graphics graphics, Pen pen, int x, int y, int dx, int dy)
	{
		for (var i = 0; i < 4; i++)
			if (dx == 0) graphics.DrawLine(pen, x - 3 + i, y + (i - 1) * dy, x + 3 - i, y + (i - 1) * dy);
			else graphics.DrawLine(pen, x + (i - 1) * dx, y - 3 + i, x + (i - 1) * dx, y + 3 - i);
	}

	/// <summary>The mark of a check box or an option button, and the place that is left for its text and image.</summary>
	public static Rectangle Mark(ButtonBase button, Graphics graphics, Pen border, Rectangle bounds)
	{
		var (align, state) = button switch {
			CheckBox check => (check.CheckAlign, check.CheckState),
			RadioButton option => (option.CheckAlign, option.Checked ? CheckState.Checked : CheckState.Unchecked),
			_ => (ContentAlignment.MiddleLeft, CheckState.Unchecked)
		};
		var right = align is ContentAlignment.TopRight or ContentAlignment.MiddleRight or ContentAlignment.BottomRight;
		var center = align is ContentAlignment.TopCenter or ContentAlignment.MiddleCenter or ContentAlignment.BottomCenter;
		var top = align is ContentAlignment.TopLeft or ContentAlignment.TopCenter or ContentAlignment.TopRight;
		var bottom = align is ContentAlignment.BottomLeft or ContentAlignment.BottomCenter or ContentAlignment.BottomRight;
		var x = right ? bounds.Width - MarkSize - 2 : center ? (bounds.Width - MarkSize) / 2 : 1;
		var y = Math.Max(1, top ? 1 : bottom ? bounds.Height - MarkSize - 2 : (bounds.Height - 13) / 2);
		if (button is RadioButton) {
			graphics.FillEllipse(Brushes.White, x, y, MarkSize, MarkSize);
			graphics.DrawEllipse(border, x, y, MarkSize, MarkSize);
			if (state == CheckState.Checked) graphics.FillEllipse(Brushes.Black, x + 3, y + 3, MarkSize - 6, MarkSize - 6);
		} else {
			graphics.FillRectangle(Brushes.White, x, y, MarkSize, MarkSize);
			graphics.DrawRectangle(border, x, y, MarkSize, MarkSize);
			if (state == CheckState.Indeterminate) graphics.FillRectangle(Brushes.Black, x + 3, y + 3, MarkSize - 5, MarkSize - 5);
			else if (state == CheckState.Checked)
				for (var i = 0; i < 2; i++) {
					graphics.DrawLine(Pens.Black, x + 2, y + 5 + i, x + 5, y + 8 + i);
					graphics.DrawLine(Pens.Black, x + 5, y + 8 + i, x + 10, y + 3 + i);
				}
		}
		if (center) return top ? Rectangle.FromLTRB(0, y + MarkSize + 2, bounds.Width, bounds.Height)
			: bottom ? new Rectangle(0, 0, bounds.Width, Math.Max(0, y - 2)) : bounds;
		return right ? new Rectangle(0, 0, Math.Max(0, x - 3), bounds.Height) : new Rectangle(17, 0, Math.Max(0, bounds.Width - 17), bounds.Height);
	}

	public static void PaintTextBox(TextBoxBase box, Graphics graphics, Font font, Brush background, Brush foreground, Pen border, Rectangle bounds)
	{
		graphics.FillRectangle(background, bounds);
		if (box.BorderStyle != BorderStyle.None) Frame(graphics, border, bounds);
		var text = box.Text ?? "";
		if (box is TextBox { Multiline: false } secret && (secret.UseSystemPasswordChar || secret.PasswordChar != '\0'))
			text = new string(secret.UseSystemPasswordChar ? '\u25CF' : secret.PasswordChar, text.Length);
		var alignment = Aligned(box is TextBox plain ? plain.TextAlign : box is MaskedTextBox masked ? masked.TextAlign : HorizontalAlignment.Left, box.Multiline);
		Text(graphics, text, font, foreground, Rectangle.Inflate(bounds, -3, -2), alignment, box is { Multiline: true, WordWrap: true });
	}

	/// <summary>The controls with a value in a box and buttons to change it.</summary>
	public static void PaintValueBox(Control control, Graphics graphics, Font font, Brush background, Brush foreground, Pen border, Rectangle bounds)
	{
		graphics.FillRectangle(background, bounds);
		// A list that is always open has no button, and its value stands above the list.
		if (control is ComboBox { DropDownStyle: ComboBoxStyle.Simple } open) {
			var edit = new Rectangle(0, 0, bounds.Width, Math.Min(bounds.Height, font.Height + 8));
			Frame(graphics, border, edit);
			if (bounds.Height > edit.Height + 4) Frame(graphics, border, Rectangle.FromLTRB(0, edit.Bottom, bounds.Width, bounds.Height));
			Text(graphics, open.Text ?? "", font, foreground, Rectangle.Inflate(edit, -3, -1), ContentAlignment.MiddleLeft, wrap: false);
			return;
		}
		Frame(graphics, border, bounds);
		var width = Math.Min(18, bounds.Width);
		var button = new Rectangle(bounds.Width - width, 1, width - 1, Math.Max(0, bounds.Height - 2));
		using (var face = new SolidBrush(SystemColors.Control)) graphics.FillRectangle(face, button);
		graphics.DrawLine(border, button.X, 1, button.X, bounds.Height - 2);
		var (x, middle) = (button.X + width / 2, bounds.Height / 2);
		if (control is UpDownBase) {
			graphics.DrawLine(border, button.X, middle, button.Right, middle);
			Arrow(graphics, Pens.Black, x, middle - Math.Max(4, bounds.Height / 4), 0, -1);
			Arrow(graphics, Pens.Black, x, middle + Math.Max(4, bounds.Height / 4), 0, 1);
		} else Arrow(graphics, Pens.Black, x, middle, 0, 1);
		var alignment = control is UpDownBase number ? Aligned(number.TextAlign, top: false) : ContentAlignment.MiddleLeft;
		Text(graphics, control.Text ?? "", font, foreground, new Rectangle(3, 1, Math.Max(0, button.X - 4), Math.Max(0, bounds.Height - 2)), alignment, wrap: false);
	}

	public static void PaintTrackBar(TrackBar track, Graphics graphics, Pen border, Rectangle bounds)
	{
		var upright = track.Orientation == Orientation.Vertical;
		var length = Math.Max(1, (upright ? bounds.Height : bounds.Width) - 24);
		var range = Math.Max(1, track.Maximum - track.Minimum);
		var at = 12 + (int)((long)length * (track.Value - track.Minimum) / range);
		if (upright) {
			graphics.DrawRectangle(border, 14, 12, 3, length);
			graphics.FillRectangle(SystemBrushes.Highlight, 6, bounds.Height - at - 5, 19, 10);
		} else {
			graphics.DrawRectangle(border, 12, 14, length, 3);
			graphics.FillRectangle(SystemBrushes.Highlight, at - 5, 6, 10, 19);
		}
		if (track.TickStyle == TickStyle.None) return;
		var step = Math.Max(1, Math.Max(track.TickFrequency, range / Math.Max(1, length / 3)));
		for (long value = 0; value <= range; value += step) {
			var tick = 12 + (int)(length * value / range);
			if (upright) graphics.DrawLine(border, 28, bounds.Height - tick, 32, bounds.Height - tick);
			else graphics.DrawLine(border, tick, 28, tick, 32);
		}
	}

	public static void PaintScrollBar(ScrollBar bar, Graphics graphics, Pen border, Rectangle bounds)
	{
		var upright = bar is VScrollBar;
		var (length, end) = (upright ? bounds.Height : bounds.Width, Math.Min(17, (upright ? bounds.Height : bounds.Width) / 2));
		Frame(graphics, border, bounds);
		Arrow(graphics, Pens.Black, upright ? bounds.Width / 2 : end / 2, upright ? end / 2 : bounds.Height / 2, upright ? 0 : -1, upright ? -1 : 0);
		Arrow(graphics, Pens.Black, upright ? bounds.Width / 2 : length - end / 2, upright ? length - end / 2 : bounds.Height / 2, upright ? 0 : 1, upright ? 1 : 0);
		var room = length - 2 * end;
		if (room < 10) return;
		var range = Math.Max(1L, (long)bar.Maximum - bar.Minimum + 1);
		var thumb = (int)Math.Clamp(room * (long)bar.LargeChange / range, 8, room);
		var at = end + (int)((room - thumb) * ((long)bar.Value - bar.Minimum) / Math.Max(1L, range - bar.LargeChange));
		at = Math.Clamp(at, end, end + room - thumb);
		graphics.FillRectangle(SystemBrushes.ControlDark, upright ? new Rectangle(3, at, Math.Max(1, bounds.Width - 6), thumb) : new Rectangle(at, 3, thumb, Math.Max(1, bounds.Height - 6)));
	}

	public static void PaintLabel(Label label, string text, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds)
	{
		if (label.BorderStyle != BorderStyle.None) Frame(graphics, border, bounds);
		var place = new Rectangle(label.Padding.Left, label.Padding.Top, bounds.Width - label.Padding.Horizontal, bounds.Height - label.Padding.Vertical);
		// The size of such a label comes from its text, measured in another way: it must not break here.
		var wrap = !label.AutoSize || label.MaximumSize.Width > 0;
		if (label is not LinkLabel link) {
			Text(graphics, text, font, foreground, place, label.TextAlign, wrap);
			return;
		}
		using var brush = new SolidBrush(link.LinkColor);
		using var underlined = link.LinkBehavior is LinkBehavior.NeverUnderline or LinkBehavior.HoverUnderline ? null : new Font(font, font.Style | FontStyle.Underline);
		Text(graphics, text, underlined ?? font, brush, place, label.TextAlign, wrap);
	}
}
