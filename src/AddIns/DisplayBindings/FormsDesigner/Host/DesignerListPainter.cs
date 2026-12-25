using System.Drawing;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Draws the contents of the list controls for the LibreWinForms host, whose frame is painted by hand (see
/// <c>DesignerHostService.PaintStandardControl</c>). Each method says whether there was anything to draw.</summary>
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

	static int Picture(Graphics graphics, ImageList? list, string? key, int index, int x, int y, int height)
	{
		if (list == null) return 0;
		if (DesignerImagePainter.ImageOf(list, key, index) is { } image)
			using (image) graphics.DrawImage(image, new Rectangle(x, y + Math.Max(0, (height - list.ImageSize.Height) / 2), list.ImageSize.Width, list.ImageSize.Height));
		// The text of an entry without an image lines up with the others.
		return list.ImageSize.Width + 3;
	}

	static void Check(Graphics graphics, Pen border, bool isChecked, int x, int y)
	{
		graphics.FillRectangle(Brushes.White, x, y, 12, 12);
		graphics.DrawRectangle(border, x, y, 12, 12);
		if (!isChecked) return;
		graphics.DrawLine(Pens.Black, x + 3, y + 6, x + 5, y + 9);
		graphics.DrawLine(Pens.Black, x + 5, y + 9, x + 10, y + 3);
	}

	public static bool PaintTree(TreeView tree, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds)
	{
		if (tree.Nodes.Count == 0) return false;
		var (row, rowHeight, indent) = (0, Math.Max(tree.ItemHeight, font.Height + 1), Math.Max(8, tree.Indent));
		var lead = tree.ShowRootLines && (tree.ShowLines || tree.ShowPlusMinus) ? indent : 0;
		void Paint(TreeNodeCollection nodes, int level)
		{
			foreach (TreeNode node in nodes) {
				var y = 2 + row * rowHeight;
				if (y >= bounds.Height) return;
				row++;
				var x = 3 + level * indent + lead;
				var (middle, sign) = (y + rowHeight / 2, x - indent / 2);
				if (x > 3 && tree.ShowLines) graphics.DrawLine(border, sign, middle, x - 1, middle);
				if (x > 3 && tree.ShowPlusMinus && node.Nodes.Count > 0) {
					graphics.FillRectangle(Brushes.White, sign - 4, middle - 4, 8, 8);
					graphics.DrawRectangle(border, sign - 4, middle - 4, 8, 8);
					graphics.DrawLine(Pens.Black, sign - 2, middle, sign + 2, middle);
					if (!node.IsExpanded) graphics.DrawLine(Pens.Black, sign, middle - 2, sign, middle + 2);
				}
				if (tree.CheckBoxes) {
					Check(graphics, border, node.Checked, x, y + Math.Max(0, (rowHeight - 12) / 2));
					x += 16;
				}
				var own = !String.IsNullOrEmpty(node.ImageKey) || node.ImageIndex >= 0;
				x += Picture(graphics, tree.ImageList, own ? node.ImageKey : tree.ImageKey, own ? node.ImageIndex : tree.ImageIndex, x, y, rowHeight);
				var place = new Rectangle(x, y, bounds.Width - x - 1, rowHeight);
				if (node.ForeColor.IsEmpty) Text(graphics, node.Text, node.NodeFont ?? font, foreground, place);
				else using (var brush = new SolidBrush(node.ForeColor)) Text(graphics, node.Text, node.NodeFont ?? font, brush, place);
				if (node.IsExpanded) Paint(node.Nodes, level + 1);
			}
		}
		Clipped(graphics, Rectangle.Inflate(bounds, -1, -1), () => Paint(tree.Nodes, 0));
		return true;
	}

	public static bool PaintListView(ListView list, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds)
	{
		// The items of a virtual list belong to the running program.
		var items = list.VirtualMode ? [] : list.Items.Cast<ListViewItem>().ToList();
		if (items.Count == 0 && (list.View != View.Details || list.Columns.Count == 0)) return false;
		Clipped(graphics, Rectangle.Inflate(bounds, -1, -1), () => {
			if (list.View == View.Details) PaintDetails(list, items, graphics, font, foreground, border, bounds);
			else if (list.View is View.LargeIcon) PaintIcons(list, items, graphics, font, foreground, bounds);
			else PaintNames(list, items, graphics, font, foreground, border, bounds);
		});
		return true;
	}

	static int RowHeight(ListView list, Font font) => Math.Max(font.Height + 4, (list.SmallImageList?.ImageSize.Height ?? 0) + 1);

	static void PaintDetails(ListView list, List<ListViewItem> items, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds)
	{
		var columns = list.Columns.Cast<ColumnHeader>().OrderBy(column => column.DisplayIndex)
			// -1 and -2 ask for the width of the contents.
			.Select(column => (column.Index, column.Text, column.TextAlign, Width: column.Width >= 0 ? column.Width : (int)graphics.MeasureString(column.Text ?? "", font).Width + 12)).ToList();
		var (rowHeight, top) = (RowHeight(list, font), 1);
		if (list.HeaderStyle != ColumnHeaderStyle.None && columns.Count > 0) {
			var left = 1;
			foreach (var column in columns) {
				Text(graphics, column.Text, font, foreground, new Rectangle(left + 4, top, column.Width - 8, rowHeight + 2), column.TextAlign);
				left += column.Width;
				graphics.DrawLine(border, left - 1, top + 2, left - 1, top + rowHeight);
			}
			top += rowHeight + 3;
			graphics.DrawLine(border, 1, top - 1, bounds.Width - 2, top - 1);
		}
		foreach (var item in items) {
			if (top >= bounds.Height) return;
			var left = 1;
			foreach (var column in columns) {
				var x = left + 4;
				if (column.Index == 0) {
					if (list.CheckBoxes) {
						Check(graphics, border, item.Checked, x, top + (rowHeight - 12) / 2);
						x += 16;
					}
					x += Picture(graphics, list.SmallImageList, item.ImageKey, item.ImageIndex, x, top, rowHeight);
				}
				if (column.Index < item.SubItems.Count)
					Text(graphics, item.SubItems[column.Index].Text, item.Font ?? font, foreground, new Rectangle(x, top, left + column.Width - 4 - x, rowHeight), column.TextAlign);
				left += column.Width;
				if (list.GridLines) graphics.DrawLine(border, left - 1, top, left - 1, top + rowHeight - 1);
			}
			top += rowHeight;
			if (list.GridLines) graphics.DrawLine(border, 1, top - 1, bounds.Width - 2, top - 1);
		}
	}

	/// <summary>Icons with the text below them, row by row.</summary>
	static void PaintIcons(ListView list, List<ListViewItem> items, Graphics graphics, Font font, Brush foreground, Rectangle bounds)
	{
		var image = list.LargeImageList?.ImageSize ?? new Size(32, 32);
		var cell = new Size(Math.Max(75, image.Width + 40), image.Height + font.Height + 14);
		var across = Math.Max(1, (bounds.Width - 2) / cell.Width);
		for (var i = 0; i < items.Count; i++) {
			var (x, y) = (1 + i % across * cell.Width, 3 + i / across * cell.Height);
			if (y >= bounds.Height) return;
			Picture(graphics, list.LargeImageList, items[i].ImageKey, items[i].ImageIndex, x + (cell.Width - image.Width) / 2, y, image.Height);
			Text(graphics, items[i].Text, items[i].Font ?? font, foreground, new Rectangle(x, y + image.Height + 3, cell.Width, font.Height + 4), HorizontalAlignment.Center);
		}
	}

	/// <summary>Small icons with the text beside them: List goes down and then to the next column, SmallIcon and Tile go across.</summary>
	static void PaintNames(ListView list, List<ListViewItem> items, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds)
	{
		var images = list.View == View.Tile ? list.LargeImageList : list.SmallImageList;
		var height = Math.Max(RowHeight(list, font), (images?.ImageSize.Height ?? 0) + 2);
		var width = items.Max(item => (int)graphics.MeasureString(item.Text ?? "", item.Font ?? font).Width) + (images == null ? 0 : images.ImageSize.Width + 3) + (list.CheckBoxes ? 16 : 0) + 12;
		var (down, across) = (Math.Max(1, (bounds.Height - 4) / height), Math.Max(1, (bounds.Width - 2) / width));
		for (var i = 0; i < items.Count; i++) {
			var (column, row) = list.View == View.List ? (i / down, i % down) : (i % across, i / across);
			var (x, y) = (3 + column * width, 2 + row * height);
			if (x >= bounds.Width || y >= bounds.Height) return;
			if (list.CheckBoxes) {
				Check(graphics, border, items[i].Checked, x, y + (height - 12) / 2);
				x += 16;
			}
			x += Picture(graphics, images, items[i].ImageKey, items[i].ImageIndex, x, y, height);
			Text(graphics, items[i].Text, items[i].Font ?? font, foreground, new Rectangle(x, y, 3 + (column + 1) * width - x, height));
		}
	}

	public static void PaintListBox(ListBox list, Graphics graphics, Font font, Brush foreground, Pen border, Rectangle bounds) => Clipped(graphics, Rectangle.Inflate(bounds, -1, -1), () => {
		var height = Math.Max(font.Height + (list is CheckedListBox ? 3 : 0), list.DrawMode == DrawMode.Normal ? 0 : list.ItemHeight);
		for (var i = 0; i < list.Items.Count && 2 + i * height < bounds.Height; i++) {
			var (x, y) = (2, 2 + i * height);
			if (list is CheckedListBox boxes) {
				Check(graphics, border, boxes.GetItemChecked(i), x + 1, y + (height - 12) / 2);
				x += 17;
			}
			Text(graphics, list.GetItemText(list.Items[i]), font, foreground, new Rectangle(x, y, bounds.Width - x - 1, height));
		}
	});

	/// <summary>The headers of the columns. A form in the designer has no rows.</summary>
	public static bool PaintGrid(DataGridView grid, Graphics graphics, Font font, Brush foreground, Brush header, Pen border, Rectangle bounds)
	{
		var columns = grid.Columns.Cast<DataGridViewColumn>().Where(column => column.Visible).OrderBy(column => column.DisplayIndex).ToList();
		if (columns.Count == 0) return false;
		using (var area = new SolidBrush(grid.BackgroundColor)) graphics.FillRectangle(area, bounds);
		if (grid.ColumnHeadersVisible)
			Clipped(graphics, Rectangle.Inflate(bounds, -1, -1), () => {
				var (left, height) = (1, grid.ColumnHeadersHeight);
				if (grid.RowHeadersVisible) {
					graphics.FillRectangle(header, left, 1, grid.RowHeadersWidth, height);
					graphics.DrawRectangle(border, left, 1, grid.RowHeadersWidth - 1, height - 1);
					left += grid.RowHeadersWidth;
				}
				foreach (var column in columns) {
					if (left >= bounds.Width) return;
					graphics.FillRectangle(header, left, 1, column.Width, height);
					graphics.DrawRectangle(border, left, 1, column.Width - 1, height - 1);
					Text(graphics, column.HeaderText, font, foreground, new Rectangle(left + 4, 1, column.Width - 8, height));
					left += column.Width;
				}
			});
		graphics.DrawRectangle(border, 0, 0, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
		return true;
	}
}
