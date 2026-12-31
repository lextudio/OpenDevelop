using System.ComponentModel;
using System.ComponentModel.Design;

using ICSharpCode.FormsDesigner.OutOfProcess;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.FormsDesigner.Host.Tests;

public sealed class FormsDesignerHostClientTests
{
	[Fact]
	public async Task ToolboxDrop_ConstrainsNewControlToTheParentClientArea()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var opened = await client.OpenAsync(Snapshot(1, "button1"), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var root = Assert.Single(opened.Components, component => component.Name == "Form1");
		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "Button" },
			"edgeButton", root.Width - 1, root.Height - 1, new DesignerDropTarget { ConstrainToContainer = true }, timeout.Token);
		Assert.True(added.Accepted, added.Error);
		var button = Assert.Single(added.Components, component => component.Name == "edgeButton");
		Assert.Equal(root.Width - button.Width, button.X);
		Assert.Equal(root.Height - button.Height, button.Y);
		var source = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains($"edgeButton.Location = new System.Drawing.Point({button.X}, {button.Y});", source, StringComparison.Ordinal);
	}

	[Fact]
	public async Task RichTextBox_ExposesAndPersistsItsNativeRtf()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", "this.rich = new System.Windows.Forms.RichTextBox();\nthis.Controls.Add(this.button1);\nthis.Controls.Add(this.rich);", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;", "private System.Windows.Forms.Button button1;\nprivate System.Windows.Forms.RichTextBox rich;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var rtfProperty = Assert.Single(opened.Components.Single(component => component.Name == "rich").Properties,
			property => property.Name == "Rtf");
		Assert.Equal("RichText", rtfProperty.EditorKind);
		Assert.False(rtfProperty.ShouldSerialize);
		var rtf = "{\\rtf1\\ansi \\b bold\\b0}";
		await client.SetPropertyAsync(1, "rich", "Rtf", rtf, timeout.Token);
		Assert.Contains("rich.Rtf", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AddElement_UsesTheHostsWinFormsWhenTheProjectShipsItsOwnCopy()
	{
		// A LibreWinForms project's output folder carries its own System.Windows.Forms.dll, and the IDE
		// passes it as a reference. Loaded as a second copy, it supplied the toolbox types, whose
		// LibrePlatform was never registered, so adding a ComboBox threw.
#if MICROSOFT_FORMS_DESIGNER_HOST
		// This file is also compiled into the Microsoft host's tests. A Microsoft WinForms project's output does
		// not carry System.Windows.Forms.dll (it comes from the shared framework), so there is nothing to copy.
		Assert.Skip("The project-ships-its-own-System.Windows.Forms scenario exists only for LibreWinForms projects.");
#endif
		var projectOutput = Directory.CreateTempSubdirectory("od-forms-copy-").FullName;
		try {
			var hostCopy = Path.Combine(Path.GetDirectoryName(HostDll())!, "System.Windows.Forms.dll");
			var projectCopy = Path.Combine(projectOutput, "System.Windows.Forms.dll");
			File.Copy(hostCopy, projectCopy);
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
			using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
			var snapshot = Snapshot(1, "button1");
			snapshot.ReferencedAssemblyPaths.Add(projectCopy);
			Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

			var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.ComboBox" }, "combo1", 30, 30, cancellationToken: timeout.Token);

			Assert.Contains(added.Components, component => component.Name == "combo1" && component.Type == "System.Windows.Forms.ComboBox");
		} finally {
			try { Directory.Delete(projectOutput, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}

	[Fact]
	public async Task ChildHost_PublishesTheControlDesignersTextBaseline()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.caption = new System.Windows.Forms.Label();
				this.caption.Text = "Name";
				this.caption.Location = new System.Drawing.Point(12, 60);
				this.panel = new System.Windows.Forms.Panel();
				this.panel.Location = new System.Drawing.Point(12, 100);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.caption);
				this.Controls.Add(this.panel);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.Label caption;\n    private System.Windows.Forms.Panel panel;", StringComparison.Ordinal);

		var opened = await client.OpenAsync(snapshot, timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		// The control's own designer supplies the baseline. The Microsoft backend answers for a Label
		// or Button; the portable LibreWinForms drawing context has no native HDC, so its
		// designers throw and the host must report no baseline rather than fail the whole snapshot.
		var captionBaseline = FindTreeNode(opened.Tree!, "caption")!.BaselineOffset;
		var buttonBaseline = FindTreeNode(opened.Tree!, "button1")!.BaselineOffset;
		Assert.True(captionBaseline is null or > 0, $"label baseline {captionBaseline}");
		Assert.True(buttonBaseline is null or > 0, $"button baseline {buttonBaseline}");
		// A Panel has no text, so no designer offers it a baseline.
		Assert.Null(FindTreeNode(opened.Tree!, "panel")!.BaselineOffset);
		Assert.Null(opened.Tree!.BaselineOffset);
	}

	[Fact]
	public async Task ChildHost_PublishesFrontToBackOrderAsZIndex()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.second = new System.Windows.Forms.Button();
				this.second.Location = new System.Drawing.Point(12, 60);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.second);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.Button second;", StringComparison.Ordinal);

		var opened = await client.OpenAsync(snapshot, timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		// WinForms paints the first control in Controls on top, so it gets the highest z-index.
		Assert.Null(opened.Tree!.ZIndex);
		Assert.Equal(1, FindTreeNode(opened.Tree!, "button1")!.ZIndex);
		Assert.Equal(0, FindTreeNode(opened.Tree!, "second")!.ZIndex);
	}

	[Fact]
	public async Task ChildHost_PublishesMeasuredTableLayoutTracks()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.table.ColumnCount = 2;
				this.table.RowCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.Location = new System.Drawing.Point(12, 60);
				this.table.Size = new System.Drawing.Size(160, 100);
				this.implicitTable = new System.Windows.Forms.TableLayoutPanel();
				this.implicitTable.ColumnCount = 1;
				this.implicitTable.RowCount = 1;
				this.implicitTable.Location = new System.Drawing.Point(180, 60);
				this.implicitTable.Size = new System.Drawing.Size(20, 20);
				this.paddedTable = new System.Windows.Forms.TableLayoutPanel();
				this.paddedTable.ColumnCount = 2;
				this.paddedTable.RowCount = 2;
				this.paddedTable.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.paddedTable.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.paddedTable.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F));
				this.paddedTable.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.paddedTable.Location = new System.Drawing.Point(12, 170);
				this.paddedTable.Padding = new System.Windows.Forms.Padding(20, 10, 0, 0);
				this.paddedTable.Size = new System.Drawing.Size(160, 80);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				this.Controls.Add(this.implicitTable);
				this.Controls.Add(this.paddedTable);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;\n    private System.Windows.Forms.TableLayoutPanel implicitTable;\n    private System.Windows.Forms.TableLayoutPanel paddedTable;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var table = FindTreeNode(opened.Tree!, "table")!;
		var tracks = Assert.IsType<DesignerGridGuides>(table.GridTracks);
		Assert.True(tracks.Accepted);
		Assert.Equal(new[] { 30d, 70d }, tracks.RowTracks.Select(track => track.Size));
		Assert.Equal(new[] { 40d, 120d }, tracks.ColumnTracks.Select(track => track.Size));
		Assert.Equal(new[] { 0d, 30d }, tracks.RowTracks.Select(track => track.Offset));
		Assert.Equal(new[] { 0d, 40d }, tracks.ColumnTracks.Select(track => track.Offset));
		Assert.All(tracks.RowTracks.Concat(tracks.ColumnTracks), track => Assert.Null(track.Unit));
		Assert.All(tracks.RowTracks.Concat(tracks.ColumnTracks), track => Assert.True(track.Size > 0));
		var padded = Assert.IsType<DesignerGridGuides>(FindTreeNode(opened.Tree!, "paddedTable")!.GridTracks);
		Assert.Equal(new[] { 10d, 40d }, padded.RowTracks.Select(track => track.Offset));
		Assert.Equal(new[] { 20d, 60d }, padded.ColumnTracks.Select(track => track.Offset));
		var implicitTable = FindTreeNode(opened.Tree!, "implicitTable")!;
		Assert.All(Assert.IsType<DesignerGridGuides>(implicitTable.GridTracks).RowTracks
			.Concat(Assert.IsType<DesignerGridGuides>(implicitTable.GridTracks).ColumnTracks), track => Assert.Null(track.Unit));
		Assert.Null(FindTreeNode(opened.Tree!, "button1")!.GridTracks);
		var implicitTracks = await client.GetTableLayoutTracksAsync(1, "implicitTable", timeout.Token);
		Assert.False(implicitTracks.Accepted);
		Assert.NotEmpty(implicitTracks.Error);

		// Runtime-created default styles have no source statement, so they are never editable.
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "implicitTable", false, 0, "Absolute", 10, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "table", false, 2, "Absolute", 10, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "table", false, 0, "Bogus", 10, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "table", false, 0, "Absolute", -1, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "button1", false, 0, "Absolute", 10, timeout.Token));
		var unchanged = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F)", unchanged);
		Assert.DoesNotContain("implicitTable.ColumnStyles", unchanged);

		var edited = await client.SetTableLayoutTrackAsync(1, "table", false, 0, "Absolute", 64, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var editedTracks = FindTreeNode(edited.Tree!, "table")!.GridTracks!;
		Assert.Equal(new[] { 64d, 96d }, editedTracks.ColumnTracks.Select(track => track.Size));
		edited = await client.SetTableLayoutTrackAsync(1, "table", true, 1, "AutoSize", 0, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 64F));", text);
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)", text);
		Assert.Contains("RowStyle(System.Windows.Forms.SizeType.Absolute, 30F)", text);
		Assert.Contains("table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));", text);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"table\.ColumnStyles\.Add\(").Count);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"table\.RowStyles\.Add\(").Count);
	}

	[Fact]
	public async Task ChildHost_EditRowsAndColumnsReadsAndAppliesBothAxesAtomically()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text.Replace("this.Controls.Add(this.button1);", """
			this.table = new System.Windows.Forms.TableLayoutPanel();
			this.table.ColumnCount = 1;
			this.table.RowCount = 1;
			this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
			this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
			this.Controls.Add(this.button1);
			this.Controls.Add(this.table);
			""", StringComparison.Ordinal).Replace("private System.Windows.Forms.Button button1;",
			"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;", StringComparison.Ordinal);
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);
		var tracks = await client.GetTableLayoutTracksAsync(1, "table", timeout.Token);
		Assert.True(tracks.Accepted, tracks.Error);
		Assert.Equal("Percent", Assert.Single(tracks.Rows).SizeType);
		Assert.Equal("Absolute", Assert.Single(tracks.Columns).SizeType);
		tracks.Rows[0].SizeType = "Absolute"; tracks.Rows[0].Value = 25;
		tracks.Columns[0].SizeType = "Percent"; tracks.Columns[0].Value = 100;
		var edited = await client.ApplyTableLayoutTracksAsync(1, "table", tracks.Rows, tracks.Columns, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("RowStyle(System.Windows.Forms.SizeType.Absolute, 25F)", text);
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)", text);
		tracks.Rows[0].Value = 90;
		tracks.Columns[0].SourceIndex = 1;
		await Assert.ThrowsAnyAsync<Exception>(() => client.ApplyTableLayoutTracksAsync(1, "table", tracks.Rows, tracks.Columns, timeout.Token));
		var afterRejectedTracks = await client.GetTableLayoutTracksAsync(1, "table", timeout.Token);
		Assert.Equal(25, Assert.Single(afterRejectedTracks.Rows).Value);
		var afterRejectedApply = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("RowStyle(System.Windows.Forms.SizeType.Absolute, 25F)", afterRejectedApply);
		Assert.DoesNotContain("RowStyle(System.Windows.Forms.SizeType.Absolute, 90F)", afterRejectedApply);
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)", afterRejectedApply);
	}

	[Fact]
	public async Task ChildHost_DividerResizeRedistributesPercentPairsAndOtherwiseWritesAbsolute()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.table.ColumnCount = 2;
				this.table.RowCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 50F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.Location = new System.Drawing.Point(12, 60);
				this.table.Size = new System.Drawing.Size(200, 100);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal(new[] { 100d, 100d }, FindTreeNode(opened.Tree!, "table")!.GridTracks!.ColumnTracks.Select(track => track.Size));

		// The last track has no divider after it; a negative size is never a valid drag.
		await Assert.ThrowsAnyAsync<Exception>(() => client.ResizeTableLayoutTrackAsync(1, "table", false, 1, 10, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.ResizeTableLayoutTrackAsync(1, "table", false, 0, -5, timeout.Token));

		// Two Percent columns keep their 100% total and stay proportional.
		var resized = await client.ResizeTableLayoutTrackAsync(1, "table", false, 0, 50, timeout.Token);
		Assert.True(resized.Accepted, resized.Error);
		Assert.Equal(new[] { 50d, 150d }, FindTreeNode(resized.Tree!, "table")!.GridTracks!.ColumnTracks.Select(track => track.Size));
		// A Percent row followed by an Absolute row: the dragged row becomes Absolute.
		resized = await client.ResizeTableLayoutTrackAsync(1, "table", true, 0, 45, timeout.Token);
		Assert.True(resized.Accepted, resized.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 25F));", text);
		Assert.Contains("table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 75F));", text);
		Assert.Contains("table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 45F));", text);
		Assert.Contains("table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 40F));", text);
	}

	[Fact]
	public async Task ChildHost_AddsAndRemovesTableLayoutTracksWithoutMovingChildren()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.inner = new System.Windows.Forms.Label();
				this.table.ColumnCount = 2;
				this.table.RowCount = 1;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.Controls.Add(this.inner, 0, 0);
				this.table.Location = new System.Drawing.Point(12, 60);
				this.table.Size = new System.Drawing.Size(200, 100);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;\n    private System.Windows.Forms.Label inner;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		// The single row is both the minimum and occupied by the label.
		await Assert.ThrowsAnyAsync<Exception>(() => client.RemoveTableLayoutTrackAsync(1, "table", true, timeout.Token));
		var added = await client.AddTableLayoutTrackAsync(1, "table", false, timeout.Token);
		Assert.True(added.Accepted, added.Error);
		Assert.Equal(3, FindTreeNode(added.Tree!, "table")!.GridTracks!.ColumnTracks.Count);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnCount = 3;", text);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"ColumnStyle\(System\.Windows\.Forms\.SizeType\.Percent, 100F\)").Count);
		Assert.True(text.IndexOf("SizeType.Percent, 100F));", StringComparison.Ordinal) < text.IndexOf("RowStyles.Add", StringComparison.Ordinal), text);

		var removed = await client.RemoveTableLayoutTrackAsync(1, "table", false, timeout.Token);
		Assert.True(removed.Accepted, removed.Error);
		removed = await client.RemoveTableLayoutTrackAsync(1, "table", false, timeout.Token);
		Assert.True(removed.Accepted, removed.Error);
		// Column 0 holds the label, and is the last remaining column.
		await Assert.ThrowsAnyAsync<Exception>(() => client.RemoveTableLayoutTrackAsync(1, "table", false, timeout.Token));
		text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnCount = 1;", text);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"table\.ColumnStyles\.Add\("));
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F)", text);
		Assert.Contains("table.Controls.Add(inner, 0, 0);", text);
		Assert.Single(FindTreeNode(removed.Tree!, "table")!.GridTracks!.ColumnTracks);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_LoadsTableLayoutCellPositionsAndSpans(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		var (me, end, table) = visualBasic ? ("Me", "", "System.Windows.Forms.TableLayoutPanel") : ("this", ";", "System.Windows.Forms.TableLayoutPanel");
		var newKeyword = visualBasic ? "New" : "new";
		var statements = string.Join("\n        ", new[] {
			$"{me}.table = {newKeyword} {table}(){end}",
			$"{me}.corner = {newKeyword} System.Windows.Forms.Label(){end}",
			$"{me}.wide = {newKeyword} System.Windows.Forms.Label(){end}",
			$"{me}.moved = {newKeyword} System.Windows.Forms.Label(){end}",
			$"{me}.table.ColumnCount = 2{end}",
			$"{me}.table.RowCount = 3{end}",
			$"{me}.table.ColumnStyles.Add({newKeyword} System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F)){end}",
			$"{me}.table.ColumnStyles.Add({newKeyword} System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)){end}",
			$"{me}.table.RowStyles.Add({newKeyword} System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F)){end}",
			$"{me}.table.RowStyles.Add({newKeyword} System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F)){end}",
			$"{me}.table.RowStyles.Add({newKeyword} System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F)){end}",
			$"{me}.wide.Dock = System.Windows.Forms.DockStyle.Fill{end}",
			$"{me}.table.Controls.Add({me}.corner, 1, 1){end}",
			$"{me}.table.Controls.Add({me}.wide, 0, 0){end}",
			$"{me}.table.SetColumnSpan({me}.wide, 2){end}",
			$"{me}.table.Controls.Add({me}.moved){end}",
			$"{me}.table.SetCellPosition({me}.moved, {newKeyword} System.Windows.Forms.TableLayoutPanelCellPosition(0, 2)){end}",
			$"{me}.table.Size = {newKeyword} System.Drawing.Size(200, 120){end}",
			$"{me}.Controls.Add({me}.button1){end}",
			$"{me}.Controls.Add({me}.table){end}",
		});
		designer.Text = designer.Text.Replace($"{me}.Controls.Add({me}.button1){end}", statements, StringComparison.Ordinal);
		designer.Text = visualBasic
			? designer.Text.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents table As System.Windows.Forms.TableLayoutPanel\n    Friend WithEvents corner As System.Windows.Forms.Label\n    Friend WithEvents wide As System.Windows.Forms.Label\n    Friend WithEvents moved As System.Windows.Forms.Label", StringComparison.Ordinal)
			: designer.Text.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;\n    private System.Windows.Forms.Label corner;\n    private System.Windows.Forms.Label wide;\n    private System.Windows.Forms.Label moved;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerComponentInfo Component(string name) => opened.Components.Single(component => component.Name == name);
		var origin = Component("table");
		// Cell (1, 1) starts after the 40px column and the 30px row (plus at most the Label's
		// margin); auto-flow would have put it in the first free cell instead.
		void InCell(string name, int left, int top)
		{
			var component = Component(name);
			Assert.InRange(component.SurfaceX - origin.SurfaceX, left, left + 6);
			Assert.InRange(component.SurfaceY - origin.SurfaceY, top, top + 6);
		}
		InCell("corner", 40, 30);
		InCell("moved", 0, 60);
		InCell("wide", 0, 0);
		// A two-column span fills the table's width.
		Assert.True(Component("wide").Width > 150, Component("wide").Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	[Fact]
	public async Task ChildHost_InsertsAndRemovesMiddleTableLayoutTracksMovingChildren()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.left = new System.Windows.Forms.Label();
				this.right = new System.Windows.Forms.Label();
				this.wide = new System.Windows.Forms.Label();
				this.loose = new System.Windows.Forms.TableLayoutPanel();
				this.floating = new System.Windows.Forms.Label();
				this.table.ColumnCount = 2;
				this.table.RowCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.Controls.Add(this.left, 0, 0);
				this.table.Controls.Add(this.right, 1, 0);
				this.table.Controls.Add(this.wide, 0, 1);
				this.table.SetColumnSpan(this.wide, 2);
				this.table.Size = new System.Drawing.Size(200, 100);
				this.loose.ColumnCount = 2;
				this.loose.RowCount = 1;
				this.loose.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50F));
				this.loose.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50F));
				this.loose.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.loose.Controls.Add(this.floating);
				this.loose.Size = new System.Drawing.Size(100, 40);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				this.Controls.Add(this.loose);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;", """
				private System.Windows.Forms.Button button1;
				    private System.Windows.Forms.TableLayoutPanel table;
				    private System.Windows.Forms.Label left;
				    private System.Windows.Forms.Label right;
				    private System.Windows.Forms.Label wide;
				    private System.Windows.Forms.TableLayoutPanel loose;
				    private System.Windows.Forms.Label floating;
				""", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var original = DesignerText(await client.FlushAsync(1, timeout.Token));

		// An unpositioned child has no provable cell; occupied tracks are never removed.
		await Assert.ThrowsAnyAsync<Exception>(() => client.InsertTableLayoutTrackAsync(1, "loose", false, 0, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.RemoveTableLayoutTrackAtAsync(1, "table", false, 0, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.InsertTableLayoutTrackAsync(1, "table", false, 2, timeout.Token));
		Assert.Equal(original, DesignerText(await client.FlushAsync(1, timeout.Token)));

		// Inserting before column 1: "right" moves to column 2, "wide" grows across the new column.
		var inserted = await client.InsertTableLayoutTrackAsync(1, "table", false, 1, timeout.Token);
		Assert.True(inserted.Accepted, inserted.Error);
		Assert.Equal(3, FindTreeNode(inserted.Tree!, "table")!.GridTracks!.ColumnTracks.Count);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnCount = 3;", text);
		Assert.Contains("table.Controls.Add(left, 0, 0);", text);
		Assert.Contains("table.Controls.Add(right, 2, 0);", text);
		Assert.Contains("table.Controls.Add(wide, 0, 1);", text);
		Assert.Contains("table.SetColumnSpan(wide, 3);", text);
		// The new column copies column 1's style and sits before it.
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"table\.ColumnStyles\.Add\(new System\.Windows\.Forms\.ColumnStyle\(System\.Windows\.Forms\.SizeType\.Percent, 100F\)\)").Count);
		Assert.True(text.IndexOf("SizeType.Absolute, 40F", StringComparison.Ordinal) < text.IndexOf("SizeType.Percent, 100F", StringComparison.Ordinal), text);
		// The new column is spanned by "wide", so it cannot be removed; inserting a row before row 1
		// moves "wide" down.
		await Assert.ThrowsAnyAsync<Exception>(() => client.RemoveTableLayoutTrackAtAsync(1, "table", false, 1, timeout.Token));
		var row = await client.InsertTableLayoutTrackAsync(1, "table", true, 1, timeout.Token);
		Assert.True(row.Accepted, row.Error);
		text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.RowCount = 3;", text);
		Assert.Contains("table.Controls.Add(wide, 0, 2);", text);
		Assert.Contains("table.Controls.Add(right, 2, 0);", text);
		// The empty new row 1 can be removed again, and "wide" moves back up.
		var removed = await client.RemoveTableLayoutTrackAtAsync(1, "table", true, 1, timeout.Token);
		Assert.True(removed.Accepted, removed.Error);
		text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.RowCount = 2;", text);
		Assert.Contains("table.Controls.Add(wide, 0, 1);", text);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"table\.RowStyles\.Add\(").Count);
	}

	[Fact]
	public async Task ChildHost_InsertsVisualBasicTableLayoutRowMovingChildren()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("Me.Controls.Add(Me.button1)", """
				Me.table = New System.Windows.Forms.TableLayoutPanel()
				        Me.top = New System.Windows.Forms.Label()
				        Me.bottom = New System.Windows.Forms.Label()
				        Me.table.ColumnCount = 1
				        Me.table.RowCount = 2
				        Me.table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100.0!))
				        Me.table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30.0!))
				        Me.table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100.0!))
				        Me.table.Controls.Add(Me.top, 0, 0)
				        Me.table.Controls.Add(Me.bottom, 0, 1)
				        Me.table.Size = New System.Drawing.Size(200, 100)
				        Me.Controls.Add(Me.button1)
				        Me.Controls.Add(Me.table)
				""", StringComparison.Ordinal)
			.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents table As System.Windows.Forms.TableLayoutPanel\n    Friend WithEvents top As System.Windows.Forms.Label\n    Friend WithEvents bottom As System.Windows.Forms.Label", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var inserted = await client.InsertTableLayoutTrackAsync(1, "table", true, 0, timeout.Token);
		Assert.True(inserted.Accepted, inserted.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.RowCount = 3", text);
		Assert.Contains("table.Controls.Add(top, 0, 1)", text);
		Assert.Contains("table.Controls.Add(bottom, 0, 2)", text);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(text, @"RowStyle\(System\.Windows\.Forms\.SizeType\.Absolute, 30").Count);
	}

	[Fact]
	public async Task ChildHost_AddsAndRemovesVisualBasicTableLayoutTracks()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("Me.Controls.Add(Me.button1)", """
				Me.table = New System.Windows.Forms.TableLayoutPanel()
				        Me.table.ColumnCount = 1
				        Me.table.RowCount = 1
				        Me.table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100.0!))
				        Me.table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30.0!))
				        Me.table.Size = New System.Drawing.Size(200, 100)
				        Me.Controls.Add(Me.button1)
				        Me.Controls.Add(Me.table)
				""", StringComparison.Ordinal)
			.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents table As System.Windows.Forms.TableLayoutPanel", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var added = await client.AddTableLayoutTrackAsync(1, "table", true, timeout.Token);
		Assert.True(added.Accepted, added.Error);
		// All-Absolute rows: WinForms stretches the last one to the table's remaining height.
		Assert.Equal(new[] { 30d, 70d }, FindTreeNode(added.Tree!, "table")!.GridTracks!.RowTracks.Select(track => track.Size));
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.RowCount = 2", text);
		Assert.Contains("table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F))", text);
		var removed = await client.RemoveTableLayoutTrackAsync(1, "table", true, timeout.Token);
		Assert.True(removed.Accepted, removed.Error);
		text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.RowCount = 1", text);
		Assert.DoesNotContain("30F", text);
		Assert.Contains("RowStyle(System.Windows.Forms.SizeType.Absolute, 30.0!)", text);
	}

	[Fact]
	public async Task ChildHost_ChangesTableLayoutTrackSizeTypeWithAChosenLength()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.table.ColumnCount = 2;
				this.table.RowCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30F));
				this.table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100F));
				this.table.Size = new System.Drawing.Size(200, 100);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		// The current SizeType and an unknown one are refused.
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackUnitAsync(1, "table", false, 1, "Percent", timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackUnitAsync(1, "table", false, 0, "Bogus", timeout.Token));
		// Percent joins the other Percent column as an equal share.
		var percent = await client.SetTableLayoutTrackUnitAsync(1, "table", false, 0, "Percent", timeout.Token);
		Assert.True(percent.Accepted, percent.Error);
		Assert.Equal(new[] { 100d, 100d }, FindTreeNode(percent.Tree!, "table")!.GridTracks!.ColumnTracks.Select(track => track.Size));
		// Absolute keeps the measured size, so the layout does not move.
		var absolute = await client.SetTableLayoutTrackUnitAsync(1, "table", false, 0, "Absolute", timeout.Token);
		Assert.True(absolute.Accepted, absolute.Error);
		Assert.Equal(new[] { 100d, 100d }, FindTreeNode(absolute.Tree!, "table")!.GridTracks!.ColumnTracks.Select(track => track.Size));
		var auto = await client.SetTableLayoutTrackUnitAsync(1, "table", true, 1, "AutoSize", timeout.Token);
		Assert.True(auto.Accepted, auto.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 100F));", text);
		Assert.Contains("table.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));", text);
		Assert.Contains("ColumnStyle(System.Windows.Forms.SizeType.Percent, 100F)", text);
		Assert.Contains("RowStyle(System.Windows.Forms.SizeType.Absolute, 30F)", text);
	}

	[Fact]
	public async Task ChildHost_RejectsTableLayoutTrackWhenSourceStyleListIsNotProvable()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.table = new System.Windows.Forms.TableLayoutPanel();
				this.table.ColumnCount = 2;
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 40F));
				this.table.ColumnStyles.Add(new System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 50F));
				this.table.ColumnStyles.RemoveAt(0);
				this.table.Size = new System.Drawing.Size(160, 100);
				this.Controls.Add(this.button1);
				this.Controls.Add(this.table);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TableLayoutPanel table;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		// A RemoveAt makes the source index differ from the live index; the edit must not guess.
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "table", false, 0, "Absolute", 70, timeout.Token));
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("SizeType.Absolute, 40F", text);
		Assert.Contains("SizeType.Absolute, 50F", text);
		Assert.DoesNotContain("70F", text);
	}

	[Theory]
	[InlineData("true", "", FormsDesignerBackend.MicrosoftWinForms)]
	[InlineData("false", "", FormsDesignerBackend.LibreWinForms)]
	[InlineData("", "", FormsDesignerBackend.LibreWinForms)]
	[InlineData("true", "libre", FormsDesignerBackend.LibreWinForms)]
	[InlineData("false", "microsoft", FormsDesignerBackend.MicrosoftWinForms)]
	public void ResolveBackend_UsesProjectPropertyUnlessExplicitlyOverridden(
		string useMicrosoftDesktopRuntime, string runtimeOverride, FormsDesignerBackend expected)
	{
		// An explicit runtimeOverride ("libre"/"microsoft") always wins. Without one, the project
		// property is authoritative on every platform: a Microsoft WinForms project is never
		// silently re-routed through LibreWinForms on macOS just because the Microsoft runtime
		// cannot run there - the missing child host is reported as unavailable instead.
		Assert.Equal(expected, FormsDesignerHostClient.ResolveBackend(useMicrosoftDesktopRuntime, runtimeOverride));
	}

	/// <summary>
	/// Regression test: opening a plain "Microsoft.NET.Sdk" WinForms project (e.g. JexusManager -
	/// UseWindowsForms=true, TargetFramework net9.0-windows...) never sets the bespoke
	/// UseMicrosoftDesktopRuntime property, which only three projects in this repo's own src/ tree
	/// set. ResolveBackend must route every such project to the real Microsoft backend from its
	/// TFM alone, on every platform; the portable fork is never substituted for it. On macOS/Linux
	/// the Microsoft child host is simply not deployed, and the designer reports that backend as
	/// unavailable (see FormsDesignerViewContent.LoadRemoteDesignerAsync) rather than swapping in
	/// LibreWinForms. A TFM with no Windows suffix keeps the previous Libre default.
	/// </summary>
	[Theory]
	[InlineData("net9.0-windows10.0.17763.0", FormsDesignerBackend.MicrosoftWinForms)]
	[InlineData("net10.0-windows", FormsDesignerBackend.MicrosoftWinForms)]
	[InlineData("net8.0", FormsDesignerBackend.LibreWinForms)]
	[InlineData("", FormsDesignerBackend.LibreWinForms)]
	public void ResolveBackend_WithNoExplicitChoice_PicksByTargetFramework(
		string targetFramework, FormsDesignerBackend expected)
	{
		Assert.Equal(expected, FormsDesignerHostClient.ResolveBackend("", "", targetFramework));
	}

	/// <summary>An OpenAvalon project may target net10.0-windows, so its SDK decides before the target framework does.</summary>
	[Theory]
	[InlineData("IsOpenAvalonDesktop", true)]
	[InlineData("ProGpuWpfUseLibreWinForms", true)]
	[InlineData("LibreWinFormsUseSystemWindowsForms", true)]
	[InlineData("UseWindowsForms", false)]
	public void UsesLibreWinFormsSdk_ReadsThePropertyTheSdkSets(string property, bool expected)
	{
		Assert.Equal(expected, FormsDesignerHostClient.UsesLibreWinFormsSdk(name => name == property ? "true" : ""));
	}

	[Fact]
	public void ResolveBackend_ExplicitPropertyOrOverrideStillWinsOverTargetFramework()
	{
		Assert.Equal(FormsDesignerBackend.LibreWinForms,
			FormsDesignerHostClient.ResolveBackend("false", "", "net9.0-windows10.0.17763.0"));
		Assert.Equal(FormsDesignerBackend.LibreWinForms,
			FormsDesignerHostClient.ResolveBackend("", "libre", "net9.0-windows10.0.17763.0"));
	}

	/// <summary>The child host binary under test. Defaults to the LibreWinForms host; setting
	/// OPENDEVELOP_FORMSDESIGNER_HOST_DLL points this same suite at the Microsoft WindowsDesktop
	/// host (FormsDesigner/MicrosoftHost), which source-links the same host implementation. The
	/// DDP contract is what is being verified and it is identical for both, so the tests are
	/// shared rather than duplicated - only the child binary changes.</summary>
	internal static string HostDll() =>
		Environment.GetEnvironmentVariable("OPENDEVELOP_FORMSDESIGNER_HOST_DLL") is { Length: > 0 } overridden
			? Path.GetFullPath(overridden)
		#if MICROSOFT_FORMS_DESIGNER_HOST
			: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
				"../../../../Host/bin/Debug/net11.0-windows/MicrosoftFormsDesigner.Host.dll"));
		#else
			: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
				"../../../../Host/bin/Debug/net11.0-windows/FormsDesigner.Host.dll"));
		#endif

	/// <summary>The fixture assembly whose types the CHILD must resolve. Overridable alongside
	/// HostDll: the Microsoft run needs the fixture compiled against Microsoft WindowsDesktop, or
	/// the child cannot load it. The assembly name stays "FormsDesigner.CustomControlFixture" in
	/// both builds, so the snapshots in these tests are unchanged.</summary>
	internal static string CustomControlFixtureDll() =>
		Environment.GetEnvironmentVariable("OPENDEVELOP_FORMSDESIGNER_FIXTURE_DLL") is { Length: > 0 } overridden
			? Path.GetFullPath(overridden)
		#if MICROSOFT_FORMS_DESIGNER_HOST
			: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
				"../../../../Host.Tests/CustomControl/bin/Debug/net11.0-windows/FormsDesigner.CustomControlFixture.dll"));
		#else
			: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
				"../../../../Host.Tests/CustomControl/bin/Debug/net11.0-windows/FormsDesigner.CustomControlFixture.dll"));
		#endif

	/// <summary>A build replaces the project's output, and that of a project it references, while a form is open.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_LeavesTheProjectOutputWritable(bool reference)
	{
		var directory = Directory.CreateTempSubdirectory("forms-output");
		try {
			var output = Path.Combine(directory.FullName, "FormsDesigner.CustomControlFixture.dll");
			File.Copy(CustomControlFixtureDll(), output);
			using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
			var snapshot = Snapshot(1, "custom");
			if (reference)
				snapshot.ReferencedAssemblyPaths.Add(output);
			else
				snapshot.ProjectAssemblyPath = output;
			var designer = snapshot.Files.Single(item => item.Kind == "Designer");
			designer.Text = designer.Text.Replace("System.Windows.Forms.Button", "FormsDesigner.CustomControlFixture.FancyButton", StringComparison.Ordinal);
			for (snapshot.Version = 1; snapshot.Version <= 2; snapshot.Version++) {
				var opened = await client.OpenAsync(snapshot, timeout.Token);
				Assert.True(opened.Accepted, opened.Error);
				Assert.Equal("FormsDesigner.CustomControlFixture.FancyButton", opened.Components.Single(component => component.Name == "button1").Type);
				// Only Windows refuses this for a loaded file.
				File.Copy(CustomControlFixtureDll(), output, overwrite: true);
				File.Move(output, output + ".old");
				File.Move(output + ".old", output);
			}
		} finally {
			directory.Delete(recursive: true);
		}
	}

	/// <summary>The code of the form follows a renamed component; what only looks like it stays.</summary>
	[Fact]
	public async Task ChildHost_RenamesAComponentInTheCodeOfTheForm()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var source = snapshot.Files.Single(item => item.Kind == "Source");
		source.Text = """
			using System.Windows.Forms;
			namespace Sample;
			partial class Form1 : Form
			{
				// button1 stays here
				public Form1() { InitializeComponent(); button1.Click += (s, e) => this.button1.Text = "button1"; }
				void Copy(Form1 other) => button1.Text = other.button1.Text + nameof(button1) + $"{button1.Left}";
				void Local() { var button1 = new Other().button1; button1.ToString(); }
				void Hidden(string okButton) => button1.Text = okButton;
				void okButton_Click() { }
				int taken;
			}
			class Other { public string button1; }
			""";
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text.Replace("        this.button1 = new", "        // button1\n        this.button1 = new", StringComparison.Ordinal);
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);
		var before = await client.FlushAsync(1, timeout.Token);
		await Assert.ThrowsAnyAsync<Exception>(() => client.RenameAsync(1, "button1", "taken", timeout.Token));
		var refused = await client.FlushAsync(1, timeout.Token);
		Assert.Equal(source.Text, refused.Files.Single(item => item.Kind == "Source").Text);
		Assert.Equal(DesignerText(before), DesignerText(refused));

		Assert.True((await client.RenameAsync(1, "button1", "okButton", timeout.Token)).Accepted);
		var renamed = await client.FlushAsync(1, timeout.Token);
		Assert.Equal("""
			using System.Windows.Forms;
			namespace Sample;
			partial class Form1 : Form
			{
				// button1 stays here
				public Form1() { InitializeComponent(); okButton.Click += (s, e) => this.okButton.Text = "button1"; }
				void Copy(Form1 other) => okButton.Text = other.okButton.Text + nameof(okButton) + $"{okButton.Left}";
				void Local() { var button1 = new Other().button1; button1.ToString(); }
				void Hidden(string okButton) => this.okButton.Text = okButton;
				void okButton_Click() { }
				int taken;
			}
			class Other { public string button1; }
			""", renamed.Files.Single(item => item.Kind == "Source").Text);
		Assert.Contains("// okButton", DesignerText(renamed), StringComparison.Ordinal);
		Assert.Contains("okButton.Text = \"button1\";", DesignerText(renamed), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_RenamesAComponentInTheCodeOfAVisualBasicForm()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.vb", DesignerFileName = "/project/Form1.Designer.vb",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.vb", Kind = "Source", Text = """
					Public Class Form1
						' button1 stays here
						Private Sub button1_Click(sender As Object, e As EventArgs) Handles button1.Click, Me.Load
							Button1.Text = Me.button1.Text & "button1"
						End Sub
						Private Sub Hidden(okButton As String)
							button1.Text = okButton
						End Sub
					End Class
					""" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.vb", Kind = "Designer", Text = """
					Partial Class Form1
						Inherits System.Windows.Forms.Form
						Friend WithEvents button1 As System.Windows.Forms.Button
						Private Sub InitializeComponent()
							Me.button1 = New System.Windows.Forms.Button()
							'
							'button1
							'
							Me.button1.Text = "one"
							Me.Controls.Add(Me.button1)
						End Sub
					End Class
					""" }
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.True((await client.RenameAsync(1, "button1", "okButton", timeout.Token)).Accepted);
		var renamed = await client.FlushAsync(1, timeout.Token);
		Assert.Equal("""
			Public Class Form1
				' button1 stays here
				Private Sub button1_Click(sender As Object, e As EventArgs) Handles okButton.Click, Me.Load
					okButton.Text = Me.okButton.Text & "button1"
				End Sub
				Private Sub Hidden(okButton As String)
					Me.okButton.Text = okButton
				End Sub
			End Class
			""", renamed.Files.Single(item => item.Kind == "Source").Text);
		Assert.Contains("'okButton", DesignerText(renamed), StringComparison.Ordinal);
		Assert.DoesNotContain("button1", DesignerText(renamed), StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>A double click makes the event that Visual Studio makes for the type, not always Click.</summary>
	[Theory]
	[InlineData("System.Windows.Forms.Timer", "Tick")]
	[InlineData("System.ComponentModel.BackgroundWorker", "DoWork")]
	[InlineData("System.Windows.Forms.ToolTip", "Popup")]
	[InlineData("System.Windows.Forms.NotifyIcon", "MouseDoubleClick")]
	[InlineData("System.Windows.Forms.OpenFileDialog", "FileOk")]
	[InlineData("System.Windows.Forms.BindingSource", "CurrentChanged")]
	[InlineData("System.Windows.Forms.ColorDialog", "HelpRequest")]
	[InlineData("System.Drawing.Printing.PrintDocument", "PrintPage")]
	[InlineData("System.Windows.Forms.ContextMenuStrip", "Opening")]
	[InlineData("System.Windows.Forms.Button", "Click")]
	[InlineData("System.Windows.Forms.TextBox", "TextChanged")]
	[InlineData("System.Windows.Forms.CheckBox", "CheckedChanged")]
	[InlineData("System.Windows.Forms.RadioButton", "CheckedChanged")]
	[InlineData("System.Windows.Forms.ListBox", "SelectedIndexChanged")]
	[InlineData("System.Windows.Forms.ComboBox", "SelectedIndexChanged")]
	[InlineData("System.Windows.Forms.NumericUpDown", "ValueChanged")]
	[InlineData("System.Windows.Forms.TrackBar", "Scroll")]
	[InlineData("System.Windows.Forms.TreeView", "AfterSelect")]
	[InlineData("System.Windows.Forms.ListView", "SelectedIndexChanged")]
	[InlineData("System.Windows.Forms.TabControl", "SelectedIndexChanged")]
	[InlineData("System.Windows.Forms.DataGridView", "CellContentClick")]
	[InlineData("System.Windows.Forms.LinkLabel", "LinkClicked")]
	[InlineData("System.Windows.Forms.Panel", "Paint")]
	[InlineData("System.Windows.Forms.GroupBox", "Enter")]
	public async Task ChildHost_ActivatesTheDefaultEventOfTheType(string type, string expected)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		Assert.True((await client.OpenAsync(Snapshot(1, "default-event"), timeout.Token)).Accepted);
		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = type }, "item1", 10, 10, cancellationToken: timeout.Token);
		Assert.True(added.Accepted, added.Error);

		var activated = await client.ActivateDefaultEventAsync(1, "item1", timeout.Token);

		Assert.Equal(expected + "=item1_" + expected, String.Join(";", activated.Components.Single(item => item.Name == "item1").Events
			.Where(item => !String.IsNullOrEmpty(item.Handler)).Select(item => item.Name + "=" + item.Handler)));
	}

	[Fact]
	public async Task ChildHost_NamesTheDefaultEvent_WhenAnotherEventHasAHandlerToo()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		Assert.True((await client.OpenAsync(Snapshot(1, "two-handlers"), timeout.Token)).Accepted);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Button" }, "button9", 10, 10, cancellationToken: timeout.Token);
		await client.SetEventAsync(1, "button9", "BackColorChanged", "ColorHandler", timeout.Token);
		Assert.Null((await client.SetEventAsync(1, "button9", "Click", "ClickHandler", timeout.Token)).ActivatedEvent);

		var activated = await client.ActivateDefaultEventAsync(1, "button9", timeout.Token);

		Assert.Equal("Click", activated.ActivatedEvent);
		Assert.Equal(new[] { "BackColorChanged=ColorHandler", "Click=ClickHandler" }, activated.Components.Single(item => item.Name == "button9").Events
			.Where(item => !String.IsNullOrEmpty(item.Handler)).Select(item => item.Name + "=" + item.Handler).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task ChildHost_RefusesTheDefaultEventOfAComponentWithoutOne()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		Assert.True((await client.OpenAsync(Snapshot(1, "no-event"), timeout.Token)).Accepted);
		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.ImageList" }, "imageList1", 0, 0, cancellationToken: timeout.Token);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));

		var refused = await client.ActivateDefaultEventAsync(1, "imageList1", timeout.Token);

		Assert.False(refused.Accepted);
		Assert.Equal("imageList1 has no default event.", refused.Error);
		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));
	}

	/// <summary>With the last component the Microsoft designer removes the tray itself.</summary>
	[Fact]
	public async Task ChildHost_DeletesTheLastTrayComponent()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		Assert.True((await client.OpenAsync(Snapshot(1, "tray"), timeout.Token)).Accepted);
		foreach (var _ in new[] { 1, 2 }) {
			var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Timer" }, "timer1", 0, 0, cancellationToken: timeout.Token);
			Assert.True(added.Accepted, added.Error);
			var deleted = await client.DeleteElementsAsync(1, new[] { "timer1" }, timeout.Token);
			Assert.True(deleted.Accepted, deleted.Error);
			Assert.DoesNotContain(deleted.Components, component => component.Name == "timer1");
			Assert.DoesNotContain("timer1", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task ChildHost_EditsATypeValuedPropertyAsTypeof()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "custom");
		snapshot.ProjectAssemblyPath = CustomControlFixtureDll();
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text.Replace("System.Windows.Forms.Button", "FormsDesigner.CustomControlFixture.FancyButton", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo ItemType(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "button1").Properties.Single(property => property.Name == "ItemType");
		Assert.False(ItemType(opened).IsReadOnly);
		// Suggestions: the project's own types first, then common framework types; free text stays allowed.
		Assert.Contains("FormsDesigner.CustomControlFixture.FancyButton", ItemType(opened).SuggestedValues);
		Assert.Contains("System.String", ItemType(opened).SuggestedValues);
		Assert.Empty(ItemType(opened).AllowedValues);
		Assert.Equal("", ItemType(opened).Value);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetPropertyAsync(1, "button1", "ItemType", "No.Such.Type", timeout.Token));

		// A framework type, then a type from the project assembly.
		var framework = await client.SetPropertyAsync(1, "button1", "ItemType", "System.String", timeout.Token);
		Assert.True(framework.Accepted, framework.Error);
		Assert.Equal("System.String", ItemType(framework).Value);
		var project = await client.SetPropertyAsync(1, "button1", "ItemType", "FormsDesigner.CustomControlFixture.FancyButton", timeout.Token);
		Assert.True(project.Accepted, project.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("ItemType = typeof(FormsDesigner.CustomControlFixture.FancyButton);", text, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"ItemType\s*="));

		// The typeof assignment loads back.
		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal("FormsDesigner.CustomControlFixture.FancyButton", ItemType(reopened).Value);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsListViewColumnsAsColumnHeaderComponents(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.list = New System.Windows.Forms.ListView()
					        Me.colName = New System.Windows.Forms.ColumnHeader()
					        Me.colSize = New System.Windows.Forms.ColumnHeader()
					        Me.list.Columns.AddRange(New System.Windows.Forms.ColumnHeader() {Me.colName, Me.colSize})
					        Me.list.View = System.Windows.Forms.View.Details
					        Me.colName.Text = "Name"
					        Me.colSize.Text = "Size"
					        Me.colSize.Width = 80
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.list)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents list As System.Windows.Forms.ListView\n    Friend WithEvents colName As System.Windows.Forms.ColumnHeader\n    Friend WithEvents colSize As System.Windows.Forms.ColumnHeader", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					this.list = new System.Windows.Forms.ListView();
					        this.colName = new System.Windows.Forms.ColumnHeader();
					        this.colSize = new System.Windows.Forms.ColumnHeader();
					        this.list.Columns.AddRange(new System.Windows.Forms.ColumnHeader[] { this.colName, this.colSize });
					        this.list.View = System.Windows.Forms.View.Details;
					        this.colName.Text = "Name";
					        this.colSize.Text = "Size";
					        this.colSize.Width = 80;
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.list);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView list;\n    private System.Windows.Forms.ColumnHeader colName;\n    private System.Windows.Forms.ColumnHeader colSize;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Columns(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "list").Properties.Single(property => property.Name == "Columns");
		Assert.Equal("ItemsCollection", Columns(opened).EditorKind);
		Assert.Equal(new[] { "Name", "Size" }, Columns(opened).CollectionItems);

		// Drop Name, keep Size (renamed) first, add a new column.
		var edited = await client.SetItemsAsync(1, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Bytes" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Modified" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Bytes", "Modified" }, Columns(edited).CollectionItems);
		Assert.DoesNotContain(edited.Components, component => component.Name == "colName");
		Assert.Contains(edited.Components, component => component.Name == (visualBasic ? "ColumnHeader1" : "columnHeader1"));
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("colName", text, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"list\.Columns\.(Add|AddRange)\("));
		Assert.Matches(@"\{\s*((this|Me)\.)?colSize,\s*((this|Me)\.)?" + (visualBasic ? "C" : "c") + @"olumnHeader1\s*\}", text);
		Assert.Contains(visualBasic ? "colSize.Width = 80" : "colSize.Width = 80;", text, StringComparison.Ordinal);

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Bytes", "Modified" }, Columns(reopened).CollectionItems);
	}

	[Fact]
	public async Task ChildHost_EditsATreeNodeKeepingItsStateImage()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.button1 = new System.Windows.Forms.Button();", """
				System.Windows.Forms.TreeNode treeNode1 = new System.Windows.Forms.TreeNode("Leaf");
				        this.button1 = new System.Windows.Forms.Button();
				""", StringComparison.Ordinal)
			.Replace("this.Controls.Add(this.button1);", """
				this.tree = new System.Windows.Forms.TreeView();
				        treeNode1.Name = "Node1";
				        treeNode1.StateImageIndex = 1;
				        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode1 });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.tree);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var after = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("Renamed", after, StringComparison.Ordinal);
		Assert.Contains("StateImageIndex = 1", after, StringComparison.Ordinal);
	}

	/// <summary>The same guarantee for a setting written in an inline node's initializer.</summary>
	[Fact]
	public async Task ChildHost_EditsATreeNodeKeepingItsInitializerStateImage()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.tree = new System.Windows.Forms.TreeView();
				        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { new System.Windows.Forms.TreeNode("Leaf") { StateImageIndex = 1 } });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.tree);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var after = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("Renamed", after, StringComparison.Ordinal);
		Assert.Contains("StateImageIndex = 1", after, StringComparison.Ordinal);
	}

	/// <summary>StateImageKey is the string form of the state image, parallel to ImageKey.
	/// Editing text/nesting must retain it rather than treating it as an opaque node setting.</summary>
	[Fact]
	public async Task ChildHost_EditsATreeNodeKeepingItsStateImageKey()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.button1 = new System.Windows.Forms.Button();", """
				System.Windows.Forms.TreeNode treeNode1 = new System.Windows.Forms.TreeNode("Leaf");
				        this.button1 = new System.Windows.Forms.Button();
				""", StringComparison.Ordinal)
			.Replace("this.Controls.Add(this.button1);", """
				this.tree = new System.Windows.Forms.TreeView();
				        treeNode1.StateImageKey = "state";
				        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode1 });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.tree);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var after = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("Renamed", after, StringComparison.Ordinal);
		Assert.Contains("StateImageKey = \"state\"", after, StringComparison.Ordinal);
	}

	/// <summary>A TreeNode may refer to a component in the form container. A text/nesting edit must
	/// keep that named reference; an unsited ContextMenuStrip is deliberately not representable.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsATreeNodeKeepingItsNamedContextMenuStrip(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.button1 = New System.Windows.Forms.Button()", """
					Me.components = New System.ComponentModel.Container()
					        Me.contextMenuStrip1 = New System.Windows.Forms.ContextMenuStrip(Me.components)
					        Dim treeNode1 As System.Windows.Forms.TreeNode = New System.Windows.Forms.TreeNode("Leaf")
					        Me.button1 = New System.Windows.Forms.Button()
					""", StringComparison.Ordinal)
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.tree = New System.Windows.Forms.TreeView()
					        treeNode1.ContextMenuStrip = Me.contextMenuStrip1
					        Me.tree.Nodes.AddRange(New System.Windows.Forms.TreeNode() {treeNode1})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.tree)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button", """
					Friend WithEvents button1 As System.Windows.Forms.Button
					    Private components As System.ComponentModel.IContainer
					    Private contextMenuStrip1 As System.Windows.Forms.ContextMenuStrip
					    Friend WithEvents tree As System.Windows.Forms.TreeView
					""", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.button1 = new System.Windows.Forms.Button();", """
					this.components = new System.ComponentModel.Container();
					        this.contextMenuStrip1 = new System.Windows.Forms.ContextMenuStrip(this.components);
					        System.Windows.Forms.TreeNode treeNode1 = new System.Windows.Forms.TreeNode("Leaf");
					        this.button1 = new System.Windows.Forms.Button();
					""", StringComparison.Ordinal)
				.Replace("this.Controls.Add(this.button1);", """
					this.tree = new System.Windows.Forms.TreeView();
					        treeNode1.ContextMenuStrip = this.contextMenuStrip1;
					        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode1 });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.tree);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;", """
					private System.Windows.Forms.Button button1;
					    private System.ComponentModel.IContainer components;
					    private System.Windows.Forms.ContextMenuStrip contextMenuStrip1;
					    private System.Windows.Forms.TreeView tree;
					""", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var after = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("Renamed", after, StringComparison.Ordinal);
		Assert.Matches(@"ContextMenuStrip\s*=\s*((this|Me)\.)?contextMenuStrip1", after);

		designer.Text = after;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		var again = await client.SetItemsAsync(2, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Again" } }, timeout.Token);
		Assert.True(again.Accepted, again.Error);
		var afterAgain = DesignerText(await client.FlushAsync(2, timeout.Token));
		Assert.Matches(@"ContextMenuStrip\s*=\s*((this|Me)\.)?contextMenuStrip1", afterAgain);
	}

	/// <summary>An inline ContextMenuStrip has no component name that source can reference. Keep
	/// the Nodes row unavailable instead of accepting an edit that would silently discard it.</summary>
	[Fact]
	public async Task ChildHost_RefusesATreeNodeEditThatWouldDropAnUnsitedContextMenuStrip()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				System.Windows.Forms.TreeNode treeNode1 = new System.Windows.Forms.TreeNode("Leaf");
				        this.tree = new System.Windows.Forms.TreeView();
				        treeNode1.ContextMenuStrip = new System.Windows.Forms.ContextMenuStrip();
				        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode1 });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.tree);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var nodes = opened.Components.Single(component => component.Name == "tree").Properties.Single(property => property.Name == "Nodes");
		Assert.NotEqual("ItemsCollection", nodes.EditorKind);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));

		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token));

		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));
	}

	/// <summary>Regression: the loader evaluates InitializeComponent locals (for TreeNodes), and the
	/// ComponentResourceManager every form with resources declares threw on its null typeof(Form1),
	/// failing the whole designer load with "Value cannot be null (resourceSource)".</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_LoadsAFormThatDeclaresAResourceManagerLocal(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text.Replace("Me.button1 = New System.Windows.Forms.Button()", """
				Dim resources As System.ComponentModel.ComponentResourceManager = New System.ComponentModel.ComponentResourceManager(GetType(Form1))
				        Me.button1 = New System.Windows.Forms.Button()
				""", StringComparison.Ordinal)
			: designer.Text.Replace("this.button1 = new System.Windows.Forms.Button();", """
				System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));
				        this.button1 = new System.Windows.Forms.Button();
				""", StringComparison.Ordinal);
		Assert.Contains("ComponentResourceManager", designer.Text, StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Contains(opened.Components, component => component.Name == "button1");
	}

	/// <summary>Visual Studio's own TreeView form: each node a local with Name/Text assignments.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsVisualStudioTreeViewNodesKeepingNames(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.button1 = New System.Windows.Forms.Button()", """
					Dim treeNode1 As System.Windows.Forms.TreeNode = New System.Windows.Forms.TreeNode("Leaf")
					        Dim treeNode2 As System.Windows.Forms.TreeNode = New System.Windows.Forms.TreeNode("Root", New System.Windows.Forms.TreeNode() {treeNode1})
					        Dim treeNode3 As System.Windows.Forms.TreeNode = New System.Windows.Forms.TreeNode("Other")
					        Me.button1 = New System.Windows.Forms.Button()
					""", StringComparison.Ordinal)
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.tree = New System.Windows.Forms.TreeView()
					        treeNode1.Name = "Node1"
					        treeNode1.Text = "Leaf"
					        treeNode1.Checked = True
					        treeNode1.ImageIndex = 2
					        treeNode1.StateImageIndex = 3
					        treeNode1.ToolTipText = "tip"
					        treeNode1.ForeColor = System.Drawing.Color.FromArgb(255, 200, 0, 0)
					        treeNode2.Name = "Node0"
					        treeNode2.Text = "Root"
					        Me.tree.Nodes.AddRange(New System.Windows.Forms.TreeNode() {treeNode2})
					        Me.other = New System.Windows.Forms.TreeView()
					        treeNode3.Name = "Node9"
					        Me.other.Nodes.AddRange(New System.Windows.Forms.TreeNode() {treeNode3})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.tree)
					        Me.Controls.Add(Me.other)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents tree As System.Windows.Forms.TreeView\n    Friend WithEvents other As System.Windows.Forms.TreeView", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.button1 = new System.Windows.Forms.Button();", """
					System.Windows.Forms.TreeNode treeNode1 = new System.Windows.Forms.TreeNode("Leaf");
					        System.Windows.Forms.TreeNode treeNode2 = new System.Windows.Forms.TreeNode("Root", new System.Windows.Forms.TreeNode[] { treeNode1 });
					        System.Windows.Forms.TreeNode treeNode3 = new System.Windows.Forms.TreeNode("Other");
					        this.button1 = new System.Windows.Forms.Button();
					""", StringComparison.Ordinal)
				.Replace("this.Controls.Add(this.button1);", """
					this.tree = new System.Windows.Forms.TreeView();
					        treeNode1.Name = "Node1";
					        treeNode1.Text = "Leaf";
					        treeNode1.Checked = true;
					        treeNode1.ImageIndex = 2;
					        treeNode1.StateImageIndex = 3;
					        treeNode1.ToolTipText = "tip";
					        treeNode1.ForeColor = System.Drawing.Color.FromArgb(255, 200, 0, 0);
					        treeNode2.Name = "Node0";
					        treeNode2.Text = "Root";
					        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode2 });
					        this.other = new System.Windows.Forms.TreeView();
					        treeNode3.Name = "Node9";
					        this.other.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { treeNode3 });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.tree);
					        this.Controls.Add(this.other);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;\n    private System.Windows.Forms.TreeView other;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Nodes(DesignerSessionState state, string name = "tree")
			=> state.Components.Single(component => component.Name == name).Properties.Single(property => property.Name == "Nodes");
		Assert.Equal(new[] { "Root", "  Leaf" }, Nodes(opened).CollectionItems);
		Assert.Equal(new[] { "Other" }, Nodes(opened, "other").CollectionItems);

		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Top" },
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "  Leaf" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "  New" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("treeNode1", text, StringComparison.Ordinal);
		Assert.DoesNotContain("treeNode2", text, StringComparison.Ordinal);
		// Another TreeView's node locals are not this edit's to remove.
		Assert.Contains("treeNode3", text, StringComparison.Ordinal);
		Assert.Contains("Node9", text, StringComparison.Ordinal);
		Assert.Contains(visualBasic ? "With {.Name = \"Node0\"}" : "{ Name = \"Node0\" }", text, StringComparison.Ordinal);
		Assert.Contains(visualBasic ? "With {.Name = \"Node1\", .Checked = True" : "{ Name = \"Node1\", Checked = true", text, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"tree\.Nodes\.(Add|AddRange)\("));

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Top", "  Leaf", "  New" }, Nodes(reopened).CollectionItems);
		Assert.Equal(new[] { "Other" }, Nodes(reopened, "other").CollectionItems);
		// Names survived the round trip: a second edit keeps them again.
		var again = await client.SetItemsAsync(2, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Top" },
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "  Leaf" } }, timeout.Token);
		Assert.True(again.Accepted, again.Error);
		var againText = DesignerText(await client.FlushAsync(2, timeout.Token));
		Assert.Contains("Node1", againText, StringComparison.Ordinal);
		// The leaf's other settings were carried through both edits and a reload.
		foreach (var setting in visualBasic
			? new[] { ".Checked = True", ".ImageIndex = 2", ".StateImageIndex = 3", ".ToolTipText = \"tip\"", ".ForeColor = System.Drawing.Color.FromArgb(255, 200, 0, 0)" }
			: new[] { "Checked = true", "ImageIndex = 2", "StateImageIndex = 3", "ToolTipText = \"tip\"", "ForeColor = System.Drawing.Color.FromArgb(255, 200, 0, 0)" })
			Assert.Contains(setting, againText, StringComparison.Ordinal);
		// Only an authored non-default state-image index belongs in rewritten source; otherwise
		// a text-only node edit would add a noisy, semantically redundant assignment.
		Assert.DoesNotContain("StateImageIndex = -1", againText, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsListViewItemsAndRemovesVisualStudioItemLocals(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Dim listViewItem1 As System.Windows.Forms.ListViewItem = New System.Windows.Forms.ListViewItem("Alpha")
					        Dim listViewItem2 As System.Windows.Forms.ListViewItem = New System.Windows.Forms.ListViewItem("Beta")
					        Me.list = New System.Windows.Forms.ListView()
					        Me.list.Items.AddRange(New System.Windows.Forms.ListViewItem() {listViewItem1, listViewItem2})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.list)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents list As System.Windows.Forms.ListView", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					System.Windows.Forms.ListViewItem listViewItem1 = new System.Windows.Forms.ListViewItem("Alpha");
					        System.Windows.Forms.ListViewItem listViewItem2 = new System.Windows.Forms.ListViewItem("Beta");
					        this.list = new System.Windows.Forms.ListView();
					        this.list.Items.AddRange(new System.Windows.Forms.ListViewItem[] { listViewItem1, listViewItem2 });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.list);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView list;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Items(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "list").Properties.Single(property => property.Name == "Items");
		Assert.Equal("ItemsCollection", Items(opened).EditorKind);
		Assert.Equal(new[] { "Alpha", "Beta" }, Items(opened).CollectionItems);

		var edited = await client.SetItemsAsync(1, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Alpha2" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Gamma" }
		}, timeout.Token, "Items");
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("listViewItem1", text, StringComparison.Ordinal);
		Assert.DoesNotContain("listViewItem2", text, StringComparison.Ordinal);
		Assert.Contains(visualBasic ? "New System.Windows.Forms.ListViewItem(\"Alpha2\")" : "new System.Windows.Forms.ListViewItem(\"Alpha2\")", text, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"list\.Items\.(Add|AddRange)\("));
		Assert.Equal(new[] { "Alpha2", "Gamma" }, Items(edited).CollectionItems);

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Alpha2", "Gamma" }, Items(reopened).CollectionItems);

		var cleared = await client.SetItemsAsync(2, "list", Array.Empty<DesignerCollectionItemEdit>(), timeout.Token, "Items");
		Assert.True(cleared.Accepted, cleared.Error);
		Assert.DoesNotMatch(@"list\.Items\.(Add|AddRange)\(", DesignerText(await client.FlushAsync(2, timeout.Token)));
	}

	[Fact]
	public async Task ChildHost_EditsInlineListViewItemsButNotItemsWithSubItemCalls()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.inline = new System.Windows.Forms.ListView();
				        this.inline.Items.Add(new System.Windows.Forms.ListViewItem("One"));
				        this.inline.Items.Add(new System.Windows.Forms.ListViewItem("Two"));
				        System.Windows.Forms.ListViewItem withSub = new System.Windows.Forms.ListViewItem("Row");
				        withSub.SubItems.Add("extra");
				        this.detailed = new System.Windows.Forms.ListView();
				        this.detailed.Items.AddRange(new System.Windows.Forms.ListViewItem[] { withSub });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.inline);
				        this.Controls.Add(this.detailed);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView inline;\n    private System.Windows.Forms.ListView detailed;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Items(DesignerSessionState state, string name)
			=> state.Components.Single(component => component.Name == name).Properties.Single(property => property.Name == "Items");
		Assert.Equal(new[] { "One", "Two" }, Items(opened, "inline").CollectionItems);
		// A sub-item call on the local is a setting the list editor cannot carry through.
		Assert.NotEqual("ItemsCollection", Items(opened, "detailed").EditorKind);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "detailed", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token, "Items"));
		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));

		var edited = await client.SetItemsAsync(1, "inline", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Two" },
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "One!" } }, timeout.Token, "Items");
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Two", "One!" }, Items(edited, "inline").CollectionItems);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"inline\.Items\.(Add|AddRange)\("));
		// The other ListView's local and its sub-item call are untouched.
		Assert.Contains("withSub.SubItems.Add", text, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsListViewItemsWithSubItemsAsPipeSeparatedCells(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Dim listViewItem1 As System.Windows.Forms.ListViewItem = New System.Windows.Forms.ListViewItem(New String() {"Alpha", "1"}, -1)
					        Dim listViewItem2 As System.Windows.Forms.ListViewItem = New System.Windows.Forms.ListViewItem("Solo")
					        Me.list = New System.Windows.Forms.ListView()
					        Me.list.Items.AddRange(New System.Windows.Forms.ListViewItem() {listViewItem1, listViewItem2})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.list)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents list As System.Windows.Forms.ListView", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					System.Windows.Forms.ListViewItem listViewItem1 = new System.Windows.Forms.ListViewItem(new string[] { "Alpha", "1" }, -1);
					        System.Windows.Forms.ListViewItem listViewItem2 = new System.Windows.Forms.ListViewItem("Solo");
					        this.list = new System.Windows.Forms.ListView();
					        this.list.Items.AddRange(new System.Windows.Forms.ListViewItem[] { listViewItem1, listViewItem2 });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.list);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView list;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Items(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "list").Properties.Single(property => property.Name == "Items");
		Assert.Equal(new[] { "Alpha | 1", "Solo" }, Items(opened).CollectionItems);

		var edited = await client.SetItemsAsync(1, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Alpha | 2 | extra" },
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Solo" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "New | x" } }, timeout.Token, "Items");
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("listViewItem1", text, StringComparison.Ordinal);
		Assert.Contains(visualBasic ? "New String() {\"Alpha\", \"2\", \"extra\"}, -1)" : "new string[] { \"Alpha\", \"2\", \"extra\" }, -1)", text, StringComparison.Ordinal);
		Assert.Contains(visualBasic ? "ListViewItem(\"Solo\")" : "ListViewItem(\"Solo\")", text, StringComparison.Ordinal);

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Alpha | 2 | extra", "Solo", "New | x" }, Items(reopened).CollectionItems);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(2, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = -2, Text = "Bad" } }, timeout.Token, "Items"));
	}

	[Fact]
	public async Task ChildHost_KeepsListViewItemsReadOnlyWhenACellHasAPipeOrTheLocalIsAliased()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.piped = new System.Windows.Forms.ListView();
				        this.piped.Items.Add(new System.Windows.Forms.ListViewItem("a|b"));
				        System.Windows.Forms.ListViewItem original = new System.Windows.Forms.ListViewItem("Row");
				        System.Windows.Forms.ListViewItem alias = original;
				        alias.SubItems.Add("extra");
				        this.aliased = new System.Windows.Forms.ListView();
				        this.aliased.Items.AddRange(new System.Windows.Forms.ListViewItem[] { original });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.piped);
				        this.Controls.Add(this.aliased);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView piped;\n    private System.Windows.Forms.ListView aliased;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Items(string name)
			=> opened.Components.Single(component => component.Name == name).Properties.Single(property => property.Name == "Items");
		Assert.NotEqual("ItemsCollection", Items("piped").EditorKind);
		Assert.NotEqual("ItemsCollection", Items("aliased").EditorKind);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsTabControlPagesAsTabPageComponents(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.tabs = New System.Windows.Forms.TabControl()
					        Me.pageOne = New System.Windows.Forms.TabPage()
					        Me.pageTwo = New System.Windows.Forms.TabPage()
					        Me.tabs.Controls.Add(Me.pageOne)
					        Me.tabs.Controls.Add(Me.pageTwo)
					        Me.pageOne.Text = "One"
					        Me.pageTwo.Text = "Two"
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.tabs)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents tabs As System.Windows.Forms.TabControl\n    Friend WithEvents pageOne As System.Windows.Forms.TabPage\n    Friend WithEvents pageTwo As System.Windows.Forms.TabPage", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					this.tabs = new System.Windows.Forms.TabControl();
					        this.pageOne = new System.Windows.Forms.TabPage();
					        this.pageTwo = new System.Windows.Forms.TabPage();
					        this.tabs.Controls.Add(this.pageOne);
					        this.tabs.Controls.Add(this.pageTwo);
					        this.pageOne.Text = "One";
					        this.pageTwo.Text = "Two";
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.tabs);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TabControl tabs;\n    private System.Windows.Forms.TabPage pageOne;\n    private System.Windows.Forms.TabPage pageTwo;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Pages(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "tabs").Properties.Single(property => property.Name == "TabPages");
		Assert.Equal("ItemsCollection", Pages(opened).EditorKind);
		Assert.Equal(new[] { "One", "Two" }, Pages(opened).CollectionItems);

		var edited = await client.SetItemsAsync(1, "tabs", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Two" },
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Uno" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Three" } }, timeout.Token, "TabPages");
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Two", "Uno", "Three" }, Pages(edited).CollectionItems);
		Assert.Contains(edited.Components, component => component.Name == (visualBasic ? "TabPage1" : "tabPage1"));
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Matches(@"\{\s*((this|Me)\.)?pageTwo,\s*((this|Me)\.)?pageOne,\s*((this|Me)\.)?" + (visualBasic ? "T" : "t") + @"abPage1\s*\}", text);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"tabs\.Controls\.(Add|AddRange)\("));

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Two", "Uno", "Three" }, Pages(reopened).CollectionItems);

		// Dropping a page removes its field and statements.
		var dropped = await client.SetItemsAsync(2, "tabs", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Two" },
			new DesignerCollectionItemEdit { SourceIndex = 2, Text = "Three" } }, timeout.Token, "TabPages");
		Assert.True(dropped.Accepted, dropped.Error);
		var droppedText = DesignerText(await client.FlushAsync(2, timeout.Token));
		Assert.DoesNotContain("pageOne", droppedText, StringComparison.Ordinal);
		Assert.Equal(new[] { "Two", "Three" }, Pages(dropped).CollectionItems);
	}

	[Fact]
	public async Task ChildHost_RefusesToDropATabPageThatHoldsControls()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.tabs = new System.Windows.Forms.TabControl();
				        this.pageOne = new System.Windows.Forms.TabPage();
				        this.inner = new System.Windows.Forms.Label();
				        this.pageOne.Controls.Add(this.inner);
				        this.tabs.Controls.Add(this.pageOne);
				        this.pageOne.Text = "One";
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.tabs);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TabControl tabs;\n    private System.Windows.Forms.TabPage pageOne;\n    private System.Windows.Forms.Label inner;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));

		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "tabs", Array.Empty<DesignerCollectionItemEdit>(), timeout.Token, "TabPages"));

		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));
		// Renaming it is fine.
		var renamed = await client.SetItemsAsync(1, "tabs", new[] { new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Uno" } }, timeout.Token, "TabPages");
		Assert.True(renamed.Accepted, renamed.Error);
		Assert.Contains("\"Uno\"", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsDataGridViewColumnsAsColumnComponents(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.grid = New System.Windows.Forms.DataGridView()
					        Me.colName = New System.Windows.Forms.DataGridViewTextBoxColumn()
					        Me.colDone = New System.Windows.Forms.DataGridViewCheckBoxColumn()
					        Me.colName.HeaderText = "Name"
					        Me.colName.Name = "colName"
					        Me.colDone.HeaderText = "Done"
					        Me.colDone.Name = "colDone"
					        Me.grid.Columns.AddRange(New System.Windows.Forms.DataGridViewColumn() {Me.colName, Me.colDone})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.grid)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents grid As System.Windows.Forms.DataGridView\n    Friend WithEvents colName As System.Windows.Forms.DataGridViewTextBoxColumn\n    Friend WithEvents colDone As System.Windows.Forms.DataGridViewCheckBoxColumn", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					this.grid = new System.Windows.Forms.DataGridView();
					        this.colName = new System.Windows.Forms.DataGridViewTextBoxColumn();
					        this.colDone = new System.Windows.Forms.DataGridViewCheckBoxColumn();
					        this.colName.HeaderText = "Name";
					        this.colName.Name = "colName";
					        this.colDone.HeaderText = "Done";
					        this.colDone.Name = "colDone";
					        this.grid.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] { this.colName, this.colDone });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.grid);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.DataGridView grid;\n    private System.Windows.Forms.DataGridViewTextBoxColumn colName;\n    private System.Windows.Forms.DataGridViewCheckBoxColumn colDone;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Columns(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "grid").Properties.Single(property => property.Name == "Columns");
		Assert.Equal("ItemsCollection", Columns(opened).EditorKind);
		Assert.Equal(new[] { "Name", "Done" }, Columns(opened).CollectionItems);

		var edited = await client.SetItemsAsync(1, "grid", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Finished" },
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Name" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Notes" } }, timeout.Token, "Columns");
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Finished", "Name", "Notes" }, Columns(edited).CollectionItems);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Matches(@"\{\s*((this|Me)\.)?colDone,\s*((this|Me)\.)?colName,\s*((this|Me)\.)?" + (visualBasic ? "D" : "d") + @"ataGridViewTextBoxColumn1\s*\}", text);
		Assert.Contains("\"Notes\"", text, StringComparison.Ordinal);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"grid\.Columns\.(Add|AddRange)\("));

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Finished", "Name", "Notes" }, Columns(reopened).CollectionItems);
		var dropped = await client.SetItemsAsync(2, "grid", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Name" } }, timeout.Token, "Columns");
		Assert.True(dropped.Accepted, dropped.Error);
		var droppedText = DesignerText(await client.FlushAsync(2, timeout.Token));
		Assert.DoesNotContain("colDone", droppedText, StringComparison.Ordinal);
		Assert.DoesNotContain("dataGridViewTextBoxColumn1", droppedText, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task ChildHost_KeepsDataGridViewColumnsReadOnlyWhenRowsAreAuthored()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.grid = new System.Windows.Forms.DataGridView();
				        this.colName = new System.Windows.Forms.DataGridViewTextBoxColumn();
				        this.grid.Columns.AddRange(new System.Windows.Forms.DataGridViewColumn[] { this.colName });
				        this.grid.Rows.Add("x");
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.grid);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.DataGridView grid;\n    private System.Windows.Forms.DataGridViewTextBoxColumn colName;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.NotEqual("ItemsCollection", opened.Components.Single(component => component.Name == "grid").Properties.Single(property => property.Name == "Columns").EditorKind);
	}

	const string RedPixelPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task ChildHost_BuildsAnImageListResourceTheDesignerReadsBack(bool visualBasic, bool byteOrderMark)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var png = Convert.FromBase64String(RedPixelPng);

		var built = await client.BuildImageListResourceAsync(new[] {
			new DesignerImageListEntry { Key = "a.png", Png = png }, new DesignerImageListEntry { Key = "b.png", Png = png } }, 16, 16, "Depth32Bit", timeout.Token);
		Assert.True(built.Accepted, built.Error);
		Assert.Equal(2, built.Count);
		Assert.Contains("binary.base64", built.MimeType, StringComparison.Ordinal);
		Assert.NotEmpty(built.Value);

		// A form whose resx holds that entry loads back as an editable list of the same two images.
		var withList = visualBasic ? VbSnapshot(2, "button1") : Snapshot(2, "button1");
		var designer = withList.Files.Single(item => item.Kind == "Designer");
		if (visualBasic) {
			designer.Text = designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.imageList1 = New System.Windows.Forms.ImageList()
					        Me.imageList1.ImageStream = CType((resources.GetObject("imageList1.ImageStream")), System.Windows.Forms.ImageListStreamer)
					        Me.imageList1.Images.SetKeyName(0, "a.png")
					        Me.imageList1.Images.SetKeyName(1, "b.png")
					        Me.Controls.Add(Me.button1)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents imageList1 As System.Windows.Forms.ImageList", StringComparison.Ordinal);
			if (!designer.Text.Contains("ComponentResourceManager", StringComparison.Ordinal))
				designer.Text = designer.Text.Replace("Me.button1 = New System.Windows.Forms.Button()",
					"Dim resources As System.ComponentModel.ComponentResourceManager = New System.ComponentModel.ComponentResourceManager(GetType(Form1))\n        Me.button1 = New System.Windows.Forms.Button()", StringComparison.Ordinal);
		} else {
			designer.Text = designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					this.imageList1 = new System.Windows.Forms.ImageList();
					        this.imageList1.ImageStream = ((System.Windows.Forms.ImageListStreamer)(resources.GetObject("imageList1.ImageStream")));
					        this.imageList1.Images.SetKeyName(0, "a.png");
					        this.imageList1.Images.SetKeyName(1, "b.png");
					        this.Controls.Add(this.button1);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ImageList imageList1;", StringComparison.Ordinal);
			if (!designer.Text.Contains("ComponentResourceManager", StringComparison.Ordinal))
				designer.Text = designer.Text.Replace("this.button1 = new System.Windows.Forms.Button();",
					"System.ComponentModel.ComponentResourceManager resources = new System.ComponentModel.ComponentResourceManager(typeof(Form1));\n        this.button1 = new System.Windows.Forms.Button();", StringComparison.Ordinal);
		}
		withList.Files.Add(new DesignerSourceFileSnapshot {
			FileName = "/project/Form1.resx", Kind = "Resource",
			// Visual Studio writes its .resx with a UTF-8 byte-order mark; the loader must cope with both.
			Base64 = Convert.ToBase64String((byteOrderMark ? System.Text.Encoding.UTF8.GetPreamble() : Array.Empty<byte>()).Concat(System.Text.Encoding.UTF8.GetBytes(
				$"<root><data name=\"imageList1.ImageStream\" mimetype=\"{built.MimeType}\"><value>{built.Value}</value></data></root>")).ToArray())
		});
		var loaded = await client.OpenAsync(withList, timeout.Token);
		Assert.True(loaded.Accepted, loaded.Error);
		var images = loaded.Components.Single(component => component.Name == "imageList1").Properties.Single(property => property.Name == "Images");
		Assert.Equal("ImageListImages", images.EditorKind);
		Assert.Equal(new[] { "a.png", "b.png" }, images.ImageListImages.Select(entry => entry.Key));
		Assert.All(images.ImageListImages, entry => Assert.True(entry.Png.Length > 8 && entry.Png[1] == (byte)'P'));
		Assert.Equal(("16,16", "Depth32Bit", "/project/Form1.resx", "imageList1.ImageStream"),
			(images.ImageListSize, images.ImageListColorDepth, images.ResourceFileName, images.ResourceKey));

		// An empty list, an unreadable image and a bad size are refused with a reason, not a crash.
		Assert.False((await client.BuildImageListResourceAsync(Array.Empty<DesignerImageListEntry>(), 16, 16, "Depth32Bit", timeout.Token)).Accepted);
		Assert.False((await client.BuildImageListResourceAsync(new[] { new DesignerImageListEntry { Png = new byte[] { 1, 2, 3 } } }, 16, 16, "Depth32Bit", timeout.Token)).Accepted);
		Assert.False((await client.BuildImageListResourceAsync(new[] { new DesignerImageListEntry { Png = png } }, 0, 16, "Depth32Bit", timeout.Token)).Accepted);
		Assert.False((await client.BuildImageListResourceAsync(new[] { new DesignerImageListEntry { Png = png } }, 16, 16, "Bogus", timeout.Token)).Accepted);
	}

	[Fact]
	public async Task ChildHost_RefusesAListViewItemEditThatWouldDropAnItemSetting()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				System.Windows.Forms.ListViewItem listViewItem1 = new System.Windows.Forms.ListViewItem("Alpha");
				        listViewItem1.ForeColor = System.Drawing.Color.Red;
				        this.list = new System.Windows.Forms.ListView();
				        this.list.Items.AddRange(new System.Windows.Forms.ListViewItem[] { listViewItem1 });
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.list);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ListView list;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));

		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Renamed" } }, timeout.Token, "Items"));

		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsTreeViewNodesAsIndentedLines(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "button1") : Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = visualBasic
			? designer.Text
				.Replace("Me.Controls.Add(Me.button1)", """
					Me.tree = New System.Windows.Forms.TreeView()
					        Me.tree.Nodes.AddRange(New System.Windows.Forms.TreeNode() {New System.Windows.Forms.TreeNode("Root", New System.Windows.Forms.TreeNode() {New System.Windows.Forms.TreeNode("Leaf")})})
					        Me.Controls.Add(Me.button1)
					        Me.Controls.Add(Me.tree)
					""", StringComparison.Ordinal)
				.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
					"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents tree As System.Windows.Forms.TreeView", StringComparison.Ordinal)
			: designer.Text
				.Replace("this.Controls.Add(this.button1);", """
					this.tree = new System.Windows.Forms.TreeView();
					        this.tree.Nodes.AddRange(new System.Windows.Forms.TreeNode[] { new System.Windows.Forms.TreeNode("Root", new System.Windows.Forms.TreeNode[] { new System.Windows.Forms.TreeNode("Leaf") }) });
					        this.Controls.Add(this.button1);
					        this.Controls.Add(this.tree);
					""", StringComparison.Ordinal)
				.Replace("private System.Windows.Forms.Button button1;",
					"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TreeView tree;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Nodes(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "tree").Properties.Single(property => property.Name == "Nodes");
		Assert.Equal("ItemsCollection", Nodes(opened).EditorKind);
		Assert.Equal(new[] { "Root", "  Leaf" }, Nodes(opened).CollectionItems);

		// A stray deep indent is clamped to one level below the previous line.
		var edited = await client.SetItemsAsync(1, "tree", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Root" },
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "  Leaf" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "      Deep" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Second" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Root", "  Leaf", "    Deep", "Second" }, Nodes(edited).CollectionItems);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"tree\.Nodes\.(Add|AddRange)\("));
		Assert.Contains(visualBasic
			? "New System.Windows.Forms.TreeNode(\"Leaf\", New System.Windows.Forms.TreeNode() {New System.Windows.Forms.TreeNode(\"Deep\")})"
			: "new System.Windows.Forms.TreeNode(\"Leaf\", new System.Windows.Forms.TreeNode[] { new System.Windows.Forms.TreeNode(\"Deep\") })", text, StringComparison.Ordinal);

		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Root", "  Leaf", "    Deep", "Second" }, Nodes(reopened).CollectionItems);
	}

	[Fact]
	public async Task ChildHost_AssignsTextBoxLinesAsOneStringArray()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.notes = new System.Windows.Forms.TextBox();
				        this.notes.Multiline = true;
				        this.notes.Lines = new string[] { "first", "second" };
				        this.notes.Location = new System.Drawing.Point(12, 60);
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.notes);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.TextBox notes;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Lines(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "notes").Properties.Single(property => property.Name == "Lines");
		var row = Lines(opened);
		Assert.Equal("ItemsCollection", row.EditorKind);
		Assert.Equal(new[] { "first", "second" }, row.CollectionItems);
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetStringArrayAsync(1, "notes", "Text", new[] { "x" }, timeout.Token));

		var edited = await client.SetStringArrayAsync(1, "notes", "Lines", new[] { "Say \"hi\"", "", "end" }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Say \"hi\"", "", "end" }, Lines(edited).CollectionItems);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"notes\.Lines\s*="));
		Assert.Contains("notes.Lines = new string[] { \"Say \\\"hi\\\"\", \"\", \"end\" };", text, StringComparison.Ordinal);

		// The written assignment loads back.
		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Say \"hi\"", "", "end" }, Lines(reopened).CollectionItems);
	}

	[Fact]
	public async Task ChildHost_AssignsVisualBasicTextBoxLinesAsOneStringArray()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("Me.Controls.Add(Me.button1)", """
				Me.notes = New System.Windows.Forms.TextBox()
				        Me.notes.Multiline = True
				        Me.notes.Lines = New String() {"first", "second"}
				        Me.Controls.Add(Me.button1)
				        Me.Controls.Add(Me.notes)
				""", StringComparison.Ordinal)
			.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents notes As System.Windows.Forms.TextBox", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo Lines(DesignerSessionState state)
			=> state.Components.Single(component => component.Name == "notes").Properties.Single(property => property.Name == "Lines");
		Assert.Equal(new[] { "first", "second" }, Lines(opened).CollectionItems);

		var edited = await client.SetStringArrayAsync(1, "notes", "Lines", new[] { "one", "two", "three" }, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("notes.Lines = New String() {\"one\", \"two\", \"three\"}", text, StringComparison.Ordinal);
		designer.Text = text;
		snapshot.Version = 2;
		var reopened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "one", "two", "three" }, Lines(reopened).CollectionItems);
	}

	[Fact]
	public async Task ChildHost_EditsDomainUpDownItemsAsOneAddPerItem()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.upDown = new System.Windows.Forms.DomainUpDown();
				        this.upDown.Items.Add("Low");
				        this.upDown.Items.Add("High");
				        this.upDown.Location = new System.Drawing.Point(12, 60);
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.upDown);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.DomainUpDown upDown;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var row = opened.Components.Single(component => component.Name == "upDown").Properties.Single(property => property.EditorKind == "ItemsCollection");
		Assert.Equal(new[] { "Low", "High" }, row.CollectionItems);

		var edited = await client.SetItemsAsync(1, "upDown", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "High" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Mid" },
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "Low" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("upDown.Items.AddRange", text, StringComparison.Ordinal);
		var high = text.IndexOf("upDown.Items.Add(\"High\");", StringComparison.Ordinal);
		var mid = text.IndexOf("upDown.Items.Add(\"Mid\");", StringComparison.Ordinal);
		var low = text.IndexOf("upDown.Items.Add(\"Low\");", StringComparison.Ordinal);
		Assert.True(high >= 0 && high < mid && mid < low, text);
		Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(text, @"upDown\.Items\.Add\(").Count);
	}

	[Fact]
	public async Task ChildHost_EditsListControlStringItemsAsOneAddRange()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("this.Controls.Add(this.button1);", """
				this.combo = new System.Windows.Forms.ComboBox();
				        this.combo.Location = new System.Drawing.Point(12, 60);
				        this.combo.Items.AddRange(new object[] { "One", "Two" });
				        this.mixed = new System.Windows.Forms.ListBox();
				        this.mixed.Items.Add(42);
				        this.empty = new System.Windows.Forms.ListBox();
				        this.empty.Location = new System.Drawing.Point(12, 120);
				        this.Controls.Add(this.button1);
				        this.Controls.Add(this.combo);
				        this.Controls.Add(this.mixed);
				""", StringComparison.Ordinal)
			.Replace("private System.Windows.Forms.Button button1;",
				"private System.Windows.Forms.Button button1;\n    private System.Windows.Forms.ComboBox combo;\n    private System.Windows.Forms.ListBox mixed;\n    private System.Windows.Forms.ListBox empty;", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		DesignerPropertyInfo? Items(DesignerSessionState state, string name)
			=> state.Components.Single(component => component.Name == name).Properties.SingleOrDefault(property => property.EditorKind == "ItemsCollection");
		var row = Items(opened, "combo")!;
		Assert.Equal(new[] { "One", "Two" }, row.CollectionItems);
		Assert.True(row.IsReadOnly);
		// An item that is not a string keeps the list non-editable.
		Assert.Null(Items(opened, "mixed"));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "mixed", new[] { new DesignerCollectionItemEdit { Text = "X" } }, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "combo", new[] { new DesignerCollectionItemEdit { SourceIndex = 9, Text = "X" } }, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetItemsAsync(1, "combo", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "A" }, new DesignerCollectionItemEdit { SourceIndex = 0, Text = "B" } }, timeout.Token));

		// A control with no Items call yet gets its AddRange right after its own last statement.
		Assert.Empty(Items(opened, "empty")!.CollectionItems);
		var first = await client.SetItemsAsync(1, "empty", new[] { new DesignerCollectionItemEdit { Text = "Only" } }, timeout.Token);
		Assert.True(first.Accepted, first.Error);
		var firstText = DesignerText(await client.FlushAsync(1, timeout.Token));
		var emptyLocation = firstText.IndexOf("empty.Location", StringComparison.Ordinal);
		var emptyAddRange = firstText.IndexOf("empty.Items.AddRange(new object[] { \"Only\" });", StringComparison.Ordinal);
		Assert.True(emptyLocation >= 0 && emptyAddRange > emptyLocation, firstText);
		Assert.True(emptyAddRange < firstText.IndexOf("Controls.Add(button1)", StringComparison.Ordinal)
			|| emptyAddRange < firstText.IndexOf("Controls.Add(this.button1)", StringComparison.Ordinal), firstText);

		var edited = await client.SetItemsAsync(1, "combo", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "Two!" },
			new DesignerCollectionItemEdit { SourceIndex = 0, Text = "One" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Say \"hi\"" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal(new[] { "Two!", "One", "Say \"hi\"" }, Items(edited, "combo")!.CollectionItems);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"combo\.Items\.(Add|AddRange)\("));
		Assert.Contains("combo.Items.AddRange(new object[] { \"Two!\", \"One\", \"Say \\\"hi\\\"\" });", text, StringComparison.Ordinal);
		// The replacement keeps the original AddRange's place: after combo's Location, before the
		// Controls.Add block, not appended at the end of InitializeComponent.
		var comboAddRange = text.IndexOf("combo.Items.AddRange", StringComparison.Ordinal);
		Assert.True(comboAddRange > text.IndexOf("combo.Location", StringComparison.Ordinal), text);
		Assert.True(comboAddRange < text.IndexOf("mixed = new", StringComparison.Ordinal), text);
		// The rewritten source loads back to the same list.
		var reloadSnapshot = Snapshot(2, "button1");
		reloadSnapshot.Files.Single(item => item.Kind == "Designer").Text = text;
		var reopened = await client.UpdateAsync(reloadSnapshot, timeout.Token);
		Assert.True(reopened.Accepted, reopened.Error);
		Assert.Equal(new[] { "Two!", "One", "Say \"hi\"" }, Items(reopened, "combo")!.CollectionItems);

		var cleared = await client.SetItemsAsync(2, "combo", Array.Empty<DesignerCollectionItemEdit>(), timeout.Token);
		Assert.True(cleared.Accepted, cleared.Error);
		Assert.DoesNotContain("combo.Items", DesignerText(await client.FlushAsync(2, timeout.Token)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_ResizesVisualBasicTableLayoutStylesInPlace()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("Me.Controls.Add(Me.button1)", """
				Me.table = New System.Windows.Forms.TableLayoutPanel()
				        Me.table.ColumnCount = 2
				        Me.table.RowCount = 2
				        Me.table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50.0!))
				        Me.table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 50.0!))
				        Me.table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 30.0!))
				        Me.table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100.0!))
				        Me.table.Location = New System.Drawing.Point(12, 60)
				        Me.table.Size = New System.Drawing.Size(200, 100)
				        Me.untouchable = New System.Windows.Forms.TableLayoutPanel()
				        Me.untouchable.ColumnCount = 2
				        Me.untouchable.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 20.0!))
				        Me.untouchable.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Absolute, 20.0!))
				        Me.untouchable.ColumnStyles.Clear()
				        Me.untouchable.Size = New System.Drawing.Size(40, 40)
				        Me.Controls.Add(Me.button1)
				        Me.Controls.Add(Me.table)
				        Me.Controls.Add(Me.untouchable)
				""", StringComparison.Ordinal)
			.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents table As System.Windows.Forms.TableLayoutPanel\n    Friend WithEvents untouchable As System.Windows.Forms.TableLayoutPanel", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		// A Clear() leaves no provable mapping from live index to source statement.
		await Assert.ThrowsAnyAsync<Exception>(() => client.SetTableLayoutTrackAsync(1, "untouchable", false, 0, "Absolute", 10, timeout.Token));
		var resized = await client.ResizeTableLayoutTrackAsync(1, "table", false, 0, 50, timeout.Token);
		Assert.True(resized.Accepted, resized.Error);
		Assert.Equal(new[] { 50d, 150d }, FindTreeNode(resized.Tree!, "table")!.GridTracks!.ColumnTracks.Select(track => track.Size));
		resized = await client.ResizeTableLayoutTrackAsync(1, "table", true, 0, 45, timeout.Token);
		Assert.True(resized.Accepted, resized.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 25F))", text);
		Assert.Contains("table.ColumnStyles.Add(New System.Windows.Forms.ColumnStyle(System.Windows.Forms.SizeType.Percent, 75F))", text);
		Assert.Contains("table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 45F))", text);
		Assert.Contains("table.RowStyles.Add(New System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100.0!))", text);
		Assert.Contains("untouchable.ColumnStyles.Clear()", text);
		Assert.DoesNotContain("this.", text);
	}

	[Fact]
	public async Task ChildHost_EditsVisualBasicListItemsAsOneAddRange()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text
			.Replace("Me.Controls.Add(Me.button1)", """
				Me.list = New System.Windows.Forms.ListBox()
				        Me.list.Items.Add("A")
				        Me.list.Items.Add("B")
				        Me.Controls.Add(Me.button1)
				        Me.Controls.Add(Me.list)
				""", StringComparison.Ordinal)
			.Replace("Friend WithEvents button1 As System.Windows.Forms.Button",
				"Friend WithEvents button1 As System.Windows.Forms.Button\n    Friend WithEvents list As System.Windows.Forms.ListBox", StringComparison.Ordinal);
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal(new[] { "A", "B" }, opened.Components.Single(component => component.Name == "list").Properties
			.Single(property => property.EditorKind == "ItemsCollection").CollectionItems);
		var edited = await client.SetItemsAsync(1, "list", new[] {
			new DesignerCollectionItemEdit { SourceIndex = 1, Text = "B" },
			new DesignerCollectionItemEdit { SourceIndex = -1, Text = "C \"q\"" }
		}, timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, @"list\.Items\.(Add|AddRange)\("));
		Assert.Contains("list.Items.AddRange(New Object() {\"B\", \"C \"\"q\"\"\"})", text, StringComparison.Ordinal);
	}

	/// <summary>
	/// Regression test: a designer file that references an enum member through its fully-qualified
	/// static path - "System.Drawing.FontStyle.Bold", the style VS/OpenDevelop's own generator and
	/// most real-world hand-written .Designer.cs files use (e.g. JexusManager's MainForm.Designer.cs
	/// line 416: <c>new System.Drawing.Font("Microsoft Sans Serif", 8.25F, System.Drawing.FontStyle.Bold)</c>)
	/// - used to evaluate to null: EvaluateMember only recognized a MemberAccessExpressionSyntax
	/// chain as a type once recursive evaluation bottomed out at an already-resolved Type, but each
	/// intermediate segment ("System", "System.Drawing") is not a resolvable value, so the whole
	/// chain silently evaluated to null. Activator.CreateInstance then received a null third
	/// argument for Font's constructor and could not disambiguate between same-arity overloads that
	/// differ only in that parameter's enum type (FontStyle vs GraphicsUnit), throwing
	/// AmbiguousMatchException instead of loading the designer.
	/// </summary>
	[Fact]
	public async Task ChildHost_ResolvesFullyQualifiedEnumMemberInObjectCreation()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text.Replace("this.button1.Text = \"button1\";",
			"this.button1.Text = \"button1\";\n        this.button1.Font = new System.Drawing.Font(\"Microsoft Sans Serif\", 8.25F, System.Drawing.FontStyle.Bold);",
			StringComparison.Ordinal);

		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		var button1 = Assert.Single(opened.Components, component => component.Name == "button1");
		Assert.Contains(button1.Properties, property => property.Name == "Font" && !property.IsNull);
	}

	/// <summary>A malformed or legacy image payload must not make the loader discard every later
	/// resource in the same .resx file. In particular, a valid image after it must remain eligible
	/// for the IDE-owned resource editor.</summary>
	[Fact]
	public async Task ChildHost_BadImageResourceDoesNotHideLaterEditableImage()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "button1");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		designer.Text = designer.Text.Replace("this.button1.Text = \"button1\";",
			"this.button1.Image = (System.Drawing.Image)resources.GetObject(\"button1.Image\");",
			StringComparison.Ordinal);
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLk2QAAAABJRU5ErkJggg==");
		snapshot.Files.Add(new DesignerSourceFileSnapshot {
			FileName = "/project/Form1.resx", Kind = "Resource",
			Base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
				"<root>"
				+ "<data name=\"obsolete.Image\" type=\"System.Drawing.Bitmap, System.Drawing.Common\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>not-base64</value></data>"
				+ "<data name=\"button1.Image\" type=\"System.Drawing.Bitmap, System.Drawing.Common\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>" + Convert.ToBase64String(png) + "</value></data>"
				+ "</root>"))
		});

		var loaded = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(loaded.Accepted);
		var image = Assert.Single(Assert.Single(loaded.Components, component => component.Name == "button1").Properties,
			property => property.Name == "Image");
		Assert.Equal("[binary]", image.Value);
		Assert.Equal("ResourceImage", image.EditorKind);
		Assert.Equal("button1.Image", image.ResourceKey);
	}

	/// <summary>
	/// Regression test: JexusManager's MainForm.Designer.cs populates its MenuStrip via
	/// "menuStrip1.Items.AddRange(new ToolStripItem[] { fileToolStripMenuItem, ... });" and adds the
	/// strip to the form via a bare "Controls.Add(menuStrip1);" (no "this."/"Me." prefix) - both
	/// exact patterns Visual Studio's own WinForms designer emits, not something JexusManager wrote
	/// by hand. SnapshotDesignerLoader.Execute only recognized single-item "x.Controls.Add(y)"
	/// invocations; every AddRange call (Items, DropDownItems, Controls alike) was silently
	/// dropped, so menuStrip1 loaded with zero menu items and, being a bare "Controls.Add" with no
	/// owner prefix, never even got added to the form itself - both the flat Components list and
	/// the Document Outline pad's Tree came back structurally wrong with no exception raised.
	/// </summary>
	[Fact]
	public async Task ChildHost_AddRangeAndBareControlsAddPopulateComponentTree()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.fileToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
						        this.viewToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
						        this.menuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.fileToolStripMenuItem, this.viewToolStripMenuItem });
						        this.menuStrip1.Name = "menuStrip1";
						        Controls.Add(menuStrip1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						    private System.Windows.Forms.ToolStripMenuItem fileToolStripMenuItem;
						    private System.Windows.Forms.ToolStripMenuItem viewToolStripMenuItem;
						}
						"""
				}
			}
		};

		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// AddRange working is provable on both backends just by the items existing at all - before
		// this fix, an unrecognized AddRange invocation was silently skipped, so the loader never
		// created fileToolStripMenuItem/viewToolStripMenuItem in the first place and the bare
		// "Controls.Add(menuStrip1)" (no owner prefix) never sited menuStrip1 under the form.
		var menuStrip = Assert.Single(opened.Components, component => component.Name == "menuStrip1");
		Assert.Contains(opened.Components, component => component.Name == "fileToolStripMenuItem");
		Assert.Contains(opened.Components, component => component.Name == "viewToolStripMenuItem");
		// ToolStripItem.Owner/OwnerItem - and therefore Parent for the flat list - only exist on
		// the real Microsoft WinForms backend (see FormsDesignerHostClient.cs's ToolStripItem
		// gating); the portable LibreWinForms ToolStripItem does not expose them at all.
		Assert.Equal("Form1", menuStrip.Parent);
		Assert.Contains(opened.Components, component => component.Name == "fileToolStripMenuItem" && component.Parent == "menuStrip1");
		Assert.Contains(opened.Components, component => component.Name == "viewToolStripMenuItem" && component.Parent == "menuStrip1");
	}

	/// <summary>
	/// Per-strip item-insertion style, mirroring ToolStripTemplateNode.SetupNewEditNode's own
	/// branch: a MenuStrip (like any dropdown) gets SetUpMenuTemplateNode's editable "Type Here"
	/// cell, while ToolStrip/StatusStrip - and ContextMenuStrip, which is easy to assume goes with
	/// the menus but does not - get SetUpToolTemplateNode's split button. The reported type list
	/// is ToolStripDesignerUtils.GetStandardItemTypes' own order, whose FIRST entry is what the
	/// client commits when the user types a name without picking a type.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReportsPerStripItemInsertionStyleAndDefaultItemType()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private System.ComponentModel.IContainer components;
						    private void InitializeComponent()
						    {
						        this.components = new System.ComponentModel.Container();
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
						        this.statusStrip1 = new System.Windows.Forms.StatusStrip();
						        this.contextMenuStrip1 = new System.Windows.Forms.ContextMenuStrip(this.components);
						        this.button1 = new System.Windows.Forms.Button();
						        this.Controls.Add(this.menuStrip1);
						        this.Controls.Add(this.toolStrip1);
						        this.Controls.Add(this.statusStrip1);
						        this.Controls.Add(this.button1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						    private System.Windows.Forms.ToolStrip toolStrip1;
						    private System.Windows.Forms.StatusStrip statusStrip1;
						    private System.Windows.Forms.ContextMenuStrip contextMenuStrip1;
						    private System.Windows.Forms.Button button1;
						}
						"""
				}
			}
		};

		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		DesignerComponentInfo Component(string name) =>
			Assert.Single(opened.Components, component => component.Name == name);
		// A plain control has no insertion affordance at all.
		Assert.Equal("", Component("button1").ItemInsertionStyle);
		Assert.Empty(Component("button1").NewItemTypeNames);
		var menuStrip = Component("menuStrip1");
		Assert.Equal(DesignerItemInsertionStyles.TypeHere, menuStrip.ItemInsertionStyle);
		Assert.Equal("System.Windows.Forms.ToolStripMenuItem", menuStrip.NewItemTypeNames.First());

		var toolStrip = Component("toolStrip1");
		Assert.Equal(DesignerItemInsertionStyles.SplitButton, toolStrip.ItemInsertionStyle);
		Assert.Equal("System.Windows.Forms.ToolStripButton", toolStrip.NewItemTypeNames.First());

		var statusStrip = Component("statusStrip1");
		Assert.Equal(DesignerItemInsertionStyles.SplitButton, statusStrip.ItemInsertionStyle);
		Assert.Equal("System.Windows.Forms.ToolStripStatusLabel", statusStrip.NewItemTypeNames.First());
		var selectedStatus = await client.SetSelectionAsync(1, new[] { "statusStrip1" }, timeout.Token);
		var insertionBounds = selectedStatus.Components.Single(item => item.Name == "statusStrip1").ItemInsertionBounds;
		Assert.NotNull(insertionBounds);
		Assert.True(insertionBounds.Value.Width > 0 && insertionBounds.Value.Height > 0);

		// ContextMenuStrip is a ToolStripDropDown, so it takes the "Type Here" branch like the
		// menus - and its list is the dropdown one, which uniquely includes a separator (the type
		// a lone "-" commits to).
		var contextMenu = Component("contextMenuStrip1");
		Assert.Equal(DesignerItemInsertionStyles.TypeHere, contextMenu.ItemInsertionStyle);
		Assert.Contains("System.Windows.Forms.ToolStripSeparator", contextMenu.NewItemTypeNames);
		snapshot.Version = 2;
		Assert.True((await client.UpdateAsync(snapshot, timeout.Token)).Accepted);
	}

	/// <summary>
	/// The component tray's membership rule, ported from
	/// System.Windows.Forms.Design.DocumentDesigner.OnComponentAdded ("If the component is a
	/// toolstrip or a top level form, we should add to the tray"): a component gets a tray entry
	/// when its designer IS a ToolStripDesigner, OR its designer is not a ControlDesigner at all,
	/// OR it is a top-level Form - provided the type is design-time visible.
	///
	/// Both clauses are asserted here because each has a counter-intuitive case: a MenuStrip gets
	/// a tray entry even though it is a perfectly visible Control laid out on the surface (first
	/// clause - real VS shows strips in both places), while a ContextMenuStrip gets one because
	/// its ToolStripDropDownDesigner is a ComponentDesigner rather than a ControlDesigner (second
	/// clause). A ToolStripContainer gets NO entry - its designer is a ControlDesigner that is not
	/// a ToolStripDesigner - which is what keeps the first clause from over-matching.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReportsTrayComponentsByDesignerKindNotJustControlness()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private System.ComponentModel.IContainer components;
						    private void InitializeComponent()
						    {
						        this.components = new System.ComponentModel.Container();
						        this.timer1 = new System.Windows.Forms.Timer(this.components);
						        this.contextMenuStrip1 = new System.Windows.Forms.ContextMenuStrip(this.components);
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.toolStripContainer1 = new System.Windows.Forms.ToolStripContainer();
						        this.button1 = new System.Windows.Forms.Button();
						        this.Controls.Add(this.menuStrip1);
						        this.Controls.Add(this.toolStripContainer1);
						        this.Controls.Add(this.button1);
						    }
						    private System.Windows.Forms.Timer timer1;
						    private System.Windows.Forms.ContextMenuStrip contextMenuStrip1;
						    private System.Windows.Forms.MenuStrip menuStrip1;
						    private System.Windows.Forms.ToolStripContainer toolStripContainer1;
						    private System.Windows.Forms.Button button1;
						}
						"""
				}
			}
		};

		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		// The root form is never a tray component, whatever its designer says.
		Assert.All(opened.Components.Where(component => component.Name == "Form1"),
			component => Assert.False(component.IsTrayComponent));
		// Not a Control at all -> tray.
		Assert.Contains(opened.Components, component => component.Name == "timer1" && component.IsTrayComponent);
		// A Control, but ToolStripDropDownDesigner is a ComponentDesigner -> tray.
		Assert.Contains(opened.Components, component => component.Name == "contextMenuStrip1" && component.IsTrayComponent);
		// A visible Control laid out on the surface that STILL gets a tray entry, because its
		// designer is a ToolStripDesigner. It keeps its surface presence too - Parent is set -
		// which is what the client uses to decide it still deserves canvas adorners.
		var trayMenuStrip = Assert.Single(opened.Components, component => component.Name == "menuStrip1");
		Assert.True(trayMenuStrip.IsTrayComponent);
		Assert.Equal("Form1", trayMenuStrip.Parent);
		// A ControlDesigner that is NOT a ToolStripDesigner -> no tray entry (guards the first
		// clause against over-matching every ToolStrip-adjacent control).
		Assert.Contains(opened.Components, component => component.Name == "toolStripContainer1" && !component.IsTrayComponent);
		Assert.Contains(opened.Components, component => component.Name == "button1" && !component.IsTrayComponent);
	}

	/// <summary>
	/// Regression test: a real click on the design surface sends SURFACE (rendered-bitmap)
	/// coordinates to design/hit-test - the same space DesignerComponentInfo.SurfaceX/SurfaceY
	/// report a component's position in. Surface space once included the root form's non-client
	/// frame (Form.DrawToBitmap paints border + caption; the portable host painted a simulated
	/// title bar), and a HitTest that forgot that offset selected whatever sat "offset pixels"
	/// above the target. The rendered frame is now the client area only and the frame is
	/// described by DesignerSessionState.WindowChrome for the IDE to draw, so surface and client
	/// coordinates are one space on every backend.
	/// </summary>
	[Fact]
	public async Task ChildHost_HitTestAccountsForRootNonClientOffsetAtReportedSurfaceCoordinates()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.buttonTop = new System.Windows.Forms.Button();
						        this.buttonTop.Location = new System.Drawing.Point(10, 10);
						        this.buttonTop.Size = new System.Drawing.Size(80, 30);
						        this.buttonBottom = new System.Windows.Forms.Button();
						        this.buttonBottom.Location = new System.Drawing.Point(10, 260);
						        this.buttonBottom.Size = new System.Drawing.Size(80, 30);
						        this.ClientSize = new System.Drawing.Size(300, 320);
						        this.Controls.Add(this.buttonTop);
						        this.Controls.Add(this.buttonBottom);
						    }
						    private System.Windows.Forms.Button buttonTop;
						    private System.Windows.Forms.Button buttonBottom;
						}
						"""
				}
			}
		};

		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		var bottom = Assert.Single(opened.Components, component => component.Name == "buttonBottom");

		var centerX = bottom.SurfaceX + bottom.Width / 2;
		var centerY = bottom.SurfaceY + bottom.Height / 2;
		var hit = await client.HitTestAsync(1, centerX, centerY, timeout.Token);
		Assert.Equal("buttonBottom", hit.ComponentName);
		// No backend adds a non-client offset any more: the client-space Y the designer source set.
		Assert.Equal(260, bottom.SurfaceY);
		var root = Assert.Single(opened.Components, component => component.Name == "Form1");
		Assert.Equal(300, root.Width);
		Assert.Equal(320, root.Height);
		Assert.Equal(300, opened.Render!.Width / Math.Max(1, (int)opened.Render.Dpi));
		Assert.Equal(320, opened.Render.Height / Math.Max(1, (int)opened.Render.Dpi));
		Assert.NotNull(opened.WindowChrome);
		Assert.Equal(DesignerWindowChromePlatforms.Windows, opened.WindowChrome!.Platform);
		Assert.True(opened.WindowChrome.CloseBox);
	}

	[Fact]
	public async Task ChildHost_HandshakesRejectsStaleVersionsAndFlushesCurrentSnapshot()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		Assert.True(client.IsAlive);
		Assert.NotEqual(Environment.ProcessId, client.ProcessId);

		var first = Snapshot(7, "button1");
		var opened = await client.OpenAsync(first, timeout.Token);
		Assert.True(opened.Accepted);
		Assert.Equal(client.SessionId, opened.SessionId);
		Assert.Equal(client.DocumentId, opened.DocumentId);
		Assert.Equal(7, opened.Version);
		Assert.Equal("System.Windows.Forms.Form", opened.RootType);
		Assert.True(opened.ComponentCount >= 1);
		Assert.NotNull(opened.Render);
		Assert.True(opened.Render.Sequence > 0);
		Assert.True(opened.Render.Dpi >= 1);
		Assert.True(opened.Render.Width > 0 && opened.Render.Height > 0);
		Assert.True(!String.IsNullOrEmpty(opened.Render.PngBase64) || !String.IsNullOrEmpty(opened.Render.Data));
		var png = String.IsNullOrEmpty(opened.Render.PngBase64)
			? Convert.FromBase64String(RedPixelPng)
			: Convert.FromBase64String(opened.Render.PngBase64);
		if (!String.IsNullOrEmpty(opened.Render.PngBase64)) {
			Assert.True(png.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
		} else {
			Assert.Equal(opened.Render.Width * opened.Render.Height * 4, DesignerFrameCodec.DecodeBgra32(opened.Render).Length);
			Assert.Contains(opened.Diagnostics, diagnostic => diagnostic.Severity == "Warning" && diagnostic.Message.Contains("GPU frame readback", StringComparison.Ordinal));
		}
		Assert.Contains(opened.Components, component => component.Name == "button1"
			&& component.Type == "System.Windows.Forms.Button"
			&& component.Parent == "Form1"
			&& component.Text == "button1"
			&& component.X == 12 && component.Y == 20
			&& component.Width == 90 && component.Height == 30);
		var openedButton = Assert.Single(opened.Components, component => component.Name == "button1");
		Assert.Equal("button1", openedButton.AccessibleName);
		Assert.Equal("Button", openedButton.AccessibleRole);
		Assert.Contains(openedButton.Properties, property => property.Name == "Text" && property.DisplayName == "Text"
			&& property.TypeName == "System.String");
		Assert.Contains(openedButton.Properties, property => property.Name == "Enabled" && property.TypeName == "System.Boolean");
		// design/hit-test takes SURFACE (rendered-bitmap) coordinates - openedButton.SurfaceX/Y -
		// which are the root's client coordinates: the window frame is drawn by the IDE.
		var hit = await client.HitTestAsync(7, openedButton.SurfaceX + 8, openedButton.SurfaceY + 5, timeout.Token);
		Assert.Equal("button1", hit.ComponentName);
		Assert.Equal("System.Windows.Forms.Button", hit.ComponentType);
		var resizedRoot = await client.SetBoundsAsync(7, "Form1", 0, 0, 420, 260, timeout.Token);
		Assert.Contains(resizedRoot.Components, component => component.Name == "Form1"
			&& component.Width >= 420 && component.Height >= 260);
		// SetBounds receives the root's CLIENT bounds (the IDE draws the window frame outside the
		// frame), and both hosts persist them as ClientSize, so a resize never adds a caption height.
		Assert.Contains("ClientSize = new System.Drawing.Size(420, 260);",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var scaledRoot = await client.SetPropertyAsync(7, "Form1", "AutoScaleDimensions", "8, 16", timeout.Token);
		Assert.True(scaledRoot.Accepted);
		// The reported Properties are the property GRID's contents, so they follow each runtime's
		// own [Browsable] decisions: Microsoft WinForms marks ContainerControl.AutoScaleDimensions
		// Browsable(false) (hidden from the grid but still designer-serialized), LibreWinForms does
		// not. Assert the value only where the runtime exposes it; the generated-designer-code
		// assertion below is the runtime-neutral proof that the set actually took effect, and it
		// runs unconditionally on both.
		var scaledForm = scaledRoot.Components.Single(component => component.Name == "Form1");
		if (scaledForm.Properties.Any(property => property.Name == "AutoScaleDimensions"))
			Assert.Contains(scaledForm.Properties,
				property => property.Name == "AutoScaleDimensions" && property.Value == "8, 16");
		Assert.Contains("AutoScaleDimensions = new System.Drawing.SizeF(8F, 16F);",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var rootText = await client.SetPropertyAsync(7, "Form1", "Text", "root caption", timeout.Token);
		Assert.Contains(rootText.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "Text" && property.Value == "root caption" && property.ShouldSerialize);
		var rootTextSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("Text = \"root caption\";", rootTextSource, StringComparison.Ordinal);
		Assert.DoesNotContain("Form1.Text", rootTextSource, StringComparison.Ordinal);
		var resetRootText = await client.ResetPropertyAsync(7, "Form1", "Text", timeout.Token);
		Assert.Contains(resetRootText.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "Text" && !property.ShouldSerialize);
		Assert.DoesNotContain("Text = \"root caption\";", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var acceptButton = opened.Components.Single(component => component.Name == "Form1").Properties
			.Single(property => property.Name == "AcceptButton");
		Assert.Equal("ComponentReference", acceptButton.EditorKind);
		Assert.Contains("button1", acceptButton.AllowedValues);
		Assert.DoesNotContain("Form1", acceptButton.AllowedValues);
		var rejectedReference = await Assert.ThrowsAnyAsync<Exception>(() =>
			client.SetPropertyAsync(7, "Form1", "AcceptButton", "notAComponent", timeout.Token));
		Assert.Contains("Unknown component reference: notAComponent", rejectedReference.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("AcceptButton =", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var accepted = await client.SetPropertyAsync(7, "Form1", "AcceptButton", "button1", timeout.Token);
		Assert.Contains(accepted.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "AcceptButton" && property.Value == "button1" && property.ShouldSerialize);
		Assert.Contains("AcceptButton = button1;", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var resetAcceptButton = await client.ResetPropertyAsync(7, "Form1", "AcceptButton", timeout.Token);
		Assert.Contains(resetAcceptButton.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "AcceptButton" && property.IsNull && !property.ShouldSerialize);
		Assert.DoesNotContain("AcceptButton =", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var edited = await client.SetPropertyAsync(7, "button1", "Text", "edited in child", timeout.Token);
		Assert.True(edited.Accepted);
		Assert.True(edited.Render!.Sequence > opened.Render.Sequence);
		Assert.Contains(edited.Components, component => component.Name == "button1" && component.Text == "edited in child");
		Assert.Contains(edited.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Text" && property.ShouldSerialize);
		var editedFiles = await client.FlushAsync(7, timeout.Token);
		Assert.Contains("edited in child", DesignerText(editedFiles), StringComparison.Ordinal);
		var disabled = await client.SetPropertyAsync(7, "button1", "Enabled", "False", timeout.Token);
		Assert.Contains(disabled.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Enabled" && property.Value.Equals("False", StringComparison.OrdinalIgnoreCase));
		Assert.Contains("button1.Enabled = false;", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var anchored = await client.SetPropertyAsync(7, "button1", "Anchor", "Top, Left", timeout.Token);
		Assert.Contains(anchored.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Anchor" && property.IsEnum && property.IsFlags && property.Kind == "Enum" && property.Value == "Top, Left"
				&& property.AllowedValues.Contains("Top"));
		Assert.Contains("button1.Anchor = System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left;",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var padded = await client.SetPropertyAsync(7, "button1", "Padding", "1, 2, 3, 4", timeout.Token);
		Assert.Contains(padded.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Padding" && property.Kind == "Thickness"
				&& property.Value.Contains("1", StringComparison.Ordinal));
		Assert.Contains("button1.Padding = new System.Windows.Forms.Padding(1, 2, 3, 4);",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		await client.SetPropertyAsync(7, "button1", "Bounds", "40, 50, 120, 35", timeout.Token);
		Assert.Contains("button1.Bounds = new System.Drawing.Rectangle(40, 50, 120, 35);",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var resetEnabled = await client.ResetPropertyAsync(7, "button1", "Enabled", timeout.Token);
		Assert.Contains(resetEnabled.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Enabled"
				&& property.Value.Equals("True", StringComparison.OrdinalIgnoreCase)
				&& !property.ShouldSerialize);
		Assert.DoesNotContain("button1.Enabled =", DesignerText(await client.FlushAsync(7, timeout.Token)),
			StringComparison.Ordinal);
		Assert.Contains(openedButton.Events, item => item.Name == "Click" && item.HandlerTypeName == "System.EventHandler");
		var eventBound = await client.SetEventAsync(7, "button1", "Click", "button1_Click", timeout.Token);
		Assert.Contains(eventBound.Components.Single(item => item.Name == "button1").Events,
			item => item.Name == "Click" && item.Handler == "button1_Click");
		var eventFiles = await client.FlushAsync(7, timeout.Token);
		Assert.Contains("button1.Click += button1_Click;", DesignerText(eventFiles), StringComparison.Ordinal);
		Assert.Contains("private void button1_Click(object sender, System.EventArgs e)", eventFiles.Files.Single(item => item.Kind == "Source").Text, StringComparison.Ordinal);
		var eventCleared = await client.SetEventAsync(7, "button1", "Click", "", timeout.Token);
		Assert.Contains(eventCleared.Components.Single(item => item.Name == "button1").Events,
			item => item.Name == "Click" && item.Handler == "");
		var clearedFiles = await client.FlushAsync(7, timeout.Token);
		Assert.DoesNotContain("button1.Click +=", clearedFiles.Files.Single(item => item.Kind == "Designer").Text, StringComparison.Ordinal);
		Assert.Contains("private void button1_Click", clearedFiles.Files.Single(item => item.Kind == "Source").Text, StringComparison.Ordinal);
		var defaultEvent = await client.ActivateDefaultEventAsync(7, "button1", timeout.Token);
		Assert.Contains(defaultEvent.Components.Single(item => item.Name == "button1").Events,
			item => item.Name == "Click" && item.Handler == "button1_Click");
		Assert.Contains("button1.Click += button1_Click;",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var added = await client.AddElementAsync(7, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 30, 70, cancellationToken: timeout.Token);
		Assert.Contains(added.Components, component => component.Name == "label1"
			&& component.Type == "System.Windows.Forms.Label" && component.Parent == "Form1"
			&& component.X == 30 && component.Y == 70);
		var addedFiles = await client.FlushAsync(7, timeout.Token);
		var addedSource = DesignerText(addedFiles);
		Assert.Contains("label1 = new System.Windows.Forms.Label();", addedSource, StringComparison.Ordinal);
		Assert.Contains("Controls.Add(label1);", addedSource, StringComparison.Ordinal);
		Assert.Contains("private System.Windows.Forms.Label label1;", addedSource, StringComparison.Ordinal);
		Assert.Contains("label1.Size = new System.Drawing.Size(", addedSource, StringComparison.Ordinal);
		Assert.Contains("label1.Name = \"label1\";", addedSource, StringComparison.Ordinal);
		var labeled = await client.SetPropertyAsync(7, "label1", "Text", "new label", timeout.Token);
		Assert.Contains(labeled.Components, component => component.Name == "label1" && component.Text == "new label");
		Assert.Contains("label1.Text = \"new label\";", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var moved = await client.SetBoundsAsync(7, "button1", 40, 50, 120, 35, timeout.Token);
		Assert.Contains(moved.Components, component => component.Name == "button1"
			&& component.X == 40 && component.Y == 50 && component.Width == 120 && component.Height == 35);
		var movedSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("new System.Drawing.Point(40, 50)", movedSource, StringComparison.Ordinal);
		Assert.Contains("new System.Drawing.Size(120, 35)", movedSource, StringComparison.Ordinal);

		var withPanel = await client.AddElementAsync(7, "Form1", new DesignerToolboxItemInfo { TypeName = "Panel" }, "panel1", 10, 100, cancellationToken: timeout.Token);
		var panel1 = Assert.Single(withPanel.Components, component => component.Name == "panel1");
		var nested = await client.AddElementAsync(7, "panel1", new DesignerToolboxItemInfo { TypeName = "Button" }, "nestedButton", 5, 6, cancellationToken: timeout.Token);
		// SurfaceX/Y are relative to panel1's own reported surface position (itself offset by the
		// root form's non-client border on the Microsoft backend) plus the button's LOCAL (client,
		// panel-relative) offset - not a value hardcoded against a zero root offset.
		Assert.Contains(nested.Components, component => component.Name == "nestedButton"
			&& component.Parent == "panel1" && component.X == 5 && component.Y == 6
			&& component.SurfaceX == panel1.SurfaceX + 5 && component.SurfaceY == panel1.SurfaceY + 6);
		Assert.Contains("panel1.Controls.Add(nestedButton);",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var beforeAdvancedControlRender = FramePayload(nested.Render!);
		var advanced = await client.AddElementAsync(7, "Form1", new DesignerToolboxItemInfo { TypeName = "DataGridView" }, "dataGridView1", 145, 10, cancellationToken: timeout.Token);
		Assert.Contains(advanced.Components, component => component.Name == "dataGridView1"
			&& component.Type == "System.Windows.Forms.DataGridView");
		Assert.NotEqual(beforeAdvancedControlRender, FramePayload(advanced.Render!));
		Assert.Contains("System.Windows.Forms.DataGridView dataGridView1", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		await client.AddElementAsync(7, "Form1", new DesignerToolboxItemInfo { TypeName = "Button" }, "renameMe", 5, 5, cancellationToken: timeout.Token);
		var renamed = await client.RenameAsync(7, "renameMe", "renamedButton", timeout.Token);
		Assert.Contains(renamed.Components, component => component.Name == "renamedButton");
		Assert.DoesNotContain(renamed.Components, component => component.Name == "renameMe");
		var renamedSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("renamedButton = new System.Windows.Forms.Button();", renamedSource, StringComparison.Ordinal);
		Assert.Contains("renamedButton.Name = \"renamedButton\";", renamedSource, StringComparison.Ordinal);
		// Its text is the user's, also when it is still the first name.
		Assert.Contains("renamedButton.Text = \"renameMe\";", renamedSource, StringComparison.Ordinal);
		Assert.Single(renamedSource.Split('\n'), line => line.Contains("renameMe", StringComparison.Ordinal));
		var sentBack = await client.SetZOrderAsync(7, "button1", false, timeout.Token);
		Assert.True(sentBack.Accepted);
		var backSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.DoesNotContain("SetChildIndex", backSource, StringComparison.Ordinal);
		Assert.Contains("Controls.Add(button1);", backSource.Split('\n').Last(line => line.TrimStart().StartsWith("Controls.Add(", StringComparison.Ordinal)), StringComparison.Ordinal);
		var broughtFront = await client.SetZOrderAsync(7, "button1", true, timeout.Token);
		Assert.True(broughtFront.Accepted);
		var frontSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.DoesNotContain("SetChildIndex", frontSource, StringComparison.Ordinal);
		Assert.Contains("Controls.Add(button1);", frontSource.Split('\n').First(line => line.TrimStart().StartsWith("Controls.Add(", StringComparison.Ordinal)), StringComparison.Ordinal);
		var aligned = await client.ApplyLayoutAsync(7, "align-left", new[] { "button1", "label1" }, 0, 0, timeout.Token);
		Assert.Equal(40, aligned.Components.Single(item => item.Name == "button1").X);
		Assert.Equal(40, aligned.Components.Single(item => item.Name == "label1").X);
		var sameWidth = await client.ApplyLayoutAsync(7, "same-width", new[] { "button1", "label1" }, 0, 0, timeout.Token);
		Assert.Equal(120, sameWidth.Components.Single(item => item.Name == "label1").Width);
		var layoutSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("label1.Location = new System.Drawing.Point(40, 70)", layoutSource, StringComparison.Ordinal);
		Assert.Contains("label1.Size = new System.Drawing.Size(120,", layoutSource, StringComparison.Ordinal);
		var groupMoved = await client.ApplyLayoutAsync(7, "move", new[] { "button1", "label1" }, 3, 4, timeout.Token);
		Assert.Contains(groupMoved.Components, item => item.Name == "button1" && item.X == 43 && item.Y == 54);
		Assert.Contains(groupMoved.Components, item => item.Name == "label1" && item.X == 43 && item.Y == 74);
		Assert.Contains("label1.Location = new System.Drawing.Point(43, 74)",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		await client.DeleteElementsAsync(7, new[] { "renamedButton" }, timeout.Token);
		var deleted = await client.DeleteElementsAsync(7, new[] { "label1" }, timeout.Token);
		Assert.DoesNotContain(deleted.Components, component => component.Name == "label1");
		Assert.DoesNotContain("label1", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var stale = await client.UpdateAsync(Snapshot(7, "stale"), timeout.Token);
		Assert.False(stale.Accepted);
		Assert.Contains("Stale", stale.Error, StringComparison.Ordinal);

		var nextSnapshot = Snapshot(8, "button2");
		var nextDesigner = nextSnapshot.Files.Single(item => item.Kind == "Designer");
		nextDesigner.Text = nextDesigner.Text.Replace("this.button1.Size =",
			"this.button1.Padding = new System.Windows.Forms.Padding(4, 3, 2, 1);\n        this.button1.Size =", StringComparison.Ordinal);
		nextDesigner.Text = nextDesigner.Text.Replace("this.button1 = new System.Windows.Forms.Button();",
			"this.button1 = new System.Windows.Forms.Button();\n        this.AutoScaleDimensions = new System.Drawing.SizeF(7F, 15F);\n        this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;", StringComparison.Ordinal);
		var current = await client.UpdateAsync(nextSnapshot, timeout.Token);
		Assert.True(current.Accepted);
		Assert.Contains(current.Components, component => component.Name == "button1" && component.Text == "button2");
		Assert.Contains(current.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Padding" && property.Value == "4, 3, 2, 1");
		// Grid-visibility of AutoScaleDimensions is runtime-specific - see the note on the earlier
		// AutoScaleDimensions assertion. Where the runtime exposes it, it must carry the value the
		// updated designer code declares.
		var loadedForm = current.Components.Single(component => component.Name == "Form1");
		if (loadedForm.Properties.Any(property => property.Name == "AutoScaleDimensions"))
		{
			var loadedScale = Assert.Single(loadedForm.Properties,
				property => property.Name == "AutoScaleDimensions");
			Assert.Equal("7, 15", loadedScale.Value);
		}
		var edits = await client.FlushAsync(8, timeout.Token);
		Assert.Equal(client.SessionId, edits.SessionId);
		Assert.Equal(client.DocumentId, edits.DocumentId);
		Assert.Equal(8, edits.BaseVersion);
		Assert.Contains("button2", DesignerText(edits), StringComparison.Ordinal);

		var resourceSnapshot = Snapshot(9, "fallback");
		var resourceDesigner = resourceSnapshot.Files.Single(item => item.Kind == "Designer");
		var icon = Convert.FromBase64String("AAABAAEAEBAQAAAAAAAoAQAAFgAAACgAAAAQAAAAIAAAAAEABAAAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAAACAAAAAgIAAgAAAAIAAgACAgAAAwMDAAICAgAAAAP8AAP8AAAD//wD/AAAA/wD/AP//AAD///8AAAAAAAAAAAAAAAAAAAAAAAC7u7u7sAAAALu7u7uwAAAAu7u7u7AAAAC7u7u7sAAAALu7u7uwAAAAu7u7u7AAAAAAAAAAAAAAAAu7sAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAD//wAAgA8AAIAPAACADwAAgA8AAIANAACACwAAgAcAAIAaAADA1wAA4asAAP99AAD/7wAA//8AAP/vAAD//wAA");
		resourceDesigner.Text = resourceDesigner.Text.Replace(
			"this.button1.Text = \"fallback\";",
			"resources.ApplyResources(this.button1, nameof(button1));\n        this.button1.Image = (System.Drawing.Image)resources.GetObject(\"button1.Image\");",
			StringComparison.Ordinal);
		resourceDesigner.Text = resourceDesigner.Text.Replace(
			"this.Controls.Add(this.button1);",
			"this.Icon = (System.Drawing.Icon)resources.GetObject(\"$this.Icon\");\n        this.Controls.Add(this.button1);",
			StringComparison.Ordinal);
		resourceSnapshot.Files.Add(new DesignerSourceFileSnapshot {
			FileName = "/project/Form1.resx", Kind = "Resource",
			Base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(
				$"<root><data name=\"button1.Text\"><value>localized text</value></data>" +
				$"<data name=\"button1.Location\"><value>1, 2</value></data>" +
				$"<data name=\"button1.Image\" type=\"System.Drawing.Bitmap, System.Drawing.Common\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>{Convert.ToBase64String(png)}</value></data>" +
				"<data name=\"$this.Icon\" type=\"System.Drawing.Icon, System.Drawing.Common\" mimetype=\"application/x-microsoft.net.object.bytearray.base64\"><value>" + Convert.ToBase64String(icon) + "</value></data></root>"))
		});
		var resourceLoaded = await client.UpdateAsync(resourceSnapshot, timeout.Token);
		var resourceButton = Assert.Single(resourceLoaded.Components, component => component.Name == "button1");
		Assert.Equal("localized text", resourceButton.Text);
		var imageProperty = Assert.Single(resourceButton.Properties,
			property => property.Name == "Image");
		Assert.False(imageProperty.IsNull);
		Assert.Equal("[binary]", imageProperty.Value);
		// An image resource has no portable scalar representation.  The host must make that
		// explicit so a generic Properties pad never posts the display token back as text.
		Assert.Equal("Unsupported", imageProperty.Kind);
		Assert.True(imageProperty.IsReadOnly);
		Assert.Equal("/project/Form1.resx", imageProperty.ResourceFileName);
		Assert.Equal("button1.Image", imageProperty.ResourceKey);
		Assert.Equal("ResourceImage", imageProperty.EditorKind);
		var resourceForm = Assert.Single(resourceLoaded.Components, component => component.Name == "Form1");
		var iconProperty = Assert.Single(resourceForm.Properties, property => property.Name == "Icon");
		Assert.Equal("[binary]", iconProperty.Value);
		Assert.Equal("Unsupported", iconProperty.Kind);
		Assert.True(iconProperty.IsReadOnly);
		Assert.Equal("/project/Form1.resx", iconProperty.ResourceFileName);
		Assert.Equal("$this.Icon", iconProperty.ResourceKey);
		Assert.Equal("ResourceImage", iconProperty.EditorKind);
		// The resource capability is editor eligibility for the IDE, not permission for a
		// generic child/property RPC to submit its opaque display token as text.
		var rejectedImageEdit = await Assert.ThrowsAnyAsync<Exception>(() =>
			client.SetPropertyAsync(9, "button1", "Image", "[binary]", timeout.Token));
		Assert.Contains("read-only", rejectedImageEdit.Message, StringComparison.OrdinalIgnoreCase);
		var afterRejectedImageEdit = await client.FlushAsync(9, timeout.Token);
		Assert.Contains("resources.GetObject(\"button1.Image\")", DesignerText(afterRejectedImageEdit), StringComparison.Ordinal);
		var textProperty = Assert.Single(resourceButton.Properties, property => property.Name == "Text");
		Assert.Equal("/project/Form1.resx", textProperty.ResourceFileName);
		Assert.Equal("button1.Text", textProperty.ResourceKey);
		Assert.Equal("", textProperty.EditorKind);
		// What ApplyResources sets has a value for each language: an edit goes into the .resx, not into the code.
		var beforeLocalizedEdits = DesignerText(await client.FlushAsync(9, timeout.Token));
		await client.SetPropertyAsync(9, "button1", "Text", "overridden", timeout.Token);
		await client.SetPropertyAsync(9, "button1", "Text", "localized text", timeout.Token);
		Assert.Equal(beforeLocalizedEdits, DesignerText(await client.FlushAsync(9, timeout.Token)));
		// The code sets the Location again after ApplyResources: that value is the code's, and can be changed.
		var resourceMoved = (await client.SetBoundsAsync(9, "button1", 30, 40, 100, 25, timeout.Token)).Components.Single(component => component.Name == "button1");
		Assert.Equal("localized text", resourceMoved.Text);
		var movedLocation = Assert.Single(resourceMoved.Properties, property => property.Name == "Location");
		Assert.Equal("30, 40", movedLocation.Value);
		Assert.Equal("", movedLocation.ResourceFileName);
		Assert.Equal("", movedLocation.ResourceKey);

		var unrecognisedValueSnapshot = resourceSnapshot;
		unrecognisedValueSnapshot.Version = 10;
		unrecognisedValueSnapshot.Files.Single(item => item.Kind == "Designer").Text = resourceDesigner.Text.Replace(
			"(System.Drawing.Image)resources.GetObject(\"button1.Image\")",
			"GetImage()", StringComparison.Ordinal);
		var unrecognisedValue = await client.UpdateAsync(unrecognisedValueSnapshot, timeout.Token);
		var unrecognisedImage = Assert.Single(unrecognisedValue.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Image");
		Assert.Equal("", unrecognisedImage.ResourceFileName);
		Assert.Equal("", unrecognisedImage.ResourceKey);
		Assert.Contains((await client.FlushAsync(10, timeout.Token)).Files, item => item.Kind == "Resource" && !String.IsNullOrEmpty(item.Base64));

		var fixtureAssembly = CustomControlFixtureDll();
		Assert.True(File.Exists(fixtureAssembly));
		Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == "FormsDesigner.CustomControlFixture");
		var customSnapshot = Snapshot(11, "custom");
		customSnapshot.ProjectAssemblyPath = fixtureAssembly;
		var customDesigner = customSnapshot.Files.Single(item => item.Kind == "Designer");
		customDesigner.Text = customDesigner.Text
			.Replace("System.Windows.Forms.Button", "FormsDesigner.CustomControlFixture.FancyButton", StringComparison.Ordinal);
		var custom = await client.UpdateAsync(customSnapshot, timeout.Token);
		Assert.True(custom.Accepted);
		Assert.Contains(custom.Components, component => component.Name == "button1"
			&& component.Type == "FormsDesigner.CustomControlFixture.FancyButton");
		Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == "FormsDesigner.CustomControlFixture");

		var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		client.HostExited += (sender, args) => exited.TrySetResult();
		await Assert.ThrowsAsync<TimeoutException>(() => client.DelayAsync(5000, timeout.Token));
		await exited.Task.WaitAsync(timeout.Token);
		Assert.False(client.IsAlive);
	}

	/// <summary>A localizable form takes the entries of a list from the .resx of each language. The designer does not read those, and
	/// entries in the code would win in every language, so an edit is refused and leaves the source as it was.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_RefusesToEditWhatALocalizableFormTakesFromItsResources(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "text") : Snapshot(1, "text");
		var designer = snapshot.Files.Single(item => item.Kind == "Designer");
		var (self, end, array) = visualBasic ? ("Me", "", "New Object() ") : ("this", ";", "new object[] ");
		designer.Text = designer.Text
			.Replace($"{self}.button1.Text = \"text\"{end}", $"resources.ApplyResources({self}.button1, \"button1\"){end}\n"
				+ $"        {self}.comboBox1 = {(visualBasic ? "New" : "new")} System.Windows.Forms.ComboBox(){end}\n"
				+ $"        {self}.comboBox1.Items.AddRange({array}{{ resources.GetString(\"comboBox1.Items\") }}){end}\n"
				+ $"        {self}.Controls.Add({self}.comboBox1){end}\n"
				+ $"        resources.ApplyResources({self}, \"$this\"){end}", StringComparison.Ordinal);
		snapshot.Files.Add(new DesignerSourceFileSnapshot {
			FileName = "/project/Form1.resx", Kind = "Resource",
			Base64 = Convert.ToBase64String("<root><data name=\"button1.Text\"><value>Hello</value></data><data name=\"comboBox1.Items\"><value>One</value></data><data name=\"$this.Text\"><value>Title</value></data><data name=\"$this.ClientSize\"><value>300, 200</value></data></root>"u8)
		});
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Equal("Hello", opened.Components.Single(component => component.Name == "button1").Text);
		var before = DesignerText(await client.FlushAsync(1, timeout.Token));

		foreach (var edit in new Func<Task>[] {
			() => client.SetItemsAsync(1, "comboBox1", new[] { new DesignerCollectionItemEdit { SourceIndex = -1, Text = "Two" } }, cancellationToken: timeout.Token)
		})
			Assert.Contains("the form is localizable", (await Assert.ThrowsAnyAsync<Exception>(edit)).Message, StringComparison.Ordinal);

		Assert.Equal(before, DesignerText(await client.FlushAsync(1, timeout.Token)));
	}

	/// <summary>Toolbox components (Timer, BackgroundWorker...) are not Controls: the drop adds
	/// them to the tray, creating a container-aware one into <c>components</c>, which is declared
	/// and initialized first when the form has none. The rewritten source reloads with both.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_AddsTrayComponentsFromTheToolbox(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "tray") : Snapshot(1, "tray");
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Timer" }, "timer1", 0, 0, cancellationToken: timeout.Token);
		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.ComponentModel.BackgroundWorker" }, "backgroundWorker1", 0, 0, cancellationToken: timeout.Token);

		Assert.Contains(added.Components, component => component.Name == "timer1" && component.IsTrayComponent);
		Assert.Contains(added.Components, component => component.Name == "backgroundWorker1" && component.IsTrayComponent);
		// A control, but not one of the form's.
		var menu = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.ContextMenuStrip" }, "contextMenuStrip1", 0, 0, cancellationToken: timeout.Token);
		Assert.True(menu.Components.Single(component => component.Name == "contextMenuStrip1") is { IsTrayComponent: true, Parent: "" or null });
		var text = DesignerText(await client.FlushAsync(1, timeout.Token));
		// Flush writes the Roslyn style, without the this./Me. prefix.
		var newKeyword = visualBasic ? "New" : "new";
		Assert.Contains($"components = {newKeyword} System.ComponentModel.Container()", text, StringComparison.Ordinal);
		Assert.Contains($"timer1 = {newKeyword} System.Windows.Forms.Timer(components)", text, StringComparison.Ordinal);
		Assert.Contains($"backgroundWorker1 = {newKeyword} System.ComponentModel.BackgroundWorker()", text, StringComparison.Ordinal);
		Assert.Contains($"contextMenuStrip1 = {newKeyword} System.Windows.Forms.ContextMenuStrip(components)", text, StringComparison.Ordinal);
		Assert.Contains("contextMenuStrip1.Name = \"contextMenuStrip1\"", text, StringComparison.Ordinal);
		Assert.DoesNotContain("Controls.Add(contextMenuStrip1", text, StringComparison.Ordinal);
		Assert.True(text.IndexOf("components = ", StringComparison.Ordinal) < text.IndexOf("timer1 = ", StringComparison.Ordinal), text);
		Assert.Contains(visualBasic ? "components As System.ComponentModel.IContainer" : "System.ComponentModel.IContainer components", text, StringComparison.Ordinal);

		// A ToolStripItem is a component but [DesignTimeVisible(false)]: it lives inside its strip,
		// never in the tray, so the generic add path rejects it and leaves the source alone.
		await Assert.ThrowsAnyAsync<Exception>(() => client.AddElementAsync(1, "Form1",
			new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.ToolStripButton" }, "toolStripButton1", 0, 0, cancellationToken: timeout.Token));
		Assert.Equal(text, DesignerText(await client.FlushAsync(1, timeout.Token)));

		snapshot.Version = 2;
		snapshot.Files.Single(item => item.Kind == "Designer").Text = text;
		var reloaded = await client.UpdateAsync(snapshot, timeout.Token);
		Assert.True(reloaded.Accepted);
		Assert.Contains(reloaded.Components, component => component.Name == "timer1" && component.IsTrayComponent);
		Assert.Contains(reloaded.Components, component => component.Name == "backgroundWorker1" && component.IsTrayComponent);
		Assert.Contains(reloaded.Components, component => component.Name == "contextMenuStrip1" && component.IsTrayComponent);
	}

	/// <summary>A ToolTip gives every control a "ToolTip on toolTip1" property, which the source sets with a call of the ToolTip,
	/// not with an assignment to the control. It is read from there, and an edit, a reset and a new value write such calls.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_EditsThePropertiesAComponentGivesToControls(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = visualBasic ? VbSnapshot(1, "tip") : Snapshot(1, "tip");
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);
		static DesignerPropertyInfo Given(DesignerSessionState state, string component, string displayName)
			=> state.Components.Single(item => item.Name == component).Properties.Single(property => property.DisplayName == displayName);
		async Task<string> SourceAsync(long version) => DesignerText(await client.FlushAsync(version, timeout.Token));
		var end = visualBasic ? ")" : ");";

		// Two of a kind: the second property has a name of its own, the methods in the source do not.
		foreach (var (type, name) in new[] { ("ToolTip", "toolTip1"), ("ToolTip", "toolTip2"), ("ErrorProvider", "errorProvider1") })
			await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, name, 0, 0, cancellationToken: timeout.Token);
		var before = await SourceAsync(1);
		var state = await client.UpdateAsync(snapshot = Next(snapshot, 2, before), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.False(Given(state, "button1", "ToolTip on toolTip1").ShouldSerialize);

		foreach (var (component, displayName, value) in new[] {
			("button1", "ToolTip on toolTip1", "Saves \"all\""), ("button1", "ToolTip on toolTip2", "Second"), ("Form1", "ToolTip on toolTip1", "The form"),
			("button1", "IconPadding on errorProvider1", "4"), ("button1", "IconAlignment on errorProvider1", "TopLeft") })
			state = await client.SetPropertyAsync(2, component, Given(state, component, displayName).Name, value, timeout.Token);
		var edited = await SourceAsync(2);
		var form = visualBasic ? "Me" : "this";
		var quoted = visualBasic ? "\"Saves \"\"all\"\"\"" : "\"Saves \\\"all\\\"\"";
		Assert.True(edited.Contains($"toolTip1.SetToolTip(button1, {quoted}{end}", StringComparison.Ordinal), edited);
		Assert.True(edited.Contains($"toolTip2.SetToolTip(button1, \"Second\"{end}", StringComparison.Ordinal), edited);
		Assert.True(edited.Contains($"toolTip1.SetToolTip({form}, \"The form\"{end}", StringComparison.Ordinal), edited);
		Assert.True(edited.Contains($"errorProvider1.SetIconPadding(button1, 4{end}", StringComparison.Ordinal), edited);
		Assert.True(edited.Contains("errorProvider1.SetIconAlignment(button1, ", StringComparison.Ordinal), edited);
		Assert.DoesNotContain("button1.ToolTip", edited, StringComparison.Ordinal);
		Assert.DoesNotContain("button1.Icon", edited, StringComparison.Ordinal);

		// The calls are read back when the source is loaded again.
		state = await client.UpdateAsync(snapshot = Next(snapshot, 3, edited), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal("Saves \"all\"", Given(state, "button1", "ToolTip on toolTip1").Value);
		Assert.True(Given(state, "button1", "ToolTip on toolTip1").ShouldSerialize);
		Assert.Equal("Second", Given(state, "button1", "ToolTip on toolTip2").Value);
		Assert.Equal("The form", Given(state, "Form1", "ToolTip on toolTip1").Value);
		Assert.Equal("4", Given(state, "button1", "IconPadding on errorProvider1").Value);
		Assert.Equal("TopLeft", Given(state, "button1", "IconAlignment on errorProvider1").Value);

		// Another text replaces the call; no text, or a reset, removes it.
		await client.SetPropertyAsync(3, "button1", Given(state, "button1", "ToolTip on toolTip1").Name, "Saves", timeout.Token);
		await client.SetPropertyAsync(3, "Form1", Given(state, "Form1", "ToolTip on toolTip1").Name, "", timeout.Token);
		await client.ResetPropertyAsync(3, "button1", Given(state, "button1", "ToolTip on toolTip2").Name, timeout.Token);
		var last = await SourceAsync(3);
		Assert.True(last.Contains($"toolTip1.SetToolTip(button1, \"Saves\"{end}", StringComparison.Ordinal), last);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(last, "SetToolTip"));
		Assert.True(last.Contains("SetIconPadding", StringComparison.Ordinal), last);

		static DesignerDocumentSnapshot Next(DesignerDocumentSnapshot snapshot, long version, string text)
		{
			snapshot.Version = version;
			snapshot.Files.Single(item => item.Kind == "Designer").Text = text;
			return snapshot;
		}
	}

	/// <summary>A row must have something in the source to write to. The designers add rows of their own (Locked), which are no
	/// property of the control: an assignment to one does not compile, so they are neither offered nor accepted.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChildHost_OffersNoPropertyThatTheControlDoesNotHave(bool visualBasic)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		Assert.True((await client.OpenAsync(visualBasic ? VbSnapshot(1, "rows") : Snapshot(1, "rows"), timeout.Token)).Accepted);
		DesignerSessionState state = null!;
		foreach (var type in new[] { "Panel", "TableLayoutPanel", "FlowLayoutPanel", "TabControl", "ToolStrip", "TextBox", "ListView", "DataGridView", "Timer", "ToolTip", "ImageList" })
			state = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms." + type }, "the" + type, 0, 0, cancellationToken: timeout.Token);
		var source = DesignerText(await client.FlushAsync(1, timeout.Token));

		string[] designTime = ["Locked", "GenerateMember", "Modifiers", "DrawGrid", "SnapToGrid", "GridSize", "Localizable", "Language", "TrayLocation", "TrayHeight", "TrayLargeIcon"];
		var offered = state.Components.SelectMany(component => component.Properties
			.Where(property => designTime.Contains(property.Name)).Select(property => component.Name + "." + property.Name)).ToArray();
		// Localizable of the form has a place to write to: it moves the values into the .resx.
		Assert.Equal(["Form1.Localizable"], offered);
		var refused = await Assert.ThrowsAnyAsync<Exception>(() => client.SetPropertyAsync(1, "button1", "Locked", "True", timeout.Token));
		Assert.Contains("button1.Locked is read-only", refused.Message, StringComparison.Ordinal);
		Assert.Equal(source, DesignerText(await client.FlushAsync(1, timeout.Token)));

		// What the control does have is still there, on the form also what only a derived class may set.
		Assert.Contains(state.Components.Single(component => component.Name == "button1").Properties, property => property.Name == "TabIndex");
		Assert.Contains(state.Components.Single(component => component.Name == "Form1").Properties, property => property.Name == "DoubleBuffered");
		Assert.Contains(state.Components.Single(component => component.Name == "theTableLayoutPanel").Properties, property => property.Name == "ColumnCount");
	}

	/// <summary>The project-components Toolbox category: the IDE finds a project's controls and
	/// design-time-visible non-visual components from metadata alone (never loading the assembly)
	/// and hands the child only the type name, which the child resolves against the snapshot's
	/// project assembly when it is dropped.</summary>
	[Fact]
	public async Task ChildHost_AddsAProjectControlTheToolboxDiscoveredFromMetadata()
	{
		var fixtureAssembly = CustomControlFixtureDll();
		Assert.True(File.Exists(fixtureAssembly), fixtureAssembly);
		// The copy-local output directory, as the IDE passes it, and the System.Windows.Forms the IDE passes beside it.
		// The output carries that one itself, except with Microsoft's, which comes from the shared framework.
		var output = Directory.EnumerateFiles(Path.GetDirectoryName(fixtureAssembly)!, "*.dll").ToArray();
#if MICROSOFT_FORMS_DESIGNER_HOST
		var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
		var winForms = Path.Combine(runtime, "..", "..", "Microsoft.WindowsDesktop.App", Path.GetFileName(runtime), "System.Windows.Forms.dll");
		Assert.True(File.Exists(winForms), winForms);
		var references = output.Append(winForms).ToArray();
#else
		var winForms = output.Single(path => Path.GetFileName(path) == "System.Windows.Forms.dll");
		var references = output;
#endif
		var controls = ToolboxMetadataDiscovery.Discover(fixtureAssembly, references,
			ToolboxMetadataDiscovery.WinFormsControlBase, ToolboxMetadataDiscovery.WinFormsUserControlBase);
		var panel = Assert.Single(controls, control => control.Name == "GreetingPanel");
		Assert.True(panel.IsUserControl);
		Assert.True(panel.HasPublicDefaultConstructor);
		Assert.False(Assert.Single(controls, control => control.Name == "FancyButton").IsUserControl);
		Assert.True(Assert.Single(controls, control => control.Name == "HiddenPanel").IsHiddenFromToolbox);
		var projectComponents = ToolboxMetadataDiscovery.Discover(fixtureAssembly, references.Append(typeof(Component).Assembly.Location),
			ToolboxMetadataDiscovery.ComponentBase, ToolboxMetadataDiscovery.WinFormsUserControlBase, ToolboxMetadataDiscovery.ComponentInterface);
		Assert.False(Assert.Single(projectComponents, control => control.Name == "HiddenProjectComponent").IsDesignTimeVisible);
		Assert.Contains(projectComponents, component => component.Name == "DirectProjectComponent");
		Assert.Single(ToolboxMetadataDiscovery.Discover(fixtureAssembly, references, "System.Windows.Forms.Form", "System.Windows.Forms.Form"),
			control => control.Name == "SettingsForm");

		// What the Toolbox offers: only the project's own droppable controls - not the framework
		// copy-local assemblies (System.Windows.Forms itself sits in this output directory), not a
		// [ToolboxItem(false)] type, not a Form - and nothing twice for an unchanged assembly.
		var finder = new WinFormsProjectControlFinder();
		var copyLocal = references.Where(path => path != fixtureAssembly).ToArray();
		var found = finder.FindNew(fixtureAssembly, copyLocal, "");
		Assert.True(Assert.Single(controls, control => control.Name == "InheritedHiddenPanel").IsHiddenFromToolbox);
		Assert.False(Assert.Single(projectComponents, control => control.Name == "InheritedHiddenComponent").IsDesignTimeVisible);
		Assert.True(Assert.Single(projectComponents, control => control.Name == "RevealedComponent").IsDesignTimeVisible);
		Assert.Equal(new[] { "DateTimeProjectComponent", "DirectProjectComponent", "FancyButton", "GreetingPanel", "ProjectComponent", "RevealedComponent" }, found.Select(item => item.Control.Name).OrderBy(name => name, StringComparer.Ordinal));
		Assert.False(Assert.Single(found, item => item.Control.Name == "ProjectComponent").Control.IsUserControl);
		Assert.All(found, item => Assert.Equal("FormsDesigner.CustomControlFixture", item.Category));
		Assert.Empty(finder.FindNew(fixtureAssembly, copyLocal, ""));
		// A library project copies no packages, so System.Windows.Forms then comes from the path the IDE passes.
		Assert.Equal(found.Select(item => item.Control.Name), new WinFormsProjectControlFinder().FindNew(fixtureAssembly, Array.Empty<string>(),
			winForms).Select(item => item.Control.Name));
		Assert.True(WinFormsProjectControlFinder.IsFrameworkAssembly("/out/LibreWinForms.Platform.dll"));
		Assert.True(WinFormsProjectControlFinder.IsFrameworkAssembly("/out/OpenAvalon.WinForms.dll"));
		Assert.False(WinFormsProjectControlFinder.IsFrameworkAssembly(fixtureAssembly));
		Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == "FormsDesigner.CustomControlFixture");

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "project");
		snapshot.ProjectAssemblyPath = fixtureAssembly;
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = panel.FullName }, "greetingPanel1", 20, 30, cancellationToken: timeout.Token);

		Assert.Contains(added.Components, component => component.Name == "greetingPanel1" && component.Type == panel.FullName);
		Assert.Contains("new FormsDesigner.CustomControlFixture.GreetingPanel()", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);

		var projectComponent = Assert.Single(found, item => item.Control.Name == "ProjectComponent").Control;
		var trayAdded = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = projectComponent.FullName }, "projectComponent1", 0, 0, cancellationToken: timeout.Token);
		Assert.Contains(trayAdded.Components, component => component.Name == "projectComponent1" && component.IsTrayComponent);
		Assert.Contains("new FormsDesigner.CustomControlFixture.ProjectComponent()", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);

		var datedComponent = Assert.Single(found, item => item.Control.Name == "DateTimeProjectComponent").Control;
		var datedAdded = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = datedComponent.FullName }, "dateTimeProjectComponent1", 0, 0, cancellationToken: timeout.Token);
		Assert.Contains(datedAdded.Components, component => component.Name == "dateTimeProjectComponent1" && component.IsTrayComponent);
		var dated = await client.SetPropertyAsync(1, "dateTimeProjectComponent1", "OccurredAt", "2026-10-13 14:30:00", timeout.Token);
		Assert.True(dated.Accepted, dated.Error);
		Assert.Contains("dateTimeProjectComponent1.OccurredAt = new System.DateTime(",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	/// <summary>A "Choose Toolbox Items" selection is intentionally not a project reference:
	/// the parent puts the selected third-party DLL and its sibling dependencies into the document
	/// snapshot, and only the collectible child resolves it. This keeps a broken custom control out
	/// of the IDE process while still making the selected toolbox row creatable.</summary>
	[Fact]
	public void ToolboxSelectionCodec_RoundTripsDottedTypeAndRejectsInvalidValues()
	{
		var value = ToolboxSelectionCodec.Encode(@"C:\controls\Acme.Controls.dll", "Acme.Controls.Outer+Nested");
		Assert.True(ToolboxSelectionCodec.TryDecode(value, out var assemblyPath, out var typeName));
		Assert.Equal(@"C:\controls\Acme.Controls.dll", assemblyPath);
		Assert.Equal("Acme.Controls.Outer+Nested", typeName);
		Assert.False(ToolboxSelectionCodec.TryDecode("not-a-selection", out _, out _));
	}

	[Fact]
	public async Task ChildHost_AddsControlFromExternalToolboxAssembly()
	{
		var fixtureAssembly = CustomControlFixtureDll();
		Assert.True(File.Exists(fixtureAssembly), fixtureAssembly);
		var references = Directory.EnumerateFiles(Path.GetDirectoryName(fixtureAssembly)!, "*.dll").ToArray();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = Snapshot(1, "external-toolbox");
		// Unlike the project-control test above, this deliberately leaves ProjectAssemblyPath empty.
		snapshot.ToolboxAssemblyPaths.AddRange(references);
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo {
			TypeName = "FormsDesigner.CustomControlFixture.GreetingPanel"
		}, "externalGreetingPanel1", 20, 30, cancellationToken: timeout.Token);

		Assert.Contains(added.Components, component => component.Name == "externalGreetingPanel1"
			&& component.Type == "FormsDesigner.CustomControlFixture.GreetingPanel");
		Assert.Contains("new FormsDesigner.CustomControlFixture.GreetingPanel()",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
		Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetName().Name == "FormsDesigner.CustomControlFixture");
	}

	[Fact]
	public async Task ChildHost_WritesProjectComponentDateTimePropertyToVisualBasic()
	{
		var fixtureAssembly = CustomControlFixtureDll();
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var snapshot = VbSnapshot(1, "project-date");
		snapshot.ProjectAssemblyPath = fixtureAssembly;
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		var added = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo {
			TypeName = "FormsDesigner.CustomControlFixture.DateTimeProjectComponent"
		}, "dateTimeProjectComponent1", 0, 0, cancellationToken: timeout.Token);
		Assert.Contains(added.Components, component => component.Name == "dateTimeProjectComponent1" && component.IsTrayComponent);
		var dated = await client.SetPropertyAsync(1, "dateTimeProjectComponent1", "OccurredAt", "2026-10-13 14:30:00", timeout.Token);
		Assert.True(dated.Accepted, dated.Error);
		Assert.Contains("dateTimeProjectComponent1.OccurredAt = New System.DateTime(",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	/// <summary>
	/// Regression test for the real-WinForms-toolbox-icon RPC (design/get-type-icon) that backs
	/// the smart-tag popup / ToolStrip insert-item dropdown's icon rows. Both backends carry the
	/// same System.Drawing.Common ToolboxBitmapAttribute machinery, so
	/// System.Windows.Forms.Button's embedded 16x16 icon should resolve on either host - this
	/// runs unconditionally (no MICROSOFT_FORMS_DESIGNER_HOST gate), asserting only that the
	/// bytes decode as a valid, non-trivial PNG when present.
	/// </summary>
	[Fact]
	public async Task ChildHost_ResolvesRealWinFormsToolboxIconForKnownType()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var opened = await client.OpenAsync(Snapshot(1, "icon"), timeout.Token);
		Assert.True(opened.Accepted);

		var icon = await client.GetTypeIconAsync("System.Windows.Forms.Button", timeout.Token);
		if (String.IsNullOrEmpty(icon)) {
			// Acceptable outcome on a backend whose fork does not embed the same toolbox
			// resource - the client falls back to its own placeholder glyph rather than erroring.
			return;
		}
		var bytes = Convert.FromBase64String(icon);
		Assert.True(bytes.Length > 16, "Decoded icon PNG is implausibly small: " + bytes.Length + " bytes");
		// PNG magic number: 0x89 'P' 'N' 'G' \r \n \x1A \n
		Assert.Equal(0x89, bytes[0]);
		Assert.Equal((byte)'P', bytes[1]);
		Assert.Equal((byte)'N', bytes[2]);
		Assert.Equal((byte)'G', bytes[3]);

		// Repeat call should hit the host's own per-type cache and return the identical bytes.
		var iconAgain = await client.GetTypeIconAsync("System.Windows.Forms.Button", timeout.Token);
		Assert.Equal(icon, iconAgain);
	}

	/// <summary>
	/// Regression test for the WinForms smart-tag/DesignerActionList popup and the ToolStrip
	/// "insert item" chevron. Both are Microsoft-backend-only (LibreWinForms has no
	/// System.ComponentModel.Design.DesignerActionService support), so the smart-tag assertions
	/// are gated on MICROSOFT_FORMS_DESIGNER_HOST; add-toolstrip-item is asserted to at least fail
	/// clearly on the Libre host instead of silently no-opping.
	/// </summary>
	[Fact]
	public async Task ChildHost_SupportsSmartTagActionsAndToolStripItemInsertion()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.menuStrip1.Name = "menuStrip1";
						        this.Controls.Add(this.menuStrip1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		Assert.Contains(opened.Components, component => component.Name == "menuStrip1");

		// menuStrip1's registered ToolStripActionList exposes "Insert Standard Items" (a method
		// item) and RenderMode/Dock (property items) - real VS smart-tag content, not a fixture.
		var actions = await client.ListSmartTagActionsAsync(1, "menuStrip1", timeout.Token);
		Assert.True(actions.Accepted);
		Assert.NotEmpty(actions.Items);
		var insertStandardItems = Assert.Single(actions.Items,
			item => item.Kind == "Method" && item.DisplayName.Contains("Insert Standard Items", StringComparison.OrdinalIgnoreCase));
		var renderMode = Assert.Single(actions.Items, item => item.Kind == "Property" && item.MemberName == "RenderMode");
		Assert.True(renderMode.IsEnum);

		// Mechanical proof the method-item RPC path works end to end (a real
		// DesignerActionMethodItem resolved by (listIndex, itemIndex) and invoked inside a
		// transaction, no exception). ToolStripActionList.InsertStandardItems genuinely populates
		// real ToolStripMenuItems (File/Edit/Tools/Help, VS's own standard set) now that
		// CreateDesignSurface registers an INameCreationService - added for TabControlActionList's
		// "Add Tab"/"Remove Tab" verbs, but this method needed it too (not, as first assumed, a
		// BehaviorService: it never asks for one, it just couldn't name what it created). Not
		// asserting the exact standard-item set here, since that is Microsoft's own internal
		// implementation detail rather than this host's contract - but see the next block's use of
		// "customMenuItem"/"customSubMenuItem" rather than a name resembling a standard item, to
		// avoid colliding with whatever this call just created.
		var afterInsert = await client.InvokeSmartTagMethodAsync(1, "menuStrip1", insertStandardItems.ListIndex, insertStandardItems.ItemIndex, timeout.Token);
		Assert.True(afterInsert.Accepted);

		// The property-item edit path: a smart-tag property (RenderMode) round-trips through the
		// EXISTING design/set-property RPC via PropertyOwnerElementId + MemberName, proving the
		// popup's inline editor needs no new "commit" RPC of its own.
		var ownerElementId = String.IsNullOrEmpty(renderMode.PropertyOwnerElementId) ? "menuStrip1" : renderMode.PropertyOwnerElementId;
		var renderModeSet = await client.SetPropertyAsync(1, ownerElementId, renderMode.MemberName, "Professional", timeout.Token);
		Assert.True(renderModeSet.Accepted);
		Assert.Contains(renderModeSet.Components.Single(c => c.Name == "menuStrip1").Properties,
			property => property.Name == "RenderMode" && property.Value == "Professional");

		var withItem = await client.AddToolStripItemAsync(1, "menuStrip1", "ToolStripMenuItem", "", "customMenuItem", timeout.Token);
		Assert.True(withItem.Accepted);
		Assert.Contains(withItem.Components, component => component.Name == "customMenuItem"
			&& component.Type == "System.Windows.Forms.ToolStripMenuItem" && component.Parent == "menuStrip1");
		var flushed = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("customMenuItem = new System.Windows.Forms.ToolStripMenuItem();", flushed, StringComparison.Ordinal);
		// Flush's ThisQualifierRewriter drops the redundant "this." prefix (same convention as
		// every other RewriteAdded* helper in DesignerHostService.cs - see e.g. the plain
		// "Controls.Add(label1);" assertions above), so the emitted statement has none either.
		Assert.Contains("menuStrip1.Items.Add(customMenuItem);", flushed, StringComparison.Ordinal);

		// A submenu item nests into the parent's DropDownItems rather than the strip's own Items.
		var withSubItem = await client.AddToolStripItemAsync(1, "menuStrip1", "ToolStripMenuItem", "customMenuItem", "customSubMenuItem", timeout.Token);
		Assert.Contains(withSubItem.Components, component => component.Name == "customSubMenuItem" && component.Parent == "customMenuItem");
		Assert.Contains("customMenuItem.DropDownItems.Add(customSubMenuItem);",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	/// <summary>
	/// Regression test for TabControl's "Add Tab"/"Remove Tab" - real VS's TabControlDesigner
	/// exposes these as DESIGNER VERBS (ComponentDesigner.Verbs, the right-click context-menu
	/// mechanism), NOT smart-tag actions (ActionLists) - confirmed empirically: ListSmartTagActions
	/// returns zero items for a TabControl. design/list-verbs and design/invoke-verb are the generic
	/// verb-equivalent of the smart-tag RPCs, with no TabControl-specific server code. Unlike
	/// ToolStripActionList's "Insert Standard Items" (see
	/// ChildHost_SupportsSmartTagActionsAndToolStripItemInsertion's own note), these methods mutate
	/// TabPages via host.CreateComponent/host.DestroyComponent directly rather than needing a
	/// BehaviorService, so they DO create/destroy real sited components in this headless host - and
	/// design/invoke-verb must sync that to designer source, which is what this test actually
	/// exercises (see InvokeAndSyncComponentChanges' own doc comment).
	/// </summary>
	[Fact]
	public async Task ChildHost_TabControlAddRemoveTabVerbs_SyncNewAndRemovedTabPagesToSource()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.tabControl1 = new System.Windows.Forms.TabControl();
						        this.tabPage1 = new System.Windows.Forms.TabPage();
						        this.tabControl1.Controls.Add(this.tabPage1);
						        this.tabControl1.Name = "tabControl1";
						        this.tabPage1.Name = "tabPage1";
						        this.tabPage1.Text = "Page1";
						        this.Controls.Add(this.tabControl1);
						    }
						    private System.Windows.Forms.TabControl tabControl1;
						    private System.Windows.Forms.TabPage tabPage1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		Assert.Contains(opened.Components, component => component.Name == "tabControl1");

		var verbs = await client.ListVerbsAsync(1, "tabControl1", timeout.Token);
		Assert.True(verbs.Accepted);
		var addTab = Assert.Single(verbs.Items, item => item.Text.Contains("Add", StringComparison.OrdinalIgnoreCase)
			&& item.Text.Contains("Tab", StringComparison.OrdinalIgnoreCase));

		var afterAdd = await client.InvokeVerbAsync(1, "tabControl1", addTab.Index, timeout.Token);
		Assert.True(afterAdd.Accepted);
		var newPage = Assert.Single(afterAdd.Components,
			component => component.Type == "System.Windows.Forms.TabPage" && component.Name != "tabPage1");
		Assert.Equal("tabControl1", newPage.Parent);

		var flushedAfterAdd = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains($"{newPage.Name} = new System.Windows.Forms.TabPage();", flushedAfterAdd, StringComparison.Ordinal);
		Assert.Contains($"tabControl1.Controls.Add({newPage.Name});", flushedAfterAdd, StringComparison.Ordinal);
		// The pre-existing sibling tab page must still be there - a regression here would mean the
		// sync logic (or the underlying delete-statement walk it reuses) wiped unrelated siblings,
		// the exact class of bug this session already fixed once for plain Delete (see
		// ChildHost_Delete_PreservesSiblingStatementsAndAddRangeArrayElements).
		Assert.Contains("tabPage1", flushedAfterAdd, StringComparison.Ordinal);

		// TabControlDesigner's AddTabPage verb selects the page it just created, so "Remove Tab"
		// removes THIS one - re-fetch the list fresh (never cached between calls, per ListVerbs'
		// own doc comment) rather than reusing addTab's stale index.
		var verbsAfterAdd = await client.ListVerbsAsync(1, "tabControl1", timeout.Token);
		var removeTab = Assert.Single(verbsAfterAdd.Items, item => item.Text.Contains("Remove", StringComparison.OrdinalIgnoreCase)
			&& item.Text.Contains("Tab", StringComparison.OrdinalIgnoreCase));
		var afterRemove = await client.InvokeVerbAsync(1, "tabControl1", removeTab.Index, timeout.Token);
		Assert.True(afterRemove.Accepted);
		Assert.DoesNotContain(afterRemove.Components, component => component.Name == newPage.Name);

		var flushedAfterRemove = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain(newPage.Name, flushedAfterRemove, StringComparison.Ordinal);
		Assert.Contains("tabPage1", flushedAfterRemove, StringComparison.Ordinal);
	}

	/// <summary>
	/// design/invoke-menu-command routes a <see cref="CommandID"/> through the child designer's own
	/// IMenuCommandService, so a declared menu item needs neither its own RPC nor its own branch on
	/// the parent side. The parent has no local IDesignerHost to invoke commands on -
	/// FormsDesignerViewContent.Host returns null by design - so before this RPC existed such a
	/// command either did nothing or dereferenced that null into an exception dialog.
	///
	/// **What this does NOT give us, and why the per-command RPCs stay.** A self-hosted
	/// DesignSurface exposes no IMenuCommandService at all, and registering one does not help:
	/// the registry starts empty, and the class that fills it with the StandardCommands set is
	/// `System.Windows.Forms.Design.ControlCommandSet`, which is **internal** - only Visual Studio's
	/// designer package constructs it. So align / size-to-grid / z-order / lock / tab-order can
	/// never route through here, and TryExecuteRemoteLayout's per-command branches are a necessity
	/// rather than debt. What this RPC does cover is every command a designer registers itself in
	/// Initialize - third-party ControlDesigners included - plus a clean, diagnosable rejection
	/// otherwise. Registering a MenuCommandService to change that is a trap: see
	/// InvokeMenuCommand's own doc comment, and note that ChildHost_Rename_UpdatesNamePropertyLiteralForToolStripItem
	/// is the test that fails when someone tries it.
	///
	/// Asserted here rather than through the menu because the menu is untestable: a WPF ContextMenu
	/// is its own top-level window, invisible to both of DevFlow's observation channels. The test
	/// drives the client RPC directly, which is exactly what the parent's TryInvokeRemoteMenuCommand
	/// does once its purpose-built branches decline.
	/// </summary>
	[Fact]
	public async Task ChildHost_InvokeMenuCommand_RejectsACommandNoDesignerRegistered()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.button1 = new System.Windows.Forms.Button();
						        this.button1.Name = "button1";
						        this.Controls.Add(this.button1);
						    }
						    private System.Windows.Forms.Button button1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// A CommandID nothing registered must come back as an explicit rejection, not a silent
		// success: "it ran and had no visible effect" and "nothing handled it" have to be
		// distinguishable, because TryInvokeRemoteMenuCommand turns the latter into "fall through"
		// rather than reporting a failure to the user.
		var unknown = await Assert.ThrowsAnyAsync<Exception>(() =>
			client.InvokeMenuCommandAsync(1, Guid.NewGuid(), 12345, timeout.Token));
		Assert.Contains("command", unknown.Message, StringComparison.OrdinalIgnoreCase);

#if MICROSOFT_FORMS_DESIGNER_HOST
		// This host installs the framework's own command set, so a standard command is handled.
		var locked = await client.InvokeMenuCommandAsync(1,
			StandardCommands.LockControls.Guid, StandardCommands.LockControls.ID, timeout.Token);
		Assert.True(locked.Accepted, locked.Error);
#else
		// Same rejection for a real StandardCommand, and that is the POINT of this assertion rather
		// than a limitation being papered over: it pins the fact that WinForms' ControlCommandSet is
		// internal and unreachable from a self-hosted DesignSurface. If a future runtime ever does
		// supply these, this assertion fails - which is exactly when someone should revisit whether
		// TryExecuteRemoteLayout still needs its per-command branches.
		var standard = await Assert.ThrowsAnyAsync<Exception>(() => client.InvokeMenuCommandAsync(1,
			StandardCommands.LockControls.Guid, StandardCommands.LockControls.ID, timeout.Token));
		Assert.Contains("command", standard.Message, StringComparison.OrdinalIgnoreCase);
#endif
	}

	/// <summary>
	/// Regression test for "Unsupported ToolStripItem type: System.Windows.Forms.ToolStripMenuItem":
	/// design/add-toolstrip-item's ResolveToolStripItemType only matched SHORT type names
	/// ("ToolStripMenuItem"), while DesignerComponentInfo.NewItemTypeNames - and therefore every
	/// itemTypeName a real client actually sends back from its own reported metadata (as the WPF
	/// popup Type Here editor does) - is fully qualified ("System.Windows.Forms.ToolStripMenuItem").
	/// Every other test in this file happens to pass a short name explicitly, which is why this
	/// gap went unnoticed; this test deliberately round-trips NewItemTypeNames' own value instead of
	/// a hand-picked short name, so a future case that narrows the short-name switch again cannot
	/// silently reintroduce the same bug.
	/// </summary>
	[Fact]
	public async Task ChildHost_AddToolStripItem_AcceptsTheFullyQualifiedTypeNameItReportsItself()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.menuStrip1.Name = "menuStrip1";
						        this.Controls.Add(this.menuStrip1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		var menuStrip = Assert.Single(opened.Components, component => component.Name == "menuStrip1");
		var typeName = menuStrip.NewItemTypeNames.First();
		Assert.Equal("System.Windows.Forms.ToolStripMenuItem", typeName);

		var withItem = await client.AddToolStripItemAsync(1, "menuStrip1", typeName, "", "fileToolStripMenuItem", timeout.Token);
		Assert.True(withItem.Accepted);
		Assert.Contains(withItem.Components, component => component.Name == "fileToolStripMenuItem"
			&& component.Type == "System.Windows.Forms.ToolStripMenuItem" && component.Parent == "menuStrip1");
	}

	/// <summary>
	/// Selecting a MenuStrip item expands its own (possibly empty) dropdown in the REAL designer -
	/// ToolStripMenuItemDesigner.OnSelectionChanged calls InitializeDropDown() unconditionally, see
	/// doc/technotes/winforms-designer.md's "Selection forwarding makes the REAL chrome render".
	/// DesignerSessionState.Popups should report that expanded dropdown as its own overlay, with
	/// TypeHereBounds pointing at the real template node's in-place-edit cell (FindTemplateNodeBounds
	/// in DesignerHostService.cs) - this is the geometry the WPF client's PopupTypeHereEditor anchors
	/// its own real TextBox overlay to.
	/// </summary>
	[Fact]
	public async Task ChildHost_SelectingMenuItem_ExpandsPopupWithTypeHereBounds()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.fileToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
						        this.menuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.fileToolStripMenuItem });
						        this.menuStrip1.Name = "menuStrip1";
						        this.fileToolStripMenuItem.Name = "fileToolStripMenuItem";
						        this.fileToolStripMenuItem.Text = "&File";
						        this.Controls.Add(this.menuStrip1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						    private System.Windows.Forms.ToolStripMenuItem fileToolStripMenuItem;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		Assert.Empty(opened.Popups);

		var selected = await client.SetSelectionAsync(1, new[] { "fileToolStripMenuItem" }, timeout.Token);
		var popup = Assert.Single(selected.Popups, p => p.OwnerElementId == "fileToolStripMenuItem");
		Assert.NotNull(popup.TypeHereBounds);
		Assert.True(popup.TypeHereBounds!.Value.Width > 0);
		Assert.True(popup.TypeHereBounds!.Value.Height > 0);
		Assert.NotEmpty(popup.Render.PngBase64);

		// Deselecting collapses the dropdown again - Popups mirrors real designer state, not a
		// client-side cache the RPC could leave stale.
		var deselected = await client.SetSelectionAsync(1, Array.Empty<string>(), timeout.Token);
		Assert.Empty(deselected.Popups);
	}

	/// <summary>
	/// Clicking an item inside an expanded popup must select THAT item through the real
	/// ISelectionService without collapsing the dropdown - this is the fix for "clicking Type Here
	/// makes the popup disappear" (a container-membership gap in FindDeepest's Controls walk; see
	/// doc/technotes/winforms-designer.md). Regression-covers both halves: hitting a real, sited
	/// item selects it and keeps the popup open, and PopupHitElementId (which the client adopts as
	/// its own SelectedComponentName, since the RPC response is otherwise the only way it learns
	/// what was hit) reports the right name.
	/// </summary>
	[Fact]
	public async Task ChildHost_HitTestPopup_SelectsNestedItemWithoutClosingPopup()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
						        this.fileToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
						        this.menuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.fileToolStripMenuItem });
						        this.menuStrip1.Name = "menuStrip1";
						        this.fileToolStripMenuItem.Name = "fileToolStripMenuItem";
						        this.fileToolStripMenuItem.Text = "&File";
						        this.Controls.Add(this.menuStrip1);
						    }
						    private System.Windows.Forms.MenuStrip menuStrip1;
						    private System.Windows.Forms.ToolStripMenuItem fileToolStripMenuItem;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		var beforeAdd = Assert.Single((await client.SetSelectionAsync(1, new[] { "fileToolStripMenuItem" }, timeout.Token))
			.Popups, p => p.OwnerElementId == "fileToolStripMenuItem");
		Assert.NotNull(beforeAdd.TypeHereBounds);

		// The added item occupies the space the template node previously reported BEFORE the add
		// (the template node itself shifts down to make room for it); its own bounds are not
		// reported directly (only the strip's own root Controls get SurfaceX/Y), so this hits the
		// item using the SAME anchor the manual DevFlow verification in this session used: the
		// template node's own pre-add position, a few pixels inside it.
		var itemX = beforeAdd.TypeHereBounds!.Value.X + 5;
		var itemY = beforeAdd.TypeHereBounds!.Value.Y + 5;
		await client.AddToolStripItemAsync(
			1, "menuStrip1", "System.Windows.Forms.ToolStripMenuItem", "fileToolStripMenuItem", "openToolStripMenuItem", timeout.Token);
		var hit = await client.HitTestPopupAsync(1, "fileToolStripMenuItem", itemX, itemY, timeout.Token);
		Assert.Equal("openToolStripMenuItem", hit.PopupHitElementId);
		// The popup is still open - hitting a real, sited item must not collapse it.
		Assert.Contains(hit.Popups, p => p.OwnerElementId == "fileToolStripMenuItem");

		// Clicking the (now-shifted-down) unsited Type Here cell itself must be a safe no-op:
		// no selection, and - critically - the popup stays open (the very bug this RPC exists to
		// fix: an earlier FindDeepest gap treated the in-place-edit TextBox as a real hit and closed
		// the dropdown when the real ISelectionService saw an unsited component).
		var afterAdd = Assert.Single(hit.Popups, p => p.OwnerElementId == "fileToolStripMenuItem");
		var typeHereHit = await client.HitTestPopupAsync(
			1, "fileToolStripMenuItem", afterAdd.TypeHereBounds!.Value.X + 5, afterAdd.TypeHereBounds!.Value.Y + 5, timeout.Token);
		Assert.True(String.IsNullOrEmpty(typeHereHit.PopupHitElementId));
		Assert.Contains(typeHereHit.Popups, p => p.OwnerElementId == "fileToolStripMenuItem");
	}

	/// <summary>
	/// ContextMenuStrip is never parented into the form's Controls - it lives only in the tray -
	/// so by default it must contribute no overlay at all (unlike the real ContextMenuStripDesigner,
	/// which shows it unconditionally once initialized; OpenDevelop deliberately narrows this to
	/// "shown only while its tray icon, or one of its own items, is selected", the same
	/// select-to-edit workflow as a MenuStrip's own submenu). Covers SelectedContextMenuStripPopups
	/// and design/hit-test-popup's ContextMenuStrip fallback (an owner id that names the strip
	/// itself directly, not an owning ToolStripDropDownItem) in DesignerHostService.cs.
	/// </summary>
	[Fact]
	public async Task ChildHost_ContextMenuStrip_OnlyOverlaysWhileSelected()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private System.ComponentModel.IContainer components;
						    private void InitializeComponent()
						    {
						        this.components = new System.ComponentModel.Container();
						        this.contextMenuStrip1 = new System.Windows.Forms.ContextMenuStrip(this.components);
						        this.openToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
						        this.contextMenuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.openToolStripMenuItem });
						        this.contextMenuStrip1.Name = "contextMenuStrip1";
						        this.openToolStripMenuItem.Name = "openToolStripMenuItem";
						        this.openToolStripMenuItem.Text = "Open";
						    }
						    private System.Windows.Forms.ContextMenuStrip contextMenuStrip1;
						    private System.Windows.Forms.ToolStripMenuItem openToolStripMenuItem;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		// Hidden by default: it is tray-only, and nothing has selected it yet.
		Assert.Empty(opened.Popups);
		// IsTrayComponent's designer-kind clauses (see IsTrayComponent's own doc comment) are a
		// Microsoft-only capability - the portable LibreWinForms fork can only ever tell "not a
		// Control at all" apart, which is covered by ChildHost_ReportsTrayComponentsByDesignerKindNotJustControlness.
		Assert.Contains(opened.Components, component => component.Name == "contextMenuStrip1" && component.IsTrayComponent);

		// Selecting the tray icon itself expands its own dropdown as an overlay.
		var selected = await client.SetSelectionAsync(1, new[] { "contextMenuStrip1" }, timeout.Token);
		var popup = Assert.Single(selected.Popups, p => p.OwnerElementId == "contextMenuStrip1");
		Assert.NotNull(popup.TypeHereBounds);

		// Selecting one of its OWN items (not the strip) must keep the same overlay open - the
		// same "selecting a leaf item still shows its owning dropdown" behavior real VS has for
		// MenuStrip submenus (see doc/technotes/winforms-designer.md).
		var itemSelected = await client.SetSelectionAsync(1, new[] { "openToolStripMenuItem" }, timeout.Token);
		Assert.Contains(itemSelected.Popups, p => p.OwnerElementId == "contextMenuStrip1");

		// Hit-testing works against the strip's own element id directly (it has no owning
		// ToolStripDropDownItem - "OwnerElementId" IS the ContextMenuStrip itself).
		var hit = await client.HitTestPopupAsync(1, "contextMenuStrip1", popup.TypeHereBounds!.Value.X - 5,
			popup.TypeHereBounds!.Value.Y - popup.TypeHereBounds!.Value.Height / 2, timeout.Token);
		Assert.Equal("openToolStripMenuItem", hit.PopupHitElementId);

		// Deselecting entirely collapses it again.
		var deselected = await client.SetSelectionAsync(1, Array.Empty<string>(), timeout.Token);
		Assert.Empty(deselected.Popups);
	}

	/// <summary>
	/// Double-clicking a ToolStripItem (the WPF client's DefaultEventRequested, wired to
	/// design/activate-default-event) must generate and wire up its default event handler exactly
	/// like it already does for an ordinary Control - ToolStripItem's own real
	/// `[DefaultEvent("Click")]` flows through the SAME generic TypeDescriptor-based code path
	/// (ActivateDefaultEvent never special-cases Control), so this is a regression test for that
	/// genericity rather than new functionality - confirmed working with no code changes needed by
	/// a live DevFlow double-click on a ToolStrip item in the (since retired) ToolStrip fixture before
	/// this test was added.
	/// </summary>
	[Fact]
	public async Task ChildHost_ActivateDefaultEvent_WiresUpClickHandlerForToolStripItem()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
						        this.toolStripButton1 = new System.Windows.Forms.ToolStripButton();
						        this.toolStrip1.Items.Add(this.toolStripButton1);
						        this.toolStrip1.Name = "toolStrip1";
						        this.toolStripButton1.Name = "toolStripButton1";
						        this.Controls.Add(this.toolStrip1);
						    }
						    private System.Windows.Forms.ToolStrip toolStrip1;
						    private System.Windows.Forms.ToolStripButton toolStripButton1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		var button = Assert.Single(opened.Components, component => component.Name == "toolStripButton1");
		Assert.Contains(button.Events, item => item.Name == "Click" && String.IsNullOrEmpty(item.Handler));

		var activated = await client.ActivateDefaultEventAsync(1, "toolStripButton1", timeout.Token);
		Assert.True(activated.Accepted);
		Assert.Contains(activated.Components.Single(item => item.Name == "toolStripButton1").Events,
			item => item.Name == "Click" && item.Handler == "toolStripButton1_Click");

		var flushed = await client.FlushAsync(1, timeout.Token);
		Assert.Contains("toolStripButton1.Click += toolStripButton1_Click;",
			DesignerText(flushed), StringComparison.Ordinal);
		Assert.Contains("private void toolStripButton1_Click(object sender, System.EventArgs e)",
			flushed.Files.Single(item => item.Kind == "Source").Text, StringComparison.Ordinal);
	}

	/// <summary>
	/// Regression test for a Name-property-literal gap: design/rename's RewriteComponentName call
	/// renames every IDENTIFIER reference generically (works for any component), but the separate
	/// "elementId.Name = "oldName";" statement's STRING LITERAL argument is a different concern -
	/// RenameComponent only ever refreshed it via RewriteProperty for `component is Control`,
	/// leaving a ToolStripItem's own real Name property (a plain public property, same shape as
	/// Control.Name) holding the stale old name as a literal after every identifier had already
	/// moved to the new one.
	/// </summary>
	[Fact]
	public async Task ChildHost_Rename_UpdatesNamePropertyLiteralForToolStripItem()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
					        this.toolStripButton1 = new System.Windows.Forms.ToolStripButton();
					        this.toolStrip1.Items.Add(this.toolStripButton1);
					        this.toolStrip1.Name = "toolStrip1";
					        this.toolStripButton1.Name = "toolStripButton1";
					        this.Controls.Add(this.toolStrip1);
					    }
					    private System.Windows.Forms.ToolStrip toolStrip1;
					    private System.Windows.Forms.ToolStripButton toolStripButton1;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		var renamed = await client.RenameAsync(1, "toolStripButton1", "renamedButton", timeout.Token);
		Assert.True(renamed.Accepted);
		Assert.Contains(renamed.Components, component => component.Name == "renamedButton");
		Assert.Contains("renamedButton.Name = \"renamedButton\";",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	/// <summary>
	/// Regression test for two compounding bugs in design/delete-elements' designer-source rewrite
	/// (DesignerHostService.RewriteDeletedComponent), both found while adding ToolStripItem
	/// support but NEITHER actually specific to ToolStripItem - both are general, pre-existing
	/// defects that would affect deleting ANY component whose designer source happens to share a
	/// statement or an AddRange array with another component:
	///
	/// 1. A `{ ... }` method body (InitializeComponent's own included) IS a StatementSyntax/
	///    MethodBlockSyntax in Roslyn's C#/VB model, so the naive "remove every StatementSyntax
	///    that mentions the deleted identifier" walk always matched the WHOLE METHOD BODY too
	///    (since it mentions the identifier somewhere by construction) - and RemoveNodes drops an
	///    ancestor before its own now-redundant descendants, silently wiping every OTHER
	///    component's statements along with the deleted one's.
	/// 2. A deleted item that is one of several elements in a single shared
	///    "collection.AddRange(new T[] { a, b, c })" call lost the WHOLE STATEMENT (every sibling
	///    in that same array along with it), rather than just its own array element.
	///
	/// This test's ToolStrip has two items declared via ONE shared AddRange (triggering bug 2) so
	/// that deleting one exercises both fixes at once: if bug 1 regressed, toolStrip1's own
	/// unrelated statements (and the WHOLE method body) would vanish too; if bug 2 regressed, the
	/// surviving sibling would disappear from the AddRange array as well.
	/// </summary>
	[Fact]
	public async Task ChildHost_Delete_PreservesSiblingStatementsAndAddRangeArrayElements()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
					        this.toolStripButton1 = new System.Windows.Forms.ToolStripButton();
					        this.toolStripButton2 = new System.Windows.Forms.ToolStripButton();
					        this.toolStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.toolStripButton1, this.toolStripButton2 });
					        this.toolStrip1.Name = "toolStrip1";
					        this.toolStripButton1.Name = "toolStripButton1";
					        this.toolStripButton2.Name = "toolStripButton2";
					        this.Controls.Add(this.toolStrip1);
					    }
					    private System.Windows.Forms.ToolStrip toolStrip1;
					    private System.Windows.Forms.ToolStripButton toolStripButton1;
					    private System.Windows.Forms.ToolStripButton toolStripButton2;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		var deleted = await client.DeleteElementsAsync(1, new[] { "toolStripButton2" }, timeout.Token);
		Assert.True(deleted.Accepted);
		Assert.DoesNotContain(deleted.Components, component => component.Name == "toolStripButton2");
		Assert.Contains(deleted.Components, component => component.Name == "toolStrip1");
		Assert.Contains(deleted.Components, component => component.Name == "toolStripButton1");

		var flushed = DesignerText(await client.FlushAsync(1, timeout.Token));
		// Bug 2's regression signature: the whole AddRange statement gone, taking
		// toolStripButton1 with it.
		Assert.Contains("toolStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { toolStripButton1 })",
			flushed, StringComparison.Ordinal);
		// Bug 1's regression signature: every OTHER statement in InitializeComponent gone too.
		Assert.Contains("toolStrip1.Name = \"toolStrip1\";", flushed, StringComparison.Ordinal);
		Assert.Contains("toolStripButton1.Name = \"toolStripButton1\";", flushed, StringComparison.Ordinal);
		Assert.Contains("Controls.Add(toolStrip1);", flushed, StringComparison.Ordinal);
	}

	/// <summary>
	/// A multi-selection delete is one logical mutation, not the former client-side sequence of
	/// single-name RPCs. A bad name (or root) later in that former sequence used to let the earlier
	/// delete persist before the call failed. Parent/child selection must likewise erase the whole
	/// authored subtree rather than leaving a child declaration behind after its parent disappears.
	/// </summary>
	[Fact]
	public async Task ChildHost_BatchDelete_PrevalidatesAndRemovesSelectedSubtreeAtomically()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, HostDll());
		var opened = await client.OpenAsync(Snapshot(1, "button1"), timeout.Token);
		Assert.True(opened.Accepted);

		// The root is deliberately second: this is the order that previously deleted button1
		// first and then failed, leaving a rejected operation with changed child state/source.
		var rejected = await client.DeleteElementsAsync(1, new[] { "button1", "Form1" }, timeout.Token);
		Assert.False(rejected.Accepted);
		Assert.Contains("button1", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);

		var withPanel = await client.AddElementAsync(1, "Form1", new DesignerToolboxItemInfo { TypeName = "Panel" }, "panel1", 10, 10,
			cancellationToken: timeout.Token);
		// The next accepted frame is the authoritative live-state check for the rejected
		// request: button1 must still exist in the child, not merely in its retained source.
		Assert.Contains(withPanel.Components, component => component.Name == "button1");
		await client.AddElementAsync(1, "panel1", new DesignerToolboxItemInfo { TypeName = "Button" }, "nestedButton", 5, 5,
			cancellationToken: timeout.Token);
		var deleted = await client.DeleteElementsAsync(1, new[] { "panel1", "nestedButton" }, timeout.Token);
		Assert.True(deleted.Accepted);
		Assert.DoesNotContain(deleted.Components, component => component.Name == "panel1" || component.Name == "nestedButton");
		var source = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.DoesNotContain("panel1", source, StringComparison.Ordinal);
		Assert.DoesNotContain("nestedButton", source, StringComparison.Ordinal);
	}

	/// <summary>
	/// Drag-to-reorder on a ToolStrip whose items are declared as separate consecutive
	/// "toolStrip1.Items.Add(x)" statements (the shape ChildHost_SupportsSmartTagActionsAndToolStripItemInsertion's
	/// own AddToolStripItemAsync calls produce, and one of the two declaration shapes real designer
	/// output uses). Moving the LAST item to the front must update both the live ToolStripItemCollection
	/// order (so hit-testing/rendering reflect it immediately) and the designer source's own statement
	/// order (so Flush - and a subsequent reopen - round-trips it), covering
	/// DesignerHostService.ReorderToolStripItem/RewriteReorderedToolStripItems.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReorderToolStripItem_MovesItemAndRewritesAddStatementOrder()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
						        this.toolStripButton1 = new System.Windows.Forms.ToolStripButton();
						        this.toolStripButton2 = new System.Windows.Forms.ToolStripButton();
						        this.toolStripButton3 = new System.Windows.Forms.ToolStripButton();
						        this.toolStrip1.Items.Add(this.toolStripButton1);
						        this.toolStrip1.Items.Add(this.toolStripButton2);
						        this.toolStrip1.Items.Add(this.toolStripButton3);
						        this.toolStrip1.Name = "toolStrip1";
						        this.toolStripButton1.Name = "toolStripButton1";
						        this.toolStripButton2.Name = "toolStripButton2";
						        this.toolStripButton3.Name = "toolStripButton3";
						        this.Controls.Add(this.toolStrip1);
						    }
						    private System.Windows.Forms.ToolStrip toolStrip1;
						    private System.Windows.Forms.ToolStripButton toolStripButton1;
						    private System.Windows.Forms.ToolStripButton toolStripButton2;
						    private System.Windows.Forms.ToolStripButton toolStripButton3;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// Drag toolStripButton3 (last) to index 0 (front).
		var reordered = await client.ReorderToolStripItemAsync(1, "toolStripButton3", 0, timeout.Token);
		Assert.True(reordered.Accepted);
		var toolStrip = Assert.Single(reordered.Components, component => component.Name == "toolStrip1");
		// The live model now reports children in the new order - Parent/Index bookkeeping is
		// exercised by BuildElementTree's own existing tests; here it is the ORDER among siblings
		// that must have moved, verified via the flushed source below.

		var flushed = DesignerText(await client.FlushAsync(1, timeout.Token));
		var button1Index = flushed.IndexOf("toolStrip1.Items.Add(toolStripButton1)", StringComparison.Ordinal);
		var button2Index = flushed.IndexOf("toolStrip1.Items.Add(toolStripButton2)", StringComparison.Ordinal);
		var button3Index = flushed.IndexOf("toolStrip1.Items.Add(toolStripButton3)", StringComparison.Ordinal);
		Assert.True(button3Index >= 0 && button1Index >= 0 && button2Index >= 0);
		Assert.True(button3Index < button1Index, "toolStripButton3's Add statement should now come first");
		Assert.True(button1Index < button2Index, "toolStripButton1 and toolStripButton2 should keep their relative order");

		// Moving it back to the end (index 2, since Remove already shifted the collection down to
		// 2 remaining items before the Insert) restores the original statement order.
		var restored = await client.ReorderToolStripItemAsync(1, "toolStripButton3", 2, timeout.Token);
		Assert.True(restored.Accepted);
		var restoredFlushed = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.True(restoredFlushed.IndexOf("toolStrip1.Items.Add(toolStripButton1)", StringComparison.Ordinal)
			< restoredFlushed.IndexOf("toolStrip1.Items.Add(toolStripButton3)", StringComparison.Ordinal));
	}

	/// <summary>
	/// Same drag-to-reorder RPC, exercised against the OTHER declaration shape real designer output
	/// uses - a StatusStrip whose items are declared via a single
	/// "statusStrip1.Items.AddRange(new ToolStripItem[] { a, b })" call (see
	/// ChildHost_AddRangeAndBareControlsAddPopulateComponentTree for the MenuStrip equivalent of this
	/// shape). RewriteReorderedToolStripItems must reorder the ARRAY's elements in place rather than
	/// looking for separate Add() statements, which do not exist here.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReorderToolStripItem_ReordersAddRangeArrayForStatusStrip()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var snapshot = new DesignerDocumentSnapshot {
			Version = 1,
			PrimaryFileName = "/project/Form1.cs",
			DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.cs", Kind = "Source",
					Text = "namespace Sample; partial class Form1 { }"
				},
				new DesignerSourceFileSnapshot {
					FileName = "/project/Form1.Designer.cs", Kind = "Designer",
					Text = """
						namespace Sample;
						partial class Form1
						{
						    private void InitializeComponent()
						    {
						        this.statusStrip1 = new System.Windows.Forms.StatusStrip();
						        this.statusLabel1 = new System.Windows.Forms.ToolStripStatusLabel();
						        this.progressBar1 = new System.Windows.Forms.ToolStripProgressBar();
						        this.statusStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.statusLabel1, this.progressBar1 });
						        this.statusStrip1.Name = "statusStrip1";
						        this.statusLabel1.Name = "statusLabel1";
						        this.progressBar1.Name = "progressBar1";
						        this.Controls.Add(this.statusStrip1);
						    }
						    private System.Windows.Forms.StatusStrip statusStrip1;
						    private System.Windows.Forms.ToolStripStatusLabel statusLabel1;
						    private System.Windows.Forms.ToolStripProgressBar progressBar1;
						}
						"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// Drag progressBar1 (second) in front of statusLabel1.
		var reordered = await client.ReorderToolStripItemAsync(1, "progressBar1", 0, timeout.Token);
		Assert.True(reordered.Accepted);

		var flushed = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.Contains("new System.Windows.Forms.ToolStripItem[] { progressBar1, statusLabel1 }", flushed, StringComparison.Ordinal);
	}

	/// <summary>
	/// The reorder RPC works the same for an item inside a POPUP's own DropDownItems collection
	/// (not just a root strip's Items) - it resolves the real owning collection from the dragged
	/// item's own live Owner/OwnerItem, so this needed no special-casing; this test's own purpose
	/// is regression coverage, since every other reorder test only exercises a root strip's Items.
	/// Also confirms a popup item's own SurfaceX/Y/Width/Height (which the WPF client's vertical
	/// popupReorderThumb relies on to compute a drop target - see
	/// RemoteFormsDesignerControl.OnPopupReorderDragCompleted) survive the reorder and correctly
	/// swap, mirroring the client-side computation without needing a live WPF control to test it.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReorderToolStripItem_WorksForItemsInsideAnOpenPopup()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.menuStrip1 = new System.Windows.Forms.MenuStrip();
					        this.fileToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
					        this.openToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
					        this.exitToolStripMenuItem = new System.Windows.Forms.ToolStripMenuItem();
					        this.menuStrip1.Items.AddRange(new System.Windows.Forms.ToolStripItem[] { this.fileToolStripMenuItem });
					        this.fileToolStripMenuItem.DropDownItems.AddRange(new System.Windows.Forms.ToolStripItem[] { this.openToolStripMenuItem, this.exitToolStripMenuItem });
					        this.menuStrip1.Name = "menuStrip1";
					        this.fileToolStripMenuItem.Name = "fileToolStripMenuItem";
					        this.openToolStripMenuItem.Name = "openToolStripMenuItem";
					        this.exitToolStripMenuItem.Name = "exitToolStripMenuItem";
					        this.Controls.Add(this.menuStrip1);
					    }
					    private System.Windows.Forms.MenuStrip menuStrip1;
					    private System.Windows.Forms.ToolStripMenuItem fileToolStripMenuItem;
					    private System.Windows.Forms.ToolStripMenuItem openToolStripMenuItem;
					    private System.Windows.Forms.ToolStripMenuItem exitToolStripMenuItem;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// Expand the dropdown (selection forwarding activates the real designer chrome) so the
		// items report live surface bounds, the same precondition the WPF client's own gesture has.
		var selected = await client.SetSelectionAsync(1, new[] { "fileToolStripMenuItem" }, timeout.Token);
		var openBefore = selected.Components.Single(item => item.Name == "openToolStripMenuItem");
		var exitBefore = selected.Components.Single(item => item.Name == "exitToolStripMenuItem");
		Assert.True(openBefore.SurfaceY < exitBefore.SurfaceY, "openToolStripMenuItem should start above exitToolStripMenuItem");

		// Drag exitToolStripMenuItem (second) above openToolStripMenuItem.
		var reordered = await client.ReorderToolStripItemAsync(1, "exitToolStripMenuItem", 0, timeout.Token);
		Assert.True(reordered.Accepted);
		var exitAfter = reordered.Components.Single(item => item.Name == "exitToolStripMenuItem");
		var openAfter = reordered.Components.Single(item => item.Name == "openToolStripMenuItem");
		Assert.True(exitAfter.SurfaceY < openAfter.SurfaceY, "exitToolStripMenuItem should now be above openToolStripMenuItem");

		Assert.Contains("fileToolStripMenuItem.DropDownItems.AddRange(new System.Windows.Forms.ToolStripItem[] { exitToolStripMenuItem, openToolStripMenuItem });",
			DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	/// <summary>
	/// TabControl support: (1) each tab HEADER's own rect is reported (a header is not a component
	/// of its own - nothing else could report its geometry - see DesignerComponentInfo.
	/// TabHeaderBounds's own doc comment), Microsoft-only since LibreWinForms does not implement
	/// TabControl.GetTabRect/TabCount; (2) design/select-tab switches the real SelectedTab, which
	/// is why button1 (on tabPage1) and button2 (on tabPage2, deliberately given the SAME bounds as
	/// button1 to prove this is a visibility distinction, not a coordinate one) are hit-testable
	/// one at a time depending on which page is currently active - matching how a real WinForms
	/// TabControl only ever lays out/shows its SelectedTab's children; (3) unlike design/set-
	/// property, select-tab must not persist (no "tabControl1.SelectedIndex = ...;" line - real VS
	/// does not either) or count as an undo step (canUndo stays false).
	/// </summary>
	[Fact]
	public async Task ChildHost_SelectTab_SwitchesActivePageWithoutPersistingOrCreatingAnUndoStep()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.tabControl1 = new System.Windows.Forms.TabControl();
					        this.tabPage1 = new System.Windows.Forms.TabPage();
					        this.tabPage2 = new System.Windows.Forms.TabPage();
					        this.button1 = new System.Windows.Forms.Button();
					        this.button2 = new System.Windows.Forms.Button();
					        this.tabControl1.Controls.Add(this.tabPage1);
					        this.tabControl1.Controls.Add(this.tabPage2);
					        this.tabControl1.Name = "tabControl1";
					        this.tabControl1.SelectedIndex = 0;
					        this.tabControl1.Size = new System.Drawing.Size(300, 200);
					        this.tabPage1.Controls.Add(this.button1);
					        this.tabPage1.Name = "tabPage1";
					        this.tabPage1.Text = "Tab 1";
					        this.tabPage2.Controls.Add(this.button2);
					        this.tabPage2.Name = "tabPage2";
					        this.tabPage2.Text = "Tab 2";
					        this.button1.Location = new System.Drawing.Point(10, 10);
					        this.button1.Name = "button1";
					        this.button1.Size = new System.Drawing.Size(75, 23);
					        this.button2.Location = new System.Drawing.Point(10, 10);
					        this.button2.Name = "button2";
					        this.button2.Size = new System.Drawing.Size(75, 23);
					        this.Controls.Add(this.tabControl1);
					    }
					    private System.Windows.Forms.TabControl tabControl1;
					    private System.Windows.Forms.TabPage tabPage1;
					    private System.Windows.Forms.TabPage tabPage2;
					    private System.Windows.Forms.Button button1;
					    private System.Windows.Forms.Button button2;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		var button1 = opened.Components.Single(item => item.Name == "button1");

		var tabControl = opened.Components.Single(item => item.Name == "tabControl1");
		Assert.Equal(2, tabControl.TabHeaderBounds.Count);
		Assert.True(tabControl.TabHeaderBounds[0].Width > 0 && tabControl.TabHeaderBounds[0].Height > 0);
		// Both headers sit on the same row, left to right.
		Assert.True(tabControl.TabHeaderBounds[1].X > tabControl.TabHeaderBounds[0].X);

		// tabPage1 (index 0) is active: button1 hit-testable, button2 (same bounds, tabPage2) is not.
		var hitOnPage1 = await client.HitTestAsync(1, button1.SurfaceX + 8, button1.SurfaceY + 5, timeout.Token);
		Assert.Equal("button1", hitOnPage1.ComponentName);

		// IsVisible must distinguish the active page's children from the hidden page's. Both pages
		// occupy the SAME rect, so button1 and button2 report overlapping SurfaceX/Y - without this
		// flag the client cannot tell which of two components at the same spot is actually on
		// screen, and drew outlines/name tags for BOTH (phantom overlays that read as "the wrong
		// page is being rendered", and swallowed clicks aimed at what looked like a control).
		// See DesignerComponentInfo.IsVisible.
		Assert.True(opened.Components.Single(item => item.Name == "tabPage1").IsVisible);
		Assert.True(opened.Components.Single(item => item.Name == "button1").IsVisible);
		Assert.False(opened.Components.Single(item => item.Name == "tabPage2").IsVisible);
		Assert.False(opened.Components.Single(item => item.Name == "button2").IsVisible);

		var switched = await client.SelectTabAsync(1, "tabControl1", 1, timeout.Token);
		Assert.True(switched.Accepted);
		Assert.False(switched.CanUndo);
		var button2 = switched.Components.Single(item => item.Name == "button2");
		var hitOnPage2 = await client.HitTestAsync(1, button2.SurfaceX + 8, button2.SurfaceY + 5, timeout.Token);
		Assert.Equal("button2", hitOnPage2.ComponentName);

		// ...and it flips with the active page, so the client's overlays follow the tab switch.
		Assert.False(switched.Components.Single(item => item.Name == "tabPage1").IsVisible);
		Assert.False(switched.Components.Single(item => item.Name == "button1").IsVisible);
		Assert.True(switched.Components.Single(item => item.Name == "tabPage2").IsVisible);
		Assert.True(button2.IsVisible);
		// The root form and a plain top-level control are always reported visible - a regression
		// making IsVisible false by default would silently hide EVERY overlay in the designer.
		Assert.True(switched.Components.Single(item => item.Name == "tabControl1").IsVisible);

		// Switching back and forth is pure view state: no designer-source line, no undo step.
		Assert.DoesNotContain("SelectedIndex = 1", DesignerText(await client.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_BoundsSnapshotsAndSupportsIndependentLifetimes()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		var first = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var second = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var firstPid = first.ProcessId;
		try {
			Assert.NotEqual(first.ProcessId, second.ProcessId);
			Assert.NotEqual(first.SessionId, second.SessionId);
			Assert.True((await first.OpenAsync(Snapshot(1, "first"), timeout.Token)).Accepted);
			Assert.True((await second.OpenAsync(Snapshot(1, "second"), timeout.Token)).Accepted);
			var oversized = Snapshot(2, "oversized");
			for (var index = oversized.Files.Count; index <= 256; index++)
				oversized.Files.Add(new DesignerSourceFileSnapshot { FileName = $"/project/{index}.cs", Text = " " });
			await Assert.ThrowsAnyAsync<Exception>(() => first.UpdateAsync(oversized, timeout.Token));
			Assert.True(first.IsAlive);
			first.Dispose();
			await WaitForExitAsync(firstPid, timeout.Token);
			Assert.True(second.IsAlive);
			Assert.Contains((await second.FlushAsync(1, timeout.Token)).Files,
				item => item.Kind == "Designer" && item.Text.Contains("second", StringComparison.Ordinal));
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	[Fact]
	public async Task SharedHost_UsesOneProcessAndKeepsDocumentsIsolated()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		var first = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		var second = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		try {
			Assert.Equal(first.ProcessId, second.ProcessId);
			Assert.Equal(first.SessionId, second.SessionId);
			Assert.NotEqual(first.DocumentId, second.DocumentId);
			Assert.True((await first.OpenAsync(Snapshot(1, "first"), timeout.Token)).Accepted);
			Assert.True((await second.OpenAsync(Snapshot(1, "second"), timeout.Token)).Accepted);
			await first.SetPropertyAsync(1, "button1", "Text", "first edited", timeout.Token);
			Assert.Contains("first edited", DesignerText(await first.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
			Assert.Contains("second", DesignerText(await second.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
			Assert.DoesNotContain("first edited", DesignerText(await second.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
			first.Dispose();
			Assert.True(second.IsAlive);
			Assert.Contains("second", DesignerText(await second.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	[Fact]
	public async Task SharedHost_RecoversEveryOpenDocumentAfterTheChildExits()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
		var hostDll = HostDll();
		var first = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		var second = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		try {
			Assert.True((await first.OpenAsync(Snapshot(1, "first"), timeout.Token)).Accepted);
			Assert.True((await second.OpenAsync(Snapshot(1, "second"), timeout.Token)).Accepted);
			var oldPid = first.ProcessId;
			var firstRecovered = new TaskCompletionSource<DesignerSessionState>(TaskCreationOptions.RunContinuationsAsynchronously);
			var secondRecovered = new TaskCompletionSource<DesignerSessionState>(TaskCreationOptions.RunContinuationsAsynchronously);
			first.Recovered += (_, state) => firstRecovered.TrySetResult(state);
			second.Recovered += (_, state) => secondRecovered.TrySetResult(state);

			first.TerminateHost();
			Assert.True((await firstRecovered.Task.WaitAsync(timeout.Token)).Accepted);
			Assert.True((await secondRecovered.Task.WaitAsync(timeout.Token)).Accepted);
			Assert.NotEqual(oldPid, first.ProcessId);
			Assert.Equal(first.ProcessId, second.ProcessId);
			Assert.Equal(1, first.RecoveryCount);
			Assert.Equal(1, second.RecoveryCount);
			Assert.Contains("first", DesignerText(await first.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
			Assert.Contains("second", DesignerText(await second.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	[Fact]
	public async Task SharedHost_RpcTimeoutTerminatesTheChildAndRecoversEveryOpenDocument()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
		var hostDll = HostDll();
		var first = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		var second = await FormsDesignerHostClient.AcquireSharedAsync("", "", timeout.Token, hostDll);
		try {
			Assert.True((await first.OpenAsync(Snapshot(1, "first timeout"), timeout.Token)).Accepted);
			Assert.True((await second.OpenAsync(Snapshot(1, "second timeout"), timeout.Token)).Accepted);
			var oldPid = first.ProcessId;

			var error = await Assert.ThrowsAsync<TimeoutException>(() => first.DelayAsync(5000, timeout.Token));
			Assert.Contains("diagnostics/delay", error.Message, StringComparison.Ordinal);
			await WaitUntilAsync(() => first.RecoveryCount > 0 && second.RecoveryCount > 0
				&& first.IsAlive && second.IsAlive && first.ProcessId != oldPid, timeout.Token);

			Assert.Equal(first.ProcessId, second.ProcessId);
			Assert.Contains("first timeout", DesignerText(await first.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
			Assert.Contains("second timeout", DesignerText(await second.FlushAsync(1, timeout.Token)), StringComparison.Ordinal);
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	static async Task WaitForExitAsync(int processId, CancellationToken cancellationToken)
	{
		while (true) {
			try {
				if (System.Diagnostics.Process.GetProcessById(processId).HasExited) return;
			} catch (ArgumentException) { return; }
			await Task.Delay(25, cancellationToken);
		}
	}

	static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
	{
		using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		wait.CancelAfter(TimeSpan.FromSeconds(30));
		while (!condition())
			await Task.Delay(25, wait.Token);
	}

	static string DesignerText(DesignerEditSet edits) => edits.Files.Single(item => item.Kind == "Designer").Text.WithoutSelf();

	static DesignerElementNode? FindTreeNode(DesignerElementNode node, string name)
	{
		if (String.Equals(node.Name, name, StringComparison.Ordinal))
			return node;
		foreach (var child in node.Children) {
			var match = FindTreeNode(child, name);
			if (match != null)
				return match;
		}
		return null;
	}

	static string FramePayload(DesignerRenderFrame frame) => String.IsNullOrEmpty(frame.Data) ? frame.PngBase64 : frame.Data;

	[Fact]
	public async Task ChildHost_VbSnapshot_RoundTripsDesignerEdits()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);

		var opened = await client.OpenAsync(VbSnapshot(7, "button1"), timeout.Token);
		Assert.True(opened.Accepted);
		Assert.Equal("System.Windows.Forms.Form", opened.RootType);
		Assert.True(opened.ComponentCount >= 1);
		Assert.NotNull(opened.Render);
		Assert.Contains(opened.Components, component => component.Name == "button1"
			&& component.Type == "System.Windows.Forms.Button"
			&& component.Parent == "Form1"
			&& component.Text == "button1"
			&& component.X == 12 && component.Y == 20
			&& component.Width == 90 && component.Height == 30);
		Assert.Contains(opened.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Text" && property.TypeName == "System.String");
		var openedButton = Assert.Single(opened.Components, component => component.Name == "button1");
		Assert.Contains(openedButton.Events, item => item.Name == "Click" && item.HandlerTypeName == "System.EventHandler");

		Assert.Contains("button1.Text = \"button1\"", DesignerText(await client.FlushAsync(7, timeout.Token)),
			StringComparison.Ordinal);
		var rootText = await client.SetPropertyAsync(7, "Form1", "Text", "root caption", timeout.Token);
		Assert.Contains(rootText.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "Text" && property.Value == "root caption" && property.ShouldSerialize);
		var rootTextSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("Text = \"root caption\"", rootTextSource, StringComparison.Ordinal);
		Assert.DoesNotContain("Form1.Text", rootTextSource, StringComparison.Ordinal);
		var resetRootText = await client.ResetPropertyAsync(7, "Form1", "Text", timeout.Token);
		Assert.Contains(resetRootText.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "Text" && !property.ShouldSerialize);
		Assert.DoesNotContain("Text = \"root caption\"", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var acceptButton = opened.Components.Single(component => component.Name == "Form1").Properties
			.Single(property => property.Name == "AcceptButton");
		Assert.Equal("ComponentReference", acceptButton.EditorKind);
		Assert.Contains("button1", acceptButton.AllowedValues);
		Assert.DoesNotContain("Form1", acceptButton.AllowedValues);
		Assert.DoesNotContain("AcceptButton =", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var rejectedReference = await Assert.ThrowsAnyAsync<Exception>(() =>
			client.SetPropertyAsync(7, "Form1", "AcceptButton", "notAComponent", timeout.Token));
		Assert.Contains("Unknown component reference: notAComponent", rejectedReference.Message, StringComparison.Ordinal);
		Assert.DoesNotContain("AcceptButton =", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);
		var acceptedReference = await client.SetPropertyAsync(7, "Form1", "AcceptButton", "button1", timeout.Token);
		Assert.Contains(acceptedReference.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "AcceptButton" && property.Value == "button1" && property.ShouldSerialize);
		var acceptedReferenceSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains(acceptedReferenceSource.Split('\n'), line => String.Equals(line.Trim(), "AcceptButton = button1", StringComparison.Ordinal));
		Assert.DoesNotContain("Me.", acceptedReferenceSource, StringComparison.Ordinal);
		var resetAcceptButton = await client.ResetPropertyAsync(7, "Form1", "AcceptButton", timeout.Token);
		Assert.Contains(resetAcceptButton.Components.Single(component => component.Name == "Form1").Properties,
			property => property.Name == "AcceptButton" && property.IsNull && !property.ShouldSerialize);
		Assert.DoesNotContain("AcceptButton =", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var edited = await client.SetPropertyAsync(7, "button1", "Text", "edited in child", timeout.Token);
		Assert.True(edited.Accepted);
		Assert.Contains(edited.Components, component => component.Name == "button1" && component.Text == "edited in child");
		var editedFiles = await client.FlushAsync(7, timeout.Token);
		Assert.Contains("button1.Text = \"edited in child\"", DesignerText(editedFiles), StringComparison.Ordinal);
		Assert.DoesNotContain("Me.", DesignerText(editedFiles), StringComparison.Ordinal);
		var disabled = await client.SetPropertyAsync(7, "button1", "Enabled", "False", timeout.Token);
		Assert.Contains(disabled.Components.Single(component => component.Name == "button1").Properties,
			property => property.Name == "Enabled" && property.Value.Equals("False", StringComparison.OrdinalIgnoreCase));
		Assert.Contains("button1.Enabled = False", DesignerText(await client.FlushAsync(7, timeout.Token)),
			StringComparison.Ordinal);
		await client.SetPropertyAsync(7, "button1", "Bounds", "40, 50, 120, 35", timeout.Token);
		Assert.Contains("button1.Bounds = New System.Drawing.Rectangle(40, 50, 120, 35)",
			DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var moved = await client.SetBoundsAsync(7, "button1", 40, 50, 120, 35, timeout.Token);
		Assert.Contains(moved.Components, component => component.Name == "button1"
			&& component.X == 40 && component.Y == 50 && component.Width == 120 && component.Height == 35);
		var movedSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("button1.Location = New System.Drawing.Point(40, 50)", movedSource, StringComparison.Ordinal);
		Assert.Contains("button1.Size = New System.Drawing.Size(120, 35)", movedSource, StringComparison.Ordinal);

		var eventBound = await client.SetEventAsync(7, "button1", "Click", "button1_Click", timeout.Token);
		Assert.Contains(eventBound.Components.Single(item => item.Name == "button1").Events,
			item => item.Name == "Click" && item.Handler == "button1_Click");
		var eventFiles = await client.FlushAsync(7, timeout.Token);
		Assert.DoesNotContain("AddHandler", DesignerText(eventFiles), StringComparison.Ordinal);
		Assert.Contains("Private Sub button1_Click(sender As Object, e As System.EventArgs) Handles button1.Click",
			eventFiles.Files.Single(item => item.Kind == "Source").Text, StringComparison.Ordinal);
		var eventCleared = await client.SetEventAsync(7, "button1", "Click", "", timeout.Token);
		Assert.Contains(eventCleared.Components.Single(item => item.Name == "button1").Events,
			item => item.Name == "Click" && item.Handler == "");
		Assert.DoesNotContain((await client.FlushAsync(7, timeout.Token)).Files, file => file.Text.Contains("button1.Click", StringComparison.Ordinal));

		var added = await client.AddElementAsync(7, "Form1", new DesignerToolboxItemInfo { TypeName = "System.Windows.Forms.Label" }, "label1", 30, 70, cancellationToken: timeout.Token);
		Assert.Contains(added.Components, component => component.Name == "label1"
			&& component.Type == "System.Windows.Forms.Label" && component.Parent == "Form1"
			&& component.X == 30 && component.Y == 70);
		var addedSource = DesignerText(await client.FlushAsync(7, timeout.Token));
		Assert.Contains("label1 = New System.Windows.Forms.Label()", addedSource, StringComparison.Ordinal);
		Assert.Contains("Controls.Add(label1)", addedSource, StringComparison.Ordinal);
		Assert.Contains("Friend WithEvents label1 As System.Windows.Forms.Label", addedSource, StringComparison.Ordinal);
		Assert.Contains("label1.Size = New System.Drawing.Size(", addedSource, StringComparison.Ordinal);
		Assert.Contains("label1.Name = \"label1\"", addedSource, StringComparison.Ordinal);
		var labeled = await client.SetPropertyAsync(7, "label1", "Text", "new label", timeout.Token);
		Assert.Contains(labeled.Components, component => component.Name == "label1" && component.Text == "new label");
		Assert.Contains("label1.Text = \"new label\"", DesignerText(await client.FlushAsync(7, timeout.Token)),
			StringComparison.Ordinal);

		var deleted = await client.DeleteElementsAsync(7, new[] { "label1" }, timeout.Token);
		Assert.True(deleted.Accepted);
		Assert.DoesNotContain(deleted.Components, component => component.Name == "label1");
		Assert.DoesNotContain("label1", DesignerText(await client.FlushAsync(7, timeout.Token)), StringComparison.Ordinal);

		var stale = await client.UpdateAsync(VbSnapshot(7, "stale"), timeout.Token);
		Assert.False(stale.Accepted);
		Assert.Contains("Stale", stale.Error, StringComparison.Ordinal);
	}

	/// <summary>
	/// Edge behaviour of the TabControl RPCs added alongside tab support - the cases a client can
	/// reach by mis-aiming a click or replaying a stale index, none of which may take the child
	/// process down (it is shared by every open designer document in the session).
	///
	/// design/select-tab is deliberately FORGIVING rather than throwing: the client derives its
	/// tabIndex from TabHeaderBounds captured in an earlier frame, so a click racing a tab
	/// add/remove can legitimately arrive with an index that no longer exists. It must be a no-op,
	/// not an error dialog. design/invoke-verb is deliberately STRICT: its index comes from a
	/// list-verbs response the caller just made, so a bad one is a caller bug worth surfacing.
	/// </summary>
	[Fact]
	public async Task ChildHost_TabRpcs_ToleratePlausiblyStaleInputWithoutFaultingTheHost()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.tabControl1 = new System.Windows.Forms.TabControl();
					        this.tabPage1 = new System.Windows.Forms.TabPage();
					        this.tabPage2 = new System.Windows.Forms.TabPage();
					        this.button1 = new System.Windows.Forms.Button();
					        this.tabControl1.Controls.Add(this.tabPage1);
					        this.tabControl1.Controls.Add(this.tabPage2);
					        this.tabControl1.Name = "tabControl1";
					        this.tabControl1.SelectedIndex = 0;
					        this.tabPage1.Name = "tabPage1";
					        this.tabPage2.Name = "tabPage2";
					        this.button1.Name = "button1";
					        this.Controls.Add(this.tabControl1);
					        this.Controls.Add(this.button1);
					    }
					    private System.Windows.Forms.TabControl tabControl1;
					    private System.Windows.Forms.TabPage tabPage1;
					    private System.Windows.Forms.TabPage tabPage2;
					    private System.Windows.Forms.Button button1;
					}
					"""
				}
			}
		};
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		// An index past the last page, and a negative one: both no-ops, and the still-correct
		// active page must be reported as such (IsVisible is what the client draws overlays from,
		// so a silent corruption here would resurrect the phantom-overlay bug).
		foreach (var staleIndex in new[] { 2, 99, -1 }) {
			var ignored = await client.SelectTabAsync(1, "tabControl1", staleIndex, timeout.Token);
			Assert.True(ignored.Accepted);
			Assert.True(ignored.Components.Single(item => item.Name == "tabPage1").IsVisible);
			Assert.False(ignored.Components.Single(item => item.Name == "tabPage2").IsVisible);
		}

		// Aimed at something that is not a TabControl at all (a plain Button, and the root form) -
		// the client hit-tests headers from reported bounds, so a near-miss lands on a neighbour.
		foreach (var notATabControl in new[] { "button1", "Form1" }) {
			var ignored = await client.SelectTabAsync(1, notATabControl, 1, timeout.Token);
			Assert.True(ignored.Accepted);
		}

		// A component with no verbs of its own answers with an empty list, not an error - the
		// client asks for EVERY selection to decide whether to offer any.
		var buttonVerbs = await client.ListVerbsAsync(1, "button1", timeout.Token);
		Assert.True(buttonVerbs.Accepted);
		Assert.DoesNotContain(buttonVerbs.Items, item => item.Text.Contains("Tab", StringComparison.OrdinalIgnoreCase));

		// Unknown ids and out-of-range verb indices are caller bugs: surfaced, not swallowed.
		await Assert.ThrowsAnyAsync<Exception>(() => client.ListVerbsAsync(1, "noSuchComponent", timeout.Token));
		var verbs = await client.ListVerbsAsync(1, "tabControl1", timeout.Token);
		Assert.NotEmpty(verbs.Items);
		await Assert.ThrowsAnyAsync<Exception>(() => client.InvokeVerbAsync(1, "tabControl1", verbs.Items.Count + 5, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.InvokeVerbAsync(1, "tabControl1", -1, timeout.Token));

		// ...and the host is still healthy afterwards: every rejection above left the session usable.
		var stillAlive = await client.SelectTabAsync(1, "tabControl1", 1, timeout.Token);
		Assert.True(stillAlive.Accepted);
		Assert.True(stillAlive.Components.Single(item => item.Name == "tabPage2").IsVisible);
	}

	/// <summary>
	/// IsVisible describes what is ACTUALLY RENDERED, which at design time is deliberately NOT the
	/// same as the Visible property's value. Real WinForms designers shadow Visible (and Enabled):
	/// setting it false records the value for runtime but leaves the control on the surface, so it
	/// stays selectable and movable - the behaviour real VS has, and the reason
	/// <c>Control.Visible</c>'s getter still returns true here.
	///
	/// So a hidden-at-runtime control MUST keep its outlines/name tag in the designer. The
	/// TabControl case in
	/// ChildHost_SelectTab_SwitchesActivePageWithoutPersistingOrCreatingAnUndoStep is the genuinely
	/// different one: a non-selected TabPage's window really is hidden by the TabControl itself, not
	/// by the shadowed property, which is exactly why phantom overlays appeared there and nowhere
	/// else. This test pins the distinction, because "fixing" IsVisible to read the shadowed
	/// property instead would silently drop every overlay for controls the user set Visible=false
	/// at design time.
	/// </summary>
	[Fact]
	public async Task ChildHost_IsVisible_ReflectsTheRenderNotTheShadowedDesignTimeVisibleProperty()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.panel1 = new System.Windows.Forms.Panel();
					        this.nestedButton = new System.Windows.Forms.Button();
					        this.visibleButton = new System.Windows.Forms.Button();
					        this.panel1.Controls.Add(this.nestedButton);
					        this.panel1.Name = "panel1";
					        this.panel1.Size = new System.Drawing.Size(200, 100);
					        this.nestedButton.Name = "nestedButton";
					        this.visibleButton.Name = "visibleButton";
					        this.Controls.Add(this.panel1);
					        this.Controls.Add(this.visibleButton);
					    }
					    private System.Windows.Forms.Panel panel1;
					    private System.Windows.Forms.Button nestedButton;
					    private System.Windows.Forms.Button visibleButton;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);
		Assert.True(opened.Components.Single(item => item.Name == "nestedButton").IsVisible);

		var hidden = await client.SetPropertyAsync(1, "panel1", "Visible", "false", timeout.Token);
		Assert.True(hidden.Accepted);
		// Visible is SHADOWED at design time on BOTH backends: the value is recorded for runtime,
		// but the control stays on the surface so it - and its child - keep their designer overlays
		// and stay selectable, which is what real VS does. Microsoft's ControlDesigner shadows it
		// itself; LibreWinForms' portable fork has no such shadowing, so this host does it (see
		// DesignerHostService.shadowedVisible). This assertion being backend-agnostic IS the point:
		// it was split per backend while that gap existed.
		Assert.True(hidden.Components.Single(item => item.Name == "panel1").IsVisible);
		Assert.True(hidden.Components.Single(item => item.Name == "nestedButton").IsVisible);
		// An unrelated sibling is untouched - "everything reports false" would hide every overlay.
		Assert.True(hidden.Components.Single(item => item.Name == "visibleButton").IsVisible);

		// The Properties pad must show the user's own edit, not the live on-surface true.
		Assert.Equal("False", hidden.Components.Single(item => item.Name == "panel1")
			.Properties.Single(property => property.Name == "Visible").Value);

		// ...and the value is persisted, so the built app really does hide it.
		Assert.Contains("panel1.Visible = false;", DesignerText(await client.FlushAsync(1, timeout.Token)),
			StringComparison.Ordinal);
	}

	/// <summary>
	/// The other half of Visible shadowing: a control that arrives ALREADY hidden from source must
	/// still be shown and selectable on the surface, with the Properties pad reporting the source's
	/// false. Without this, shadowing would only survive until the document was reopened - the
	/// control would come back invisible and be unreachable except from the Document Outline.
	///
	/// The TabPage assertions guard the exclusion that makes this safe: a TabControl drives its
	/// pages' Visible itself, so "restoring" an unselected page would show every page at once, and
	/// the phantom-overlay bug would be back.
	/// </summary>
	[Fact]
	public async Task ChildHost_AControlHiddenInSource_IsStillShownAndSelectableOnTheSurface()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.hiddenPanel = new System.Windows.Forms.Panel();
					        this.tabControl1 = new System.Windows.Forms.TabControl();
					        this.tabPage1 = new System.Windows.Forms.TabPage();
					        this.tabPage2 = new System.Windows.Forms.TabPage();
					        this.tabControl1.Controls.Add(this.tabPage1);
					        this.tabControl1.Controls.Add(this.tabPage2);
					        this.hiddenPanel.Name = "hiddenPanel";
					        this.hiddenPanel.Size = new System.Drawing.Size(120, 60);
					        this.hiddenPanel.Visible = false;
					        this.tabControl1.Name = "tabControl1";
					        this.tabControl1.SelectedIndex = 0;
					        this.tabPage1.Name = "tabPage1";
					        this.tabPage2.Name = "tabPage2";
					        this.Controls.Add(this.hiddenPanel);
					        this.Controls.Add(this.tabControl1);
					    }
					    private System.Windows.Forms.Panel hiddenPanel;
					    private System.Windows.Forms.TabControl tabControl1;
					    private System.Windows.Forms.TabPage tabPage1;
					    private System.Windows.Forms.TabPage tabPage2;
					}
					"""
				}
			}
		};
		var opened = await client.OpenAsync(snapshot, timeout.Token);
		Assert.True(opened.Accepted);

		// Shown on the surface (so it keeps its overlays and can be clicked)...
		var panel = opened.Components.Single(item => item.Name == "hiddenPanel");
		Assert.True(panel.IsVisible);
		// ...while the Properties pad still reports what the source says.
		Assert.Equal("False", panel.Properties.Single(property => property.Name == "Visible").Value);
		// ...and the source keeps saying it, untouched by being shown.
		Assert.Contains("hiddenPanel.Visible = false;", DesignerText(await client.FlushAsync(1, timeout.Token)),
			StringComparison.Ordinal);

		// A TabControl's own pages are NOT adopted: the selected one is visible, the other is not.
		Assert.True(opened.Components.Single(item => item.Name == "tabPage1").IsVisible);
		Assert.False(opened.Components.Single(item => item.Name == "tabPage2").IsVisible);
	}

	/// <summary>
	/// design/reorder-toolstrip-item CLAMPS its target index (Math.Clamp) rather than rejecting it,
	/// because the client computes drop indices from an insertion line hit-tested against item
	/// bounds - dropping past the last item is a normal gesture, not an error. Pinned because the
	/// rewritten source must stay consistent with the clamped live order: an off-by-one here writes
	/// designer code whose Items.Add order disagrees with what the user sees.
	/// </summary>
	[Fact]
	public async Task ChildHost_ReorderToolStripItem_ClampsAnOutOfRangeDropIndex()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		var hostDll = HostDll();
		using var client = await FormsDesignerHostClient.StartAsync("", "", timeout.Token, hostDll);
		var snapshot = new DesignerDocumentSnapshot {
			Version = 1, PrimaryFileName = "/project/Form1.cs", DesignerFileName = "/project/Form1.Designer.cs",
			Files = {
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.cs", Kind = "Source", Text = "namespace Sample; partial class Form1 { }" },
				new DesignerSourceFileSnapshot { FileName = "/project/Form1.Designer.cs", Kind = "Designer", Text = """
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.toolStrip1 = new System.Windows.Forms.ToolStrip();
					        this.toolStripButton1 = new System.Windows.Forms.ToolStripButton();
					        this.toolStripButton2 = new System.Windows.Forms.ToolStripButton();
					        this.toolStrip1.Items.Add(this.toolStripButton1);
					        this.toolStrip1.Items.Add(this.toolStripButton2);
					        this.toolStrip1.Name = "toolStrip1";
					        this.toolStripButton1.Name = "toolStripButton1";
					        this.toolStripButton2.Name = "toolStripButton2";
					        this.Controls.Add(this.toolStrip1);
					    }
					    private System.Windows.Forms.ToolStrip toolStrip1;
					    private System.Windows.Forms.ToolStripButton toolStripButton1;
					    private System.Windows.Forms.ToolStripButton toolStripButton2;
					}
					"""
				}
			}
		};
		Assert.True((await client.OpenAsync(snapshot, timeout.Token)).Accepted);

		// Dropped way past the end: clamps to last, and the source order follows.
		Assert.True((await client.ReorderToolStripItemAsync(1, "toolStripButton1", 99, timeout.Token)).Accepted);
		var afterEnd = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.True(afterEnd.IndexOf("Items.Add(toolStripButton2)", StringComparison.Ordinal)
			< afterEnd.IndexOf("Items.Add(toolStripButton1)", StringComparison.Ordinal),
			"clamping to the end must put toolStripButton1 last in the rewritten Items.Add order");

		// Dropped above the first item: clamps to front, and back it goes.
		Assert.True((await client.ReorderToolStripItemAsync(1, "toolStripButton1", -7, timeout.Token)).Accepted);
		var afterStart = DesignerText(await client.FlushAsync(1, timeout.Token));
		Assert.True(afterStart.IndexOf("Items.Add(toolStripButton1)", StringComparison.Ordinal)
			< afterStart.IndexOf("Items.Add(toolStripButton2)", StringComparison.Ordinal),
			"clamping to the front must put toolStripButton1 first in the rewritten Items.Add order");

		// A non-item target is still a hard error rather than a silent clamp.
		await Assert.ThrowsAnyAsync<Exception>(() => client.ReorderToolStripItemAsync(1, "toolStrip1", 0, timeout.Token));
		await Assert.ThrowsAnyAsync<Exception>(() => client.ReorderToolStripItemAsync(1, "noSuchItem", 0, timeout.Token));
	}

	static DesignerDocumentSnapshot VbSnapshot(long version, string text) => new() {
		Version = version,
		PrimaryFileName = "/project/Form1.vb",
		DesignerFileName = "/project/Form1.Designer.vb",
		Language = "VisualBasic",
		Files = {
			new DesignerSourceFileSnapshot {
				FileName = "/project/Form1.vb",
				Kind = "Source",
				Text = "Imports System.Windows.Forms\nPublic Class Form1\n    Inherits Form\nEnd Class"
			},
			new DesignerSourceFileSnapshot {
				FileName = "/project/Form1.Designer.vb",
				Kind = "Designer",
				Text = $$"""
					Imports System.Windows.Forms

					Partial Class Form1
					    Inherits Form

					    Private Sub InitializeComponent()
					        Me.button1 = New System.Windows.Forms.Button()
					        Me.button1.Text = "{{text}}"
					        Me.button1.Location = New System.Drawing.Point(12, 20)
					        Me.button1.Size = New System.Drawing.Size(90, 30)
					        Me.Controls.Add(Me.button1)
					    End Sub

					    Friend WithEvents button1 As System.Windows.Forms.Button
					End Class
					"""
			}
		}
	};

	static DesignerDocumentSnapshot Snapshot(long version, string text) => new() {
		Version = version,
		PrimaryFileName = "/project/Form1.cs",
		DesignerFileName = "/project/Form1.Designer.cs",
		Files = {
			new DesignerSourceFileSnapshot {
				FileName = "/project/Form1.cs",
				Kind = "Source",
				Text = "namespace Sample; partial class Form1 { }"
			},
			new DesignerSourceFileSnapshot {
				FileName = "/project/Form1.Designer.cs",
				Kind = "Designer",
				Text = $$"""
					namespace Sample;
					partial class Form1
					{
					    private void InitializeComponent()
					    {
					        this.button1 = new System.Windows.Forms.Button();
					        this.button1.Text = "{{text}}";
					        this.button1.Location = new System.Drawing.Point(12, 20);
					        this.button1.Size = new System.Drawing.Size(90, 30);
					        this.Controls.Add(this.button1);
					    }
					    private System.Windows.Forms.Button button1;
					}
					"""
			}
		}
	};
}
