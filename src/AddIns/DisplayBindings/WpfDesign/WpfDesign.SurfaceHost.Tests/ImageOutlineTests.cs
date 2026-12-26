using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>The outline that the designer draws around an Image without a source goes by what the host says about the Image.</summary>
public sealed class ImageOutlineTests
{
	[Fact]
	public async Task AnImageWithoutASource_HasItsPlaceAndSaysSo()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
			<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
			  <Image Canvas.Left="10" Canvas.Top="20" Width="40" Height="30" />
			  <Image Canvas.Left="100" Width="40" Height="30"><Image.Source><DrawingImage /></Image.Source></Image>
			  <Grid Canvas.Left="200" Width="60" Height="50"><Image Margin="5" /></Grid>
			  <Grid Canvas.Left="300" Width="60" Height="50"><Image Width="20" Height="10" HorizontalAlignment="Right" VerticalAlignment="Top" /></Grid>
			</Canvas>
			"""), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var nodes = opened.Tree!.Children;
		Assert.Equal([true, false], nodes.Take(2).Select(node => node.Properties.Single(item => item.Name == "Source").IsNull));
		var image = nodes[0];
		Assert.Equal((10d, 20d, 40d, 30d), (image.X, image.Y, image.Width, image.Height));
		image = nodes[2].Children.Single();
		Assert.Equal((205d, 5d, 50d, 40d), (image.X, image.Y, image.Width, image.Height));
		image = nodes[3].Children.Single();
		Assert.Equal((340d, 0d, 20d, 10d), (image.X, image.Y, image.Width, image.Height));

		// Moved, it goes where it was dragged to and keeps its size.
		var moved = await client.SetBoundsAsync(1, nodes[0].Id, 50, 60, 40, 30, timeout.Token);
		Assert.True(moved.Accepted, moved.Error);
		image = moved.Tree!.Children[0];
		Assert.Equal((50d, 60d, 40d, 30d), (image.X, image.Y, image.Width, image.Height));
		Assert.Contains("""<Image Canvas.Left="50" Canvas.Top="60" Width="40" Height="30" />""", (await client.FlushAsync(moved.Version, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
	}
}
