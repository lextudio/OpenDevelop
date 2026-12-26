using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>The tree has the places and sizes of the elements as they are drawn on the page, also in a scaled container: the canvas finds
/// the element under the pointer with them and draws the selection. Edits come back in the same units.</summary>
public sealed class DrawnSizeTests
{
	const string Page = """
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="600" Height="500">
		  <Canvas x:Name="panel" Width="200" Height="130" HorizontalAlignment="Left" VerticalAlignment="Top">
		    <Canvas.LayoutTransform><ScaleTransform ScaleX="2" ScaleY="2" /></Canvas.LayoutTransform>
		    <Button x:Name="inner" Canvas.Left="100" Canvas.Top="50" Width="33.3" Height="20" />
		  </Canvas>
		  <Grid x:Name="cells" Width="100" Height="50" HorizontalAlignment="Left" VerticalAlignment="Bottom">
		    <Grid.LayoutTransform><ScaleTransform ScaleX="2" ScaleY="2" /></Grid.LayoutTransform>
		    <Grid.ColumnDefinitions><ColumnDefinition Width="30" /><ColumnDefinition Width="70" /></Grid.ColumnDefinitions>
		  </Grid>
		  <Button x:Name="rotated" Width="60" Height="20"><Button.RenderTransform><RotateTransform Angle="30" /></Button.RenderTransform></Button>
		</Grid>
		""";

	static DesignerElementNode Node(DesignerSessionState state, string name) => All(state.Tree!).Single(node => node.Name == name);

	static IEnumerable<DesignerElementNode> All(DesignerElementNode node) => node.Children.SelectMany(All).Prepend(node);

	static async Task<string> Text(WpfSurfaceHostClient client, CancellationToken token)
		=> Assert.Single((await client.FlushAsync(1, token)).Files).Text;

	[Fact]
	public async Task AScaledContainer_IsFoundWhereItIsDrawn_AndResizedInItsOwnUnits()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page), timeout.Token);
		Assert.True(state.Accepted, state.Error);
		var (panel, inner, rotated) = (Node(state, "panel"), Node(state, "inner"), Node(state, "rotated"));
		Assert.Equal((0d, 0d, 400d, 260d), (panel.X, panel.Y, panel.Width, panel.Height));
		Assert.Equal((200d, 100d, 40d), (inner.X, inner.Y, inner.Height));
		Assert.Equal(66.6, inner.Width, 3);
		Assert.Equal((60d, 20d), (rotated.Width, rotated.Height));

		// A move keeps the size exactly; a drag of the right edge by 20 pixels of the page makes it 10 wider.
		state = await client.SetBoundsAsync(1, inner.Id, inner.X + 10, inner.Y, inner.Width, inner.Height, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Contains("Canvas.Left=\"105\" Canvas.Top=\"50\" Width=\"33.3\" Height=\"20\"", await Text(client, timeout.Token), StringComparison.Ordinal);
		inner = Node(state, "inner");
		state = await client.SetBoundsAsync(1, inner.Id, inner.X, inner.Y, inner.Width + 20, inner.Height, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Contains("Canvas.Left=\"105\" Canvas.Top=\"50\" Width=\"43.3\" Height=\"20\"", await Text(client, timeout.Token), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheColumnsOfAScaledGrid_AreWhereTheyAreDrawn()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var state = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, Page), timeout.Token);
		var cells = Node(state, "cells");
		var second = cells.GridTracks!.ColumnTracks[1];
		Assert.Equal((60d, 140d, (double?)70), (second.Offset, second.Size, second.OwnSize));
		Assert.Equal(60, (await client.QueryGridGuidesAsync(1, cells.Id, timeout.Token)).ColumnTracks[1].Offset);

		// The divider is dragged to 80 on the page.
		state = await client.SetGridTrackSizeAsync(1, cells.Id, false, 0, 80, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Contains("<ColumnDefinition Width=\"40\"", await Text(client, timeout.Token), StringComparison.Ordinal);
		// And the second column is split in its middle, at 80 + 60.
		state = await client.SplitGridTrackAsync(1, cells.Id, false, 140, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.Equal(3, Node(state, "cells").GridTracks!.ColumnTracks.Count);
		Assert.Equal(140, Node(state, "cells").GridTracks!.ColumnTracks[2].Offset, 3);
	}
}
