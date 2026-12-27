using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

public sealed class GridTrackSnapshotTests
{
	[Fact]
	public async Task ChildHost_GridNodeCarriesTheSameMeasuredTracksAsTheGridGuidesRpc()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="120">
			  <Grid.RowDefinitions><RowDefinition Height="40"/><RowDefinition Height="*"/></Grid.RowDefinitions>
			  <Grid.ColumnDefinitions><ColumnDefinition Width="90"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
			  <TextBlock x:Name="label" Grid.Row="1" Grid.Column="1" Text="Tracks"/>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		Assert.NotNull(opened.Tree!.GridTracks);
		var tracks = opened.Tree.GridTracks!;
		var rpc = await client.QueryGridGuidesAsync(1, opened.Tree.Id, timeout.Token);
		Assert.True(rpc.Accepted, rpc.Error);
		Assert.Equal(rpc.RowTracks.Count, tracks.RowTracks.Count);
		Assert.Equal(rpc.ColumnTracks.Count, tracks.ColumnTracks.Count);
		Assert.Equal(rpc.RowTracks[0].Size, tracks.RowTracks[0].Size, 3);
		Assert.Equal(rpc.ColumnTracks[0].Size, tracks.ColumnTracks[0].Size, 3);
	}

	[Fact]
	public async Task ChildHost_SplitGridTrackInsertsADefinitionAndPreservesChildCells()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="120">
			  <Grid.RowDefinitions><RowDefinition Height="40"/><RowDefinition Height="*"/></Grid.RowDefinitions>
			  <TextBlock x:Name="label" Grid.Row="1" Text="Tracks"/>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var split = await client.SplitGridTrackAsync(1, opened.Tree!.Id, isRow: true, position: 20, timeout.Token);

		Assert.True(split.Accepted, split.Error);
		Assert.Equal(3, split.Tree!.GridTracks!.RowTracks.Count);
		var flushed = await client.FlushAsync(1, timeout.Token);
		Assert.Contains("Grid.Row=\"2\"", Assert.Single(flushed.Files).Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ASplitWritesShortShares_AndTheRowsCanBeTakenAway()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="150">
			  <Grid.RowDefinitions><RowDefinition Height="*"/></Grid.RowDefinitions>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);

		var split = await client.SplitGridTrackAsync(1, opened.Tree!.Id, isRow: true, position: 70, timeout.Token);
		Assert.True(split.Accepted, split.Error);
		var text = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Contains("Height=\"0.4667*\"", text, StringComparison.Ordinal);
		Assert.Contains("Height=\"0.5333*\"", text, StringComparison.Ordinal);

		// What a click on the mark of a set value does.
		var reset = await client.ResetPropertyAsync(1, opened.Tree.Id, "RowDefinitions", timeout.Token);
		Assert.True(reset.Accepted, reset.Error);
		Assert.DoesNotContain("RowDefinition ", Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_SplitGridTrackExtendsOnlyAChildWhichVisiblyCrossesTheNewDivider()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="120">
			  <Grid.RowDefinitions><RowDefinition Height="80"/><RowDefinition Height="40"/></Grid.RowDefinitions>
			  <TextBlock x:Name="spanning" Grid.Row="0" Grid.RowSpan="2" Height="100" VerticalAlignment="Top" Text="Tracks"/>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var split = await client.SplitGridTrackAsync(1, opened.Tree!.Id, isRow: true, position: 40, timeout.Token);

		Assert.True(split.Accepted, split.Error);
		var flushed = await client.FlushAsync(1, timeout.Token);
		Assert.Contains("Grid.RowSpan=\"3\"", Assert.Single(flushed.Files).Text, StringComparison.Ordinal);
	}

	static DesignerPropertyInfo Tracks(DesignerElementNode grid, string name) => grid.Properties.Single(property => property.Name == name);
	static DesignerCollectionItemEdit Track(int source, string text) => new() { SourceIndex = source, Text = text };

	[Fact]
	public async Task ChildHost_SetGridTracksKeepsDefinitionsAndMovesTheChildren()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="200">
			  <Grid.RowDefinitions><RowDefinition Height="40"/><RowDefinition/><RowDefinition Height="Auto" MinHeight="12"/></Grid.RowDefinitions>
			  <TextBlock x:Name="first" Text="1"/>
			  <TextBlock x:Name="middle" Grid.Row="1" Text="2"/>
			  <TextBlock x:Name="last" Grid.Row="2" Text="3"/>
			  <TextBlock x:Name="all" Grid.RowSpan="3" Text="4"/>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var id = opened.Tree!.Id;
		var rows = Tracks(opened.Tree, "RowDefinitions");
		Assert.Equal("GridTracks", rows.EditorKind);
		Assert.Equal(new[] { "40", "*", "Auto" }, rows.CollectionItems);
		Assert.Empty(Tracks(opened.Tree, "ColumnDefinitions").CollectionItems);

		// A row before the second one.
		var inserted = await client.SetGridTracksAsync(1, id, isRow: true, new[] { Track(0, "40"), Track(-1, "2*"), Track(1, "*"), Track(2, "Auto") }, timeout.Token);
		Assert.True(inserted.Accepted, inserted.Error);
		Assert.Equal("40, 2*, *, Auto", Tracks(inserted.Tree!, "RowDefinitions").Value);
		var text = await TextAsync();
		Assert.Contains("x:Name=\"middle\" Grid.Row=\"2\"", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"last\" Grid.Row=\"3\"", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"all\" Grid.RowSpan=\"4\"", text, StringComparison.Ordinal);
		Assert.Contains("Height=\"Auto\" MinHeight=\"12\"", text, StringComparison.Ordinal);
		// An unchanged default length is not written.
		Assert.Contains("<RowDefinition />", text.Replace("<RowDefinition/>", "<RowDefinition />"), StringComparison.Ordinal);

		// Without the first row and the one before the last: "middle" takes the place of its row, the last one.
		var deleted = await client.SetGridTracksAsync(1, id, isRow: true, new[] { Track(1, "3*"), Track(3, "Auto") }, timeout.Token);
		Assert.True(deleted.Accepted, deleted.Error);
		text = await TextAsync();
		Assert.Contains("Height=\"3*\"", text, StringComparison.Ordinal);
		Assert.Contains("MinHeight=\"12\"", text, StringComparison.Ordinal);
		Assert.DoesNotContain("Height=\"40\"", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"middle\" Grid.Row=\"1\"", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"last\" Grid.Row=\"1\"", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"all\" Grid.RowSpan=\"2\"", text, StringComparison.Ordinal);

		// The first columns of a Grid.
		var columns = await client.SetGridTracksAsync(1, id, isRow: false, new[] { Track(-1, "90"), Track(-1, "*") }, timeout.Token);
		Assert.True(columns.Accepted, columns.Error);
		Assert.Equal(new[] { "90", "*" }, Tracks(columns.Tree!, "ColumnDefinitions").CollectionItems);

		foreach (var wrong in new[] { new[] { Track(1, "*"), Track(0, "*") }, new[] { Track(2, "*") }, new[] { Track(0, "-5") }, new[] { Track(0, "wide") } })
			Assert.False((await client.SetGridTracksAsync(1, id, isRow: true, wrong, timeout.Token)).Accepted);
		Assert.Contains("Height=\"3*\"", await TextAsync(), StringComparison.Ordinal);

		async Task<string> TextAsync() => Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
	}

	[Theory]
	[InlineData("<Grid.RowDefinitions><RowDefinition Height=\"{Binding Size}\"/></Grid.RowDefinitions>", "")]
	[InlineData("", "RowDefinitions=\"40,*\"")]
	public async Task ChildHost_DoesNotOfferRowsItWouldLose(string element, string attribute)
	{
		var xaml = $"""
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="200" {attribute}>
			  {element}
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.DoesNotContain(opened.Tree!.Properties, property => property.Name == "RowDefinitions" && property.EditorKind == "GridTracks");
		Assert.False((await client.SetGridTracksAsync(1, opened.Tree.Id, isRow: true, new[] { Track(-1, "*") }, timeout.Token)).Accepted);
	}

	[Fact]
	public async Task ChildHost_SetGridTrackUnitReportsAndChangesTheAuthoredUnit()
	{
		const string xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Name="root" Width="240" Height="120">
			  <Grid.RowDefinitions><RowDefinition Height="40"/><RowDefinition Height="2*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
			  <TextBlock x:Name="label" Grid.Row="2" Height="24" Text="Tracks"/>
			</Grid>
			""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var rows = opened.Tree!.GridTracks!.RowTracks;
		Assert.Equal(new[] { "Pixel", "Star", "Auto" }, rows.Select(row => row.Unit));
		Assert.Equal(2, rows[1].Value, 3);

		// Fixed -> Star keeps the number; Auto -> Fixed takes the measured size, not Auto's 1.
		var star = await client.SetGridTrackUnitAsync(1, opened.Tree.Id, isRow: true, index: 0, "Star", timeout.Token);
		Assert.True(star.Accepted, star.Error);
		Assert.Equal("Star", star.Tree!.GridTracks!.RowTracks[0].Unit);
		var pixel = await client.SetGridTrackUnitAsync(1, opened.Tree.Id, isRow: true, index: 2, "Pixel", timeout.Token);
		Assert.True(pixel.Accepted, pixel.Error);
		var flushed = Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Contains("Height=\"40*\"", flushed, StringComparison.Ordinal);
		Assert.Contains("Height=\"24\"", flushed, StringComparison.Ordinal);
		Assert.DoesNotContain("Auto", flushed, StringComparison.Ordinal);

		// An unchanged unit, an unknown unit and a bad index are rejected without an edit.
		Assert.False((await client.SetGridTrackUnitAsync(1, opened.Tree.Id, isRow: true, index: 1, "Star", timeout.Token)).Accepted);
		Assert.False((await client.SetGridTrackUnitAsync(1, opened.Tree.Id, isRow: true, index: 1, "Fixed", timeout.Token)).Accepted);
		Assert.False((await client.SetGridTrackUnitAsync(1, opened.Tree.Id, isRow: false, index: 0, "Auto", timeout.Token)).Accepted);
	}
}
