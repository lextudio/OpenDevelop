using System.Buffers.Binary;
using System.IO.Compression;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.FormsDesigner.OutOfProcess;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

/// <summary>The images of the controls in the frame of the design surface, counted in pixels.</summary>
public sealed class ImageDrawingTests
{
	// 40 x 20 pixels, the left half red and the right half blue.
	const string Png = "iVBORw0KGgoAAAANSUhEUgAAACgAAAAUCAYAAAD/Rn+7AAAALElEQVR42u3OsQ0AAAzCMP5/mj7BVHnIGjlNumy8awABAQEBAQEBAQEBPwMPbG46G0q0eUoAAAAASUVORK5CYII=";

	[Fact]
	public async Task PictureBox_DrawsItsImageAsTheSizeModeSays_AndStaysInsideTheControl()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		string Box(string name, string mode, int x, int y, int width, int height) => Control("PictureBox", name, x, y, width, height,
			$"Image = {Image}", $"SizeMode = System.Windows.Forms.PictureBoxSizeMode.{mode}");
		var frame = await OpenAsync(client, Box("normal", "Normal", 10, 10, 80, 60) + Box("stretched", "StretchImage", 110, 10, 80, 60) + Box("auto", "AutoSize", 210, 10, 80, 60)
			+ Box("centered", "CenterImage", 10, 90, 80, 60) + Box("zoomed", "Zoom", 110, 90, 80, 60) + Box("small", "Normal", 210, 90, 10, 8), "", timeout.Token);

		frame.AssertImage("normal", 0, 0, 40, 20);
		frame.AssertImage("stretched", 0, 0, 80, 60);
		frame.AssertImage("auto", 0, 0, 40, 20);
		frame.AssertImage("centered", 20, 20, 60, 40);
		frame.AssertImage("zoomed", 0, 10, 80, 50);
		var small = frame.Area("small", true);
		Assert.True(small.Count is > 0 and <= 80 && small is { X: >= 0, Y: >= 0, Right: <= 10, Bottom: <= 8 }, small.ToString());
		Assert.Equal(0, frame.Area("small", false).Count);
	}

	/// <summary>The form is never shown, and a text box that belongs to Windows draws itself there only with visual styles.</summary>
	[Fact]
	public async Task TextBoxes_AreDrawnWithTheirText()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		const string red = "BackColor = System.Drawing.Color.Red";
		var frame = await OpenAsync(client, Control("TextBox", "typed", 10, 10, 120, 24, red, "Text = \"HHHH\"")
			+ Control("MaskedTextBox", "masked", 10, 50, 120, 24, red, "Text = \"HHHH\"")
			+ Control("NumericUpDown", "number", 10, 90, 120, 24, red, "Value = new decimal(new int[] { 88, 0, 0, 0 })"), "", timeout.Token);

		foreach (var name in new[] { "typed", "masked", "number" }) {
			var background = frame.Area(name, true).Count;
			Assert.True(background > 120 * 24 / 2, $"{name}: {background} pixels of its background");
			Assert.True(frame.Dark(name) > 10, $"{name}: {frame.Dark(name)} pixels of its text");
		}
	}

	[Fact]
	public async Task ControlsDrawThemselves_WithTheirOwnColoursAndWithoutTheBarsTheyDoNotNeed()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Control("Button", "flat", 10, 10, 100, 28, "FlatStyle = System.Windows.Forms.FlatStyle.Flat",
				"FlatAppearance.BorderSize = 3", "FlatAppearance.BorderColor = System.Drawing.Color.Red")
			+ "        this.column = new System.Windows.Forms.DataGridViewTextBoxColumn();\n"
			+ Control("DataGridView", "grid", 10, 50, 240, 120, "BackgroundColor = System.Drawing.Color.Blue", "DefaultCellStyle.BackColor = System.Drawing.Color.Red",
				"Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] { this.column })"), "    private System.Windows.Forms.DataGridViewTextBoxColumn column;\n", timeout.Token);

		// Three pixels all around.
		Assert.Equal((0, 0, 100, 28, 100 * 28 - 94 * 22), frame.Area("flat", true));
		// The row for a new entry has the colour of the cells. Beside and below it is nothing but the background: no scroll bar.
		Assert.True(frame.Area("grid", true).Count > 1000, frame.Area("grid", true).ToString());
		Assert.Equal(80 * 110, frame.Area(new System.Drawing.Rectangle(10 + 155, 50 + 5, 80, 110), false).Count);
	}

	[Fact]
	public async Task ControlsOfTheProjectDrawThemselves_AndOneThatFailsLeavesTheOthers()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		static string Own(string type, string name, int x) => Control("UserControl", name, x, 10, 80, 60).Replace("System.Windows.Forms.UserControl", "FormsDesigner.CustomControlFixture." + type);
		var frame = await OpenAsync(client, Own("FailingPanel", "failing", 10) + Own("PaintedPanel", "painted", 110)
			+ Control("Label", "after", 10, 100, 80, 40, "BackColor = System.Drawing.Color.Red"), "", timeout.Token, project: FormsDesignerHostClientTests.CustomControlFixtureDll());

		AssertNear((10, 10, 40, 30), frame.Area("painted", false));
		AssertNear((0, 0, 80, 40), frame.Area("after", true));
#if !MICROSOFT_FORMS_DESIGNER_HOST
		Assert.True(frame.Area("failing", true).Count > 100, frame.Area("failing", true).ToString());
#endif
	}

	[Fact]
	public async Task ButtonsAndLabels_DrawTheirImageWhereItIsAligned()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		static string Align(string value) => "ImageAlign = System.Drawing.ContentAlignment." + value;
		const string before = "TextImageRelation = System.Windows.Forms.TextImageRelation.ImageBeforeText";
		var frame = await OpenAsync(client,
			Control("Button", "plain", 10, 10, 120, 40, $"Image = {Image}", Align("MiddleLeft"))
			+ Control("Button", "worded", 150, 10, 120, 40, $"Image = {Image}", Align("MiddleLeft"), before, "Text = \"Go\"")
			+ Control("CheckBox", "check", 10, 60, 120, 30, $"Image = {Image}", Align("MiddleRight"))
			+ Control("RadioButton", "option", 150, 60, 120, 30, $"Image = {Image}", Align("MiddleRight"))
			+ Control("Label", "label", 10, 100, 100, 40, $"Image = {Image}", Align("BottomRight"))
			+ Control("LinkLabel", "link", 150, 100, 100, 40, $"Image = {Image}", Align("TopLeft")), "", timeout.Token);

		frame.AssertImage("plain", 4, 10, 44, 30);
		frame.AssertImage("worded", 4, 10, 44, 30);
		// Visual styles keep a margin at the right.
		frame.AssertImage("check", 77, 4, 117, 24);
		frame.AssertImage("option", 77, 4, 117, 24);
		frame.AssertImage("label", 56, 16, 96, 36);
		frame.AssertImage("link", 2, 2, 42, 22);
	}

	[Fact]
	public async Task BackgroundImages_AreLaidOutOnTheFormAndItsControls()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		string Back(string type, string name, string layout, int x, int y, int width, int height) => Control(type, name, x, y, width, height,
			$"BackgroundImage = {Image}", $"BackgroundImageLayout = System.Windows.Forms.ImageLayout.{layout}");
		var frame = await OpenAsync(client, Back("Panel", "none", "None", 10, 10, 80, 60) + Back("Panel", "centered", "Center", 110, 10, 100, 60)
			+ Back("Panel", "zoomed", "Zoom", 230, 10, 80, 60) + Back("Button", "stretched", "Stretch", 10, 200, 80, 40) + Back("Panel", "tiled", "Tile", 110, 200, 80, 40)
			// In the middle of the form, 400 x 300.
			+ $"        this.BackgroundImage = {Image};\n        this.BackgroundImageLayout = System.Windows.Forms.ImageLayout.Center;\n"
			+ Control("Label", "corner", 330, 200, 30, 30), "", timeout.Token);

		frame.AssertImage("none", 0, 0, 40, 20);
		frame.AssertImage("centered", 30, 20, 70, 40);
		frame.AssertImage("zoomed", 0, 10, 80, 50);
		// The button draws its border over the picture.
		frame.AssertImage("stretched", 4, 4, 76, 36);
		Assert.InRange(frame.Area("tiled", true).Count, 1450, 1600);
		Assert.InRange(frame.Area("tiled", false).Count, 1450, 1600);
		AssertNear((180, 140, 200, 160), frame.Area(new System.Drawing.Rectangle(170, 130, 60, 40), true));
	}

	[Fact]
	public async Task ItemsAndTabs_DrawTheImagesTheyHaveOrTakeFromAList()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (images, resource) = await ImagesAsync(client, timeout.Token);
		var item = Component("ToolStripButton", "item") + $"        this.item.DisplayStyle = System.Windows.Forms.ToolStripItemDisplayStyle.Image;\n        this.item.ImageScaling = System.Windows.Forms.ToolStripItemImageScaling.None;\n        this.item.Image = {Image};\n";
		var menu = Component("ToolStripMenuItem", "open") + $"        this.open.Text = \"Open\";\n        this.open.Image = {Image};\n";
		var frame = await OpenAsync(client, images + item + menu
			+ Component("MenuStrip", "menuStrip") + "        this.menuStrip.Items.Add(this.open);\n        this.Controls.Add(this.menuStrip);\n"
			+ Component("ToolStrip", "toolStrip") + "        this.toolStrip.Items.Add(this.item);\n        this.Controls.Add(this.toolStrip);\n"
			+ Control("Button", "listed", 10, 80, 60, 30, "ImageList = this.images", "ImageIndex = 0")
			+ Component("TabPage", "page") + "        this.page.Text = \"Page\";\n        this.page.ImageIndex = 0;\n"
			+ Control("TabControl", "tabs", 10, 130, 200, 100, "ImageList = this.images") + "        this.tabs.Controls.Add(this.page);\n",
			resource, timeout.Token, version: 2);

		foreach (var name in new[] { "item", "open" }) {
			var (red, blue) = (frame.Area(name, true), frame.Area(name, false));
			Assert.True(red.Count > 50 && blue.Count > 50 && red.X < blue.X, $"{name}: {red} {blue}");
		}
		// 16 x 16, in the middle of the button and at the left of the tab.
		frame.AssertImage("listed", 22, 7, 38, 23);
		var tabs = frame.State.Components.Single(component => component.Name == "tabs");
		var header = new System.Drawing.Rectangle((int)tabs.SurfaceX, (int)tabs.SurfaceY, 60, 24);
		var (tabRed, tabBlue) = (frame.Area(header, true), frame.Area(header, false));
		Assert.True(tabRed.Count > 80 && tabBlue.Count > 80 && tabRed.X < tabBlue.X, $"{tabRed} {tabBlue}");
	}

	/// <summary>The designer has a small strip of its own where the next item goes. It does not show the words of an empty strip.</summary>
	[Fact]
	public async Task BesideTheItemsOfAMenu_NothingIsWritten()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Component("ToolStripMenuItem", "open") + "        this.open.Text = \"Open\";\n"
			+ Component("MenuStrip", "menuStrip") + "        this.menuStrip.Items.Add(this.open);\n        this.Controls.Add(this.menuStrip);\n", "", timeout.Token);

		Assert.True(frame.Dark("open") > 20);
		Assert.Equal(frame.Dark("open"), frame.Dark("menuStrip"));
	}

	[Fact]
	public async Task ATable_ShowsTheLinesBetweenItsCells()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		string Style(string part) => $"{part}Styles.Add(new System.Windows.Forms.{part}Style(System.Windows.Forms.SizeType.Absolute, 40F))";
		var frame = await OpenAsync(client, Control("TableLayoutPanel", "table", 10, 10, 100, 100, "ColumnCount = 2", "RowCount = 2",
				Style("Column"), Style("Column"), Style("Row"), Style("Row"))
			+ Control("TableLayoutPanel", "single", 150, 10, 100, 100, "ColumnCount = 1", "RowCount = 1"), "", timeout.Token);

		// Dashes of one line down and one across.
		Assert.InRange(frame.Different("table", "single"), 80, 180);
	}

	[Fact]
	public async Task Lists_DrawTheirOwnEntries()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var (images, resource) = await ImagesAsync(client, timeout.Token);
		const string node = "System.Windows.Forms.TreeNode", entry = "System.Windows.Forms.ListViewItem";
		var frame = await OpenAsync(client, images
			+ $"        {node} treeNode1 = new {node}(\"First\");\n        {node} treeNode2 = new {node}(\"Second\");\n"
			+ $"        {entry} listViewItem1 = new {entry}(\"One\", 0);\n"
			+ Control("TreeView", "tree", 10, 10, 120, 100, "ImageList = this.images", "ImageIndex = 0", $"Nodes.AddRange(new {node}[] {{ treeNode1, treeNode2 }})")
			+ Component("ColumnHeader", "column") + "        this.column.Text = \"Name\";\n        this.column.Width = 100;\n"
			+ Control("ListView", "details", 140, 10, 120, 100, "SmallImageList = this.images", "View = System.Windows.Forms.View.Details",
				"Columns.AddRange(new System.Windows.Forms.ColumnHeader[] { this.column })", $"Items.AddRange(new {entry}[] {{ listViewItem1 }})")
			+ Component("DataGridViewTextBoxColumn", "cells") + "        this.cells.HeaderText = \"Price\";\n"
			+ Control("DataGridView", "grid", 10, 130, 200, 100, "BackgroundColor = System.Drawing.Color.Red", "Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] { this.cells })"),
			resource, timeout.Token, version: 2);

		// Two nodes, one below the other, and one item below the header.
		var tree = frame.Area("tree", true);
		Assert.True(tree.Count > 160 && tree.Bottom - tree.Y > 25 && tree.X > 10, tree.ToString());
		var details = frame.Area("details", true);
		Assert.True(details.Count is > 80 and <= 128 && details.Y > 15 && details.X < 10, details.ToString());
		// The area below the headers has the colour of the grid.
		var grid = frame.Area("grid", true);
		Assert.True(grid.Count > 10000 && frame.Area(new System.Drawing.Rectangle(10, 130, 100, 15), true).Count == 0, grid.ToString());
	}

	[Fact]
	public async Task OpenMenu_ShowsTheImageOfAnItem()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		await OpenAsync(client, Component("MenuStrip", "menuStrip") + Component("ToolStripMenuItem", "file") + Component("ToolStripMenuItem", "open") + Component("ToolStripMenuItem", "recent")
			+ $"        this.file.Text = \"&File\";\n        this.open.Text = \"&Open\";\n        this.open.Image = {Image};\n        this.recent.Text = \"&Recent\";\n"
			+ "        this.menuStrip.Items.Add(this.file);\n        this.file.DropDownItems.AddRange(new System.Windows.Forms.ToolStripItem[] { this.open, this.recent });\n        this.Controls.Add(this.menuStrip);\n",
			"", timeout.Token);

		var state = await client.SetSelectionAsync(1, ["recent"], timeout.Token);
		// On a slow machine the first picture of a menu can come late.
		while (state.Popups.Any(popup => String.IsNullOrEmpty(popup.Render.PngBase64))) {
			await Task.Delay(500, timeout.Token);
			state = await client.SetSelectionAsync(1, ["recent"], timeout.Token);
		}
		// The menu of File, and beside it the empty one of the selected item.
		Assert.Equal(["file", "recent"], state.Popups.Select(popup => popup.OwnerElementId));
		Assert.True(state.Popups[1].X >= state.Popups[0].X + state.Popups[0].Render.Width - 8);
		var open = state.Components.Single(component => component.Name == "open");
		Assert.True(open.SurfaceX >= state.Popups[0].X && open.SurfaceY >= state.Popups[0].Y && open.Height > 10, $"{open.SurfaceX}, {open.SurfaceY}");
		var (width, height, pixels) = Decode(Convert.FromBase64String(state.Popups[0].Render.PngBase64));
		var picture = new Frame(state, width, height, pixels).Area(new System.Drawing.Rectangle(0, 0, width, open.Height + 4), true);
		Assert.True(picture.Count > 80 && picture.Right <= 28, picture.ToString());
	}

#if MICROSOFT_FORMS_DESIGNER_HOST
	[Fact]
	public async Task AZoomedForm_StaysAsItIs()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		await OpenAsync(client, Control("Button", "button", 200, 20, 100, 30, "Text = \"Sharp\""), "", timeout.Token);
		var drawn = await client.RenderAsync(1, 2, 2, timeout.Token);
		Assert.True(drawn.Accepted, drawn.Error);
		Assert.Null(drawn.Render);
	}
#else
	[Fact]
	public async Task AZoomedForm_IsDrawnWithMorePixels_AlsoAfterAnEdit()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var plain = await OpenAsync(client, Control("Panel", "red", 40, 20, 100, 60, "BackColor = System.Drawing.Color.Red") + Control("Button", "button", 200, 20, 100, 30, "Text = \"Sharp\"")
			+ Control("CheckBox", "check", 200, 60, 100, 24, "Text = \"Check\"") + Control("Label", "label", 200, 100, 150, 24, "Text = \"Some text\"")
			+ Component("MenuStrip", "menuStrip") + Component("ToolStripMenuItem", "file") + Component("ToolStripMenuItem", "open")
			+ "        this.file.Text = \"&File\";\n        this.open.Text = \"&Open\";\n        this.menuStrip.Dock = System.Windows.Forms.DockStyle.Bottom;\n        this.menuStrip.Items.Add(this.file);\n        this.file.DropDownItems.Add(this.open);\n        this.Controls.Add(this.menuStrip);\n",
			"", timeout.Token);
		Assert.Equal((400, 300, 1d), (plain.Width, plain.Height, plain.State.Render!.Dpi));
		// Inside of the line that the designer draws around a panel.
		Assert.Equal((41, 21, 139, 79), plain.Area(new System.Drawing.Rectangle(0, 0, 400, 300), true) is var small ? (small.X, small.Y, small.Right, small.Bottom) : default);
		await client.SetSelectionAsync(1, ["open"], timeout.Token);

		foreach (var scale in new[] { 1, 2, 4 }) {
			await client.RenderAsync(1, scale, scale, timeout.Token);
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var drawn = await client.RenderAsync(1, scale, scale, timeout.Token);
			TestContext.Current.TestOutputHelper?.WriteLine($"at {scale}: {clock.ElapsedMilliseconds} ms, {drawn.Render!.PngBase64.Length / 1024} KB sent, {drawn.Render.Width * drawn.Render.Height * 4 / 1024 / 1024.0:0.0} MB");
			Assert.Equal((400 * scale, 300 * scale, (double)scale), (drawn.Render.Width, drawn.Render.Height, drawn.Render.Dpi));
			var png = Convert.FromBase64String(drawn.Render.PngBase64);
			if (Environment.GetEnvironmentVariable("OD_SCALE_PICTURES") is { Length: > 0 } folder)
				File.WriteAllBytes(Path.Combine(folder, $"forms-{scale}.png"), png);
			var (width, height, pixels) = Decode(png);
			Assert.Equal((drawn.Render.Width, drawn.Render.Height), (width, height));
			var red = new Frame(plain.State, width, height, pixels).Area(new System.Drawing.Rectangle(0, 0, width, height), true);
			// With more pixels the middle of that line is at the edge of the panel.
			Assert.True(red.X >= 40 * scale && red.X <= 41 * scale && red.Y >= 20 * scale && red.Y <= 21 * scale && red.Right >= 139 * scale && red.Right <= 140 * scale
				&& red.Bottom >= 79 * scale && red.Bottom <= 80 * scale, red.ToString());
			if (scale > 1)
				Assert.True(HasFinerPixels(pixels, width, height, scale));
			var popup = drawn.Popups.First();
			Assert.Equal((double)scale, popup.Render.Dpi);
			var menu = Decode(Convert.FromBase64String(popup.Render.PngBase64));
			Assert.Equal((popup.Render.Width, popup.Render.Height), (menu.Item1, menu.Item2));
		}

		await client.RenderAsync(1, 2, 2, timeout.Token);
		var edited = await client.SetPropertyAsync(1, "button", "Text", "Edited", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal((800, 2d), (edited.Render!.Width, edited.Render.Dpi));
		// The places of the controls stay in units of the design.
		Assert.Equal(200, edited.Components.Single(component => component.Name == "button").SurfaceX);

		// Sharp for the screen only: a click changes nothing, an edit is drawn fast.
		await client.RenderAsync(edited.Version, 2, 1, timeout.Token);
		var selected = await client.SetSelectionAsync(edited.Version, ["check"], timeout.Token);
		Assert.Equal((800, 2d), (selected.Render!.Width, selected.Render.Dpi));
		edited = await client.SetPropertyAsync(edited.Version, "button", "Text", "Again", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal((400, 1d), (edited.Render!.Width, edited.Render.Dpi));
	}

	/// <summary>Whether the picture is more than an enlarged one: not every square of pixels has one colour.</summary>
	static bool HasFinerPixels(byte[] pixels, int width, int height, int scale)
	{
		int At(int x, int y) => BitConverter.ToInt32(pixels, (y * width + x) * 4);
		for (var y = 0; y < height; y++)
			for (var x = 0; x < width; x++)
				if (At(x, y) != At(x / scale * scale, y / scale * scale)) return true;
		return false;
	}
#endif

	[Fact]
	public async Task Controls_StandInTheirOrder_AndInsideTheirParents()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		static string Color(string name) => "BackColor = System.Drawing.Color." + name;
		var inner = Control("Panel", "wide", 40, 20, 100, 60, Color("Red")).Replace("this.Controls.Add(this.wide)", "this.box.Controls.Add(this.wide)")
			+ Control("Panel", "under", 30, 10, 30, 30, Color("Blue")).Replace("this.Controls.Add(this.under)", "this.box.Controls.Add(this.under)");
		static string Page(string name, string color) => Component("TabPage", name) + $"        this.{name}.{Color(color)};\n        this.{name}.Location = new System.Drawing.Point(4, 24);\n        this.{name}.Size = new System.Drawing.Size(92, 72);\n        this.tabs.Controls.Add(this.{name});\n";
		var frame = await OpenAsync(client,
			// The first one stands in front.
			Control("Panel", "front", 10, 10, 60, 40, Color("Red")) + Control("Panel", "back", 30, 20, 60, 40, Color("Blue"))
			+ Control("Panel", "box", 150, 10, 80, 60) + inner
			+ Control("TabControl", "tabs", 10, 100, 100, 100) + Page("first", "Red") + Page("second", "Blue")
			+ Control("Button", "button", 150, 100, 80, 30, Color("Red")), "", timeout.Token);

		Assert.InRange(frame.Area(new System.Drawing.Rectangle(10, 10, 60, 40), true).Count, 2100, 2400);
		Assert.Equal(0, frame.Area(new System.Drawing.Rectangle(32, 22, 36, 26), false).Count);
		Assert.Equal(0, frame.Area(new System.Drawing.Rectangle(231, 0, 100, 90), true).Count);
		Assert.True(frame.Area(new System.Drawing.Rectangle(190, 30, 39, 39), true).Count > 1200);
		Assert.Equal(0, frame.Area(new System.Drawing.Rectangle(192, 32, 36, 36), false).Count);
		Assert.True(frame.Area("tabs", true).Count > 3000);
		Assert.Equal(0, frame.Area("tabs", false).Count);
		// Without its border.
		Assert.True(frame.Area("button", true).Count > 1500, frame.Area("button", true).ToString());
	}

	[Fact]
	public async Task Controls_ShowTheirStateAndAlignment()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		const string red = "ForeColor = System.Drawing.Color.Red", align = "TextAlign = System.Drawing.ContentAlignment.";
		var bold = "Font = new System.Drawing.Font(\"Arial\", 24F, System.Drawing.FontStyle.Bold)";
		var frame = await OpenAsync(client,
			Control("Label", "left", 10, 10, 180, 80, red, bold, "Text = \"I\"", align + "TopLeft") + Control("Label", "right", 200, 10, 180, 80, red, bold, "Text = \"I\"", align + "BottomRight")
			+ Control("Button", "button", 10, 100, 180, 60, red, bold, "Text = \"I\"", align + "MiddleRight")
			+ Control("TextBox", "box", 200, 100, 180, 60, red, bold, "Multiline = true", "Text = \"I\"", "TextAlign = System.Windows.Forms.HorizontalAlignment.Center")
			+ Control("CheckBox", "on", 10, 180, 40, 20, "Checked = true") + Control("CheckBox", "off", 60, 180, 40, 20)
			+ Control("RadioButton", "chosen", 110, 180, 40, 20, "Checked = true") + Control("RadioButton", "other", 160, 180, 40, 20)
			+ Control("HScrollBar", "scroll", 140, 210, 120, 17) + Control("DateTimePicker", "date", 270, 210, 110, 23), "", timeout.Token);

		var (left, right, button, box) = (frame.Area("left", true), frame.Area("right", true), frame.Area("button", true), frame.Area("box", true));
		Assert.True(left is { Count: > 10, Right: < 40, Bottom: < 45 }, left.ToString());
		Assert.True(right is { Count: > 10, X: > 140, Y: > 35 }, right.ToString());
		Assert.True(button is { Count: > 10, X: > 140 }, button.ToString());
		Assert.True(box is { Count: > 10, X: > 70, Right: < 110 }, box.ToString());
#if MICROSOFT_FORMS_DESIGNER_HOST
		// Visual styles fill the box and the circle with the accent colour of Windows.
		Assert.True(frame.Different("on", "off") > 50, $"{frame.Different("on", "off")}");
		Assert.True(frame.Different("chosen", "other") > 50, $"{frame.Different("chosen", "other")}");
#else
		Assert.True(frame.Dark("on") > frame.Dark("off") + 8, $"{frame.Dark("on")}, {frame.Dark("off")}");
		Assert.True(frame.Dark("chosen") > frame.Dark("other") + 8, $"{frame.Dark("chosen")}, {frame.Dark("other")}");
#endif
	}

	[Fact]
	public async Task ACalendarAndAListWithColumns_DrawThemselves()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		const string red = "ForeColor = System.Drawing.Color.Red", bold = "Font = new System.Drawing.Font(\"Arial\", 14F, System.Drawing.FontStyle.Bold)";
		var items = "Items.AddRange(new object[] { " + String.Join(", ", Enumerable.Repeat("\"MMM\"", 8)) + " })";
		var frame = await OpenAsync(client, Control("MonthCalendar", "calendar", 10, 10, 227, 162, red)
			+ Control("ListBox", "columns", 10, 200, 180, 60, red, bold, "MultiColumn = true", "ColumnWidth = 60", items)
			+ Control("ListBox", "single", 200, 200, 180, 60, red, bold, items), "", timeout.Token);

		var (calendar, columns, single) = (frame.Area("calendar", true), frame.Area("columns", true), frame.Area("single", true));
#if !MICROSOFT_FORMS_DESIGNER_HOST // Visual styles have their own colours for a calendar.
		// Rows and columns of days fill it.
		Assert.True(calendar is { Count: > 100, X: < 60, Right: > 150, Y: < 80, Bottom: > 100 }, calendar.ToString());
#endif
		Assert.True(columns is { Count: > 50, Right: > 120 }, columns.ToString());
		Assert.True(single is { Count: > 50, Right: < 70 }, single.ToString());
	}

#if !MICROSOFT_FORMS_DESIGNER_HOST // The controls of Windows draw themselves.
	/// <summary>Text begins three pixels inside of a label, as TextRenderer draws it in the running program, and a link is drawn by hand.</summary>
	[Fact]
	public async Task LabelsAndLinks_BeginTheirTextAtTheSamePlace()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Control("Label", "label", 10, 10, 120, 24, "ForeColor = System.Drawing.Color.Red", "Text = \"HHHH\"")
			+ Control("LinkLabel", "link", 10, 50, 120, 24, "LinkColor = System.Drawing.Color.Red", "LinkBehavior = System.Windows.Forms.LinkBehavior.NeverUnderline", "Text = \"HHHH\""), "", timeout.Token);
		var (label, link) = (frame.Area("label", true), frame.Area("link", true));
		Assert.True(label is { Count: > 10, X: >= 3 and <= 5 }, label.ToString());
		Assert.True(link.Count > 10 && Math.Abs(link.X - label.X) <= 1, $"{label}, {link}");
	}

	[Fact]
	public async Task UpDowns_ShowTheirArrows()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Control("NumericUpDown", "number", 10, 10, 120, 24, "ForeColor = System.Drawing.Color.Red")
			+ Control("DomainUpDown", "words", 10, 50, 120, 24, "ForeColor = System.Drawing.Color.Red"), "", timeout.Token);
		foreach (var name in new[] { "number", "words" }) {
			frame.AssertArrow(name, up: true);
			frame.AssertArrow(name, up: false);
		}
	}

	[Fact]
	public async Task Borders_AreDrawnOnce()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		const string single = "BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle";
		var frame = await OpenAsync(client, Control("TextBox", "text", 10, 10, 80, 24, "Multiline = true", single)
			+ Control("Label", "label", 110, 10, 80, 24, single) + Control("Panel", "panel", 210, 10, 80, 24, single)
			+ Control("TreeView", "tree", 10, 50, 80, 24, single) + Control("PictureBox", "picture", 110, 50, 80, 24, single)
			+ Control("NumericUpDown", "number", 210, 50, 80, 24, single) + Control("Panel", "bare", 10, 90, 80, 24)
			+ Control("TabControl", "tabs", 110, 90, 180, 100) + Component("TabPage", "page") + "        this.tabs.Controls.Add(this.page);\n"
			+ Control("TabControl", "pageless", 10, 130, 80, 40), "", timeout.Token);
		// The border of a TextBox comes from LibreWinForms alone. A second line over another one would make it lighter.
		var line = frame.Light("text", 0, 12);
		Assert.All(new[] { "label", "panel", "tree", "picture" }, name => Assert.Equal((name, line), (name, frame.Light(name, 0, 12))));
		// What has no border of its own here is still seen on the form.
		var form = frame.Light("bare", -2, 12);
		Assert.All(new[] { "bare", "number", "pageless" }, name => Assert.InRange(frame.Light(name, 0, 12), line + 1, form - 40));
		// A page has no frame inside of that of the TabControl.
		Assert.Equal(frame.Light("page", 60, 40), frame.Light("page", 0, 40));
	}

#endif

	/// <summary>Windows draws these borders around the client area. They begin at the place of the control.</summary>
	[Theory]
	[InlineData("FixedSingle")]
	[InlineData("Fixed3D")]
	public async Task Borders_OutsideOfTheClientArea_AreDrawn(string style)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var border = "BorderStyle = System.Windows.Forms.BorderStyle." + style;
		var names = new[] { "Panel", "FlowLayoutPanel", "TableLayoutPanel", "PictureBox" };
		var frame = await OpenAsync(client, String.Concat(names.Select((name, index) => Control(name, "a" + name, 10, 10 + 40 * index, 80, 24, border)))
			+ Control("Panel", "bare", 110, 10, 80, 24)
			// The same in a container with a border of its own.
			+ Control("Panel", "outer", 110, 50, 120, 60, border) + Control("Panel", "inner", 10, 10, 80, 24, border)
				.Replace("this.Controls.Add(this.inner)", "this.outer.Controls.Add(this.inner)"), "", timeout.Token);
		var form = frame.Light("bare", -5, 12);
		Assert.All(new[] { (0, 12), (20, 0) }, at => Assert.True(frame.Light("inner", at.Item1, at.Item2) < form - 40, $"inner {at}: {frame.Light("inner", at.Item1, at.Item2)}"));
		Assert.All(new[] { (-1, 12), (20, -1) }, at => Assert.Equal((at, form), (at, frame.Light("inner", at.Item1, at.Item2))));
		Assert.All(names, name => Assert.True(frame.Light("a" + name, 0, 12) < form - 40, name));
		Assert.All(names, name => Assert.Equal((name, form), (name, frame.Light("a" + name, -1, 12))));
	}

#if !MICROSOFT_FORMS_DESIGNER_HOST
	/// <summary>As in the running program an empty bar is empty. The empty panels of a SplitContainer have their names, as in Visual Studio.</summary>
	[Fact]
	public async Task EmptyBars_AreEmpty_AndEmptyPanelsHaveTheirNames()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, String.Concat(new[] { "MenuStrip", "ToolStrip", "StatusStrip" }.Select(type => Component(type, "a" + type) + $"        this.Controls.Add(this.a{type});\n"))
			+ Control("SplitContainer", "split", 10, 60, 200, 100), "", timeout.Token);

		Assert.All(new[] { "aMenuStrip", "aToolStrip", "aStatusStrip" }, name => Assert.Equal(0, frame.Dark(name)));
		Assert.True(frame.Dark("split") > 40, $"{frame.Dark("split")}");
	}

	/// <summary>The mark has a frame of 12 pixels with a dark line at its top, at the corner of the control. That of a button is covered by nothing.</summary>
	[Fact]
	public async Task AControlOfTheBaseForm_HasItsMark()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var state = await client.OpenAsync(InheritedFormTests.Snapshot(false, "FormsDesigner.CustomControlFixture.MiddleForm"), timeout.Token);
		var frame = await FrameAsync(client, state, 1, timeout.Token);

		Assert.All(new[] { "button1", "panel1", "nameLabel" }, name => Assert.True(frame.DarkInCorner(name) > 15, $"{name}: {frame.DarkInCorner(name)}"));
		Assert.InRange(frame.DarkInCorner("okButton"), 0, 15);
	}

	[Fact]
	public async Task ACheckedListBox_ShowsTheMarksOfItsItems()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Control("CheckedListBox", "empty", 10, 10, 120, 40, "Items.Add(\"One\", false)")
			+ Control("CheckedListBox", "marked", 140, 10, 120, 40, "Items.Add(\"One\", true)")
			+ Control("CheckedListBox", "state", 270, 10, 120, 40, "Items.Add(\"One\", System.Windows.Forms.CheckState.Checked)"), "", timeout.Token);
		Assert.True(frame.Dark("marked") > frame.Dark("empty") + 8, $"{frame.Dark("marked")}, {frame.Dark("empty")}");
		Assert.Equal(frame.Dark("marked"), frame.Dark("state"));
	}

	[Theory, InlineData("ListBox"), InlineData("CheckedListBox")]
	public async Task AListWithColumns_KeepsItsBorder(string type)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, FormsDesignerHostClientTests.HostDll());
		var frame = await OpenAsync(client, Control(type, "single", 10, 10, 120, 80) + Control(type, "columns", 150, 10, 120, 80, "MultiColumn = true"), "", timeout.Token);
		Assert.Equal(0, frame.Different("single", "columns"));
	}
#endif

	/// <summary>An ImageList with the red and blue image at 16 x 16, and its entry in the resources.</summary>
	static async Task<(string Body, string Resource)> ImagesAsync(FormsDesignerHostClient client, CancellationToken token)
	{
		await OpenAsync(client, "", "", token);
		var list = await client.BuildImageListResourceAsync(new[] { new DesignerImageListEntry { Key = "a.png", Png = Convert.FromBase64String(Png) } }, 16, 16, "Depth32Bit", token);
		Assert.True(list.Accepted, list.Error);
		return (Component("ImageList", "images")
			+ "        this.images.ImageStream = ((System.Windows.Forms.ImageListStreamer)(resources.GetObject(\"images.ImageStream\")));\n        this.images.Images.SetKeyName(0, \"a.png\");\n",
			$"<data name=\"images.ImageStream\" mimetype=\"{list.MimeType}\"><value>{list.Value}</value></data>");
	}

	const string Image = "((System.Drawing.Image)(resources.GetObject(\"box.Image\")))";

	static string Component(string type, string name) => $"        this.{name} = new System.Windows.Forms.{type}();\n        this.{name}.Name = \"{name}\";\n";

	static string Control(string type, string name, int x, int y, int width, int height, params string[] values) => Component(type, name)
		+ $"        this.{name}.Location = new System.Drawing.Point({x}, {y});\n        this.{name}.Size = new System.Drawing.Size({width}, {height});\n"
		+ String.Concat(values.Select(value => $"        this.{name}.{value};\n")) + $"        this.Controls.Add(this.{name});\n";

	static async Task<Frame> OpenAsync(FormsDesignerHostClient client, string body, string resources, CancellationToken token, long version = 1, string project = "")
	{
		var fields = System.Text.RegularExpressions.Regex.Matches(body, @"this\.(\w+) = new ((?:System\.Windows\.Forms|FormsDesigner\.CustomControlFixture)\.\w+)\(\);")
			.Select(match => $"    private {match.Groups[2].Value} {match.Groups[1].Value};\n");
		var state = await client.OpenAsync(new DesignerDocumentSnapshot {
			Version = version, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs", Language = "CSharp", ProjectAssemblyPath = project,
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 : System.Windows.Forms.Form { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = "namespace Sample;\npartial class Form1\n{\n    private void InitializeComponent()\n    {\n"
					+ "        System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));\n" + body
					+ "        this.ClientSize = new System.Drawing.Size(400, 300);\n    }\n" + String.Concat(fields) + "}\n" },
				// As Visual Studio writes it.
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.resx", Kind = "Resource", Base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
					"<root><data name=\"box.Image\" type=\"System.Drawing.Bitmap, System.Drawing\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>" + Png + "</value></data>" + resources + "</root>")) }
			}
		}, token);
		return await FrameAsync(client, state, version, token);
	}

	static async Task<Frame> FrameAsync(FormsDesignerHostClient client, DesignerSessionState state, long version, CancellationToken token)
	{
		Assert.True(state.Accepted, state.Error);
		// The first frame of a slow machine comes without a picture of the controls.
		for (var attempt = 0; String.IsNullOrEmpty(state.Render?.PngBase64) && attempt < 10; attempt++) {
			await Task.Delay(2000, token);
			state = await client.SetPropertyAsync(version, "Form1", "Text", "again " + attempt, token);
		}
		var (width, height, pixels) = Decode(Convert.FromBase64String(state.Render!.PngBase64));
		return new Frame(state, width, height, pixels);
	}

	static void AssertNear((int X, int Y, int Right, int Bottom) expected, (int X, int Y, int Right, int Bottom, int Count) area)
		// Scaling mixes the colours along the edges.
		=> Assert.True(Math.Abs(area.X - expected.X) <= 2 && Math.Abs(area.Y - expected.Y) <= 2 && Math.Abs(area.Right - expected.Right) <= 2 && Math.Abs(area.Bottom - expected.Bottom) <= 2
			&& area.Count >= (expected.Right - expected.X - 4) * (expected.Bottom - expected.Y - 4), $"{area}, expected {expected}");

	sealed record Frame(DesignerSessionState State, int Width, int Height, byte[] Pixels)
	{
		/// <summary>The red or blue pixels in and a little around a control, relative to its corner.</summary>
		public (int X, int Y, int Right, int Bottom, int Count) Area(string name, bool red)
		{
			var box = State.Components.Single(component => component.Name == name);
			var (left, top) = ((int)box.SurfaceX, (int)box.SurfaceY);
			// Nothing may be drawn in the pixels around it.
			var area = Area(new System.Drawing.Rectangle(left - 4, top - 4, (int)box.Width + 8, (int)box.Height + 8), red);
			return area.Count == 0 ? area : (area.X - left, area.Y - top, area.Right - left, area.Bottom - top, area.Count);
		}

		public (int X, int Y, int Right, int Bottom, int Count) Area(System.Drawing.Rectangle part, bool red)
		{
			var (x, y, right, bottom, count) = (int.MaxValue, int.MaxValue, 0, 0, 0);
			for (var row = Math.Max(0, part.Top); row < Math.Min(Height, part.Bottom); row++)
				for (var column = Math.Max(0, part.Left); column < Math.Min(Width, part.Right); column++) {
					var at = (row * Width + column) * 4;
					if (Pixels[at + (red ? 0 : 2)] < 200 || Pixels[at + 1] > 60 || Pixels[at + (red ? 2 : 0)] > 60) continue;
					(x, y, right, bottom, count) = (Math.Min(x, column), Math.Min(y, row), Math.Max(right, column + 1), Math.Max(bottom, row + 1), count + 1);
				}
			return (x, y, right, bottom, count);
		}

		/// <summary>The black pixels in the 16 x 14 pixels at the corner of a control.</summary>
		public int DarkInCorner(string name)
		{
			var box = State.Components.Single(component => component.Name == name);
			return Enumerable.Range(0, 16 * 14).Count(at => {
				var pixel = (((int)box.SurfaceY + at / 16) * Width + (int)box.SurfaceX + at % 16) * 4;
				return Pixels[pixel] < 90 && Pixels[pixel + 1] < 90 && Pixels[pixel + 2] < 90;
			});
		}

		/// <summary>The black pixels of a control.</summary>
		public int Dark(string name)
		{
			var box = State.Components.Single(component => component.Name == name);
			var count = 0;
			for (var row = (int)box.SurfaceY; row < box.SurfaceY + box.Height; row++)
				for (var column = (int)box.SurfaceX; column < box.SurfaceX + box.Width; column++) {
					var at = (row * Width + column) * 4;
					if (Pixels[at] < 90 && Pixels[at + 1] < 90 && Pixels[at + 2] < 90) count++;
				}
			return count;
		}

		/// <summary>An arrow, darker than the face around it, is in the middle of the upper or the lower button at the right of a
		/// NumericUpDown or DomainUpDown: its lines get wider from the tip on.</summary>
		public void AssertArrow(string name, bool up)
		{
			var box = State.Components.Single(component => component.Name == name);
			var (right, half) = ((int)(box.SurfaceX + box.Width), (int)box.Height / 2);
			var top = (int)box.SurfaceY + (up ? 0 : half);
			// Without the edges of the button.
			var columns = Enumerable.Range(right - 14, 11).ToArray();
			int Light(int x, int y) => Enumerable.Range(0, 3).Max(part => Pixels[(y * Width + x) * 4 + part]);
			var face = Light(columns[0], top + half / 2);
			var lines = Enumerable.Range(top + 2, half - 5).Select(y => columns.Where(x => Light(x, y) < face * 3 / 4).ToArray()).ToArray();
			var shape = $"{name}, {(up ? "up" : "down")}, face {face}: {string.Join(" | ", lines.Select(line => string.Join(" ", line.Select(x => x - right))))}";
			var arrow = lines.SkipWhile(line => line.Length == 0).TakeWhile(line => line.Length > 0).ToArray();
			Assert.True(arrow.Length >= 2 && arrow.Length == lines.Count(line => line.Length > 0), shape);
			if (!up)
				Array.Reverse(arrow);
			Assert.True(arrow.Zip(arrow.Skip(1)).All(pair => pair.First.Length < pair.Second.Length), shape);
			// The button is 16 pixels wide.
			Assert.All(arrow, line => Assert.True(Math.Abs((line[0] + line[^1]) / 2.0 - (right - 8.5)) <= 1.5, shape));
		}

		/// <summary>How light a pixel of a control is.</summary>
		public int Light(string name, int x, int y)
		{
			var box = State.Components.Single(component => component.Name == name);
			return Enumerable.Range(0, 3).Max(part => Pixels[(((int)box.SurfaceY + y) * Width + (int)box.SurfaceX + x) * 4 + part]);
		}

		/// <summary>The pixels in which two controls of one size are clearly different.</summary>
		public int Different(string name, string other)
		{
			var box = State.Components.Single(component => component.Name == name);
			var second = State.Components.Single(component => component.Name == other);
			var count = 0;
			for (var row = 0; row < (int)box.Height; row++)
				for (var column = 0; column < (int)box.Width; column++) {
					var at = (((int)box.SurfaceY + row) * Width + (int)box.SurfaceX + column) * 4;
					var with = (((int)second.SurfaceY + row) * Width + (int)second.SurfaceX + column) * 4;
					if (Enumerable.Range(0, 3).Any(part => Math.Abs(Pixels[at + part] - Pixels[with + part]) > 60)) count++;
				}
			return count;
		}

		/// <summary>The left half of the place is red and the right half blue.</summary>
		public void AssertImage(string name, int x, int y, int right, int bottom)
		{
			AssertNear((x, y, (x + right) / 2, bottom), Area(name, true));
			AssertNear(((x + right) / 2, y, right, bottom), Area(name, false));
		}
	}

	/// <summary>An 8-bit RGB or RGBA image without interlacing, as RGBA.</summary>
	static (int Width, int Height, byte[] Pixels) Decode(byte[] png)
	{
		int width = 0, height = 0, channels = 0;
		using var data = new MemoryStream();
		for (var at = 8; at < png.Length;) {
			var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
			var body = png.AsSpan(at + 8, length);
			switch (System.Text.Encoding.ASCII.GetString(png, at + 4, 4)) {
				case "IHDR":
					(width, height) = (BinaryPrimitives.ReadInt32BigEndian(body), BinaryPrimitives.ReadInt32BigEndian(body[4..]));
					channels = body[9] == 6 ? 4 : 3;
					Assert.True(body[8] == 8 && body[9] is 2 or 6 && body[12] == 0, "Unexpected kind of PNG");
					break;
				case "IDAT": data.Write(body); break;
			}
			at += length + 12;
		}
		data.Position = 0;
		using var inflated = new MemoryStream();
		using (var zlib = new ZLibStream(data, CompressionMode.Decompress)) zlib.CopyTo(inflated);
		var raw = inflated.ToArray();
		var stride = width * channels;
		var (previous, line, pixels) = (new byte[stride], new byte[stride], new byte[width * height * 4]);
		for (var row = 0; row < height; row++) {
			var filter = raw[row * (stride + 1)];
			for (var i = 0; i < stride; i++) {
				int left = i < channels ? 0 : line[i - channels], up = previous[i], corner = i < channels ? 0 : previous[i - channels];
				var guess = left + up - corner;
				var (a, b, c) = (Math.Abs(guess - left), Math.Abs(guess - up), Math.Abs(guess - corner));
				line[i] = (byte)(raw[row * (stride + 1) + 1 + i] + filter switch {
					1 => left, 2 => up, 3 => (left + up) / 2, 4 => a <= b && a <= c ? left : b <= c ? up : corner, _ => 0
				});
			}
			for (var column = 0; column < width; column++)
				for (var channel = 0; channel < 4; channel++)
					pixels[(row * width + column) * 4 + channel] = channel < channels ? line[column * channels + channel] : (byte)255;
			(previous, line) = (line, previous);
		}
		return (width, height, pixels);
	}
}
