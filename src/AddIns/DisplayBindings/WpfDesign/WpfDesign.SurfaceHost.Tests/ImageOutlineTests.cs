using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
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

	[Fact]
	public async Task AnImageBesideThePage_IsDrawn_AndAMissingOneDoesNoHarm()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var folder = Directory.CreateTempSubdirectory("od-image-").FullName;
		var page = Path.Combine(folder, "Pages", "Page.xaml");
		try {
			Directory.CreateDirectory(Path.Combine(folder, "Pages"));
			await File.WriteAllBytesAsync(Path.Combine(folder, "Pages", "a red one.png"), Convert.FromBase64String(Red), timeout.Token);
			await File.WriteAllBytesAsync(Path.Combine(folder, "blue.png"), Convert.FromBase64String(Blue), timeout.Token);
			const string text = """
				<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="100" Background="White">
				  <Image Source="a red one.png" Stretch="Fill" Width="40" Height="40" />
				  <Image Source="/blue.png" Stretch="Fill" Canvas.Left="50" Width="40" Height="40" />
				  <Image Stretch="Fill" Canvas.Left="100" Width="40" Height="40"><Image.Source><BitmapImage UriSource="../blue.png" /></Image.Source></Image>
				  <Image Source="missing.png" Stretch="Fill" Canvas.Left="150" Width="40" Height="40" />
				</Canvas>
				""";
			var state = await client.OpenAsync(new DesignerDocumentSnapshot {
				Version = 1, PrimaryFileName = page, ProjectFileName = Path.Combine(folder, "App.csproj"), ProjectAssemblyPath = WpfSurfaceHostRpcTests.CustomControlFixtureDll(),
				Files = { new DesignerSourceFileSnapshot { FileName = page, Kind = "Source", Text = text } }
			}, timeout.Token);
			Assert.True(state.Accepted, state.Error);
			Assert.Equal(text, Assert.Single((await client.FlushAsync(1, timeout.Token)).Files).Text);
			if (state.Diagnostics.Any(item => item.Message.Contains("software fallback frame", StringComparison.Ordinal)))
				return; // no GPU
			var pixels = DesignerFrameCodec.DecodeDeflateBase64(state.Render!.Data);
			(int, int, int) At(int x) => (pixels[(20 * state.Render.Width + x) * 4], pixels[(20 * state.Render.Width + x) * 4 + 1], pixels[(20 * state.Render.Width + x) * 4 + 2]);
			Assert.Equal((0, 0, 255), At(20));
			Assert.Equal((255, 0, 0), At(70));
			Assert.Equal((255, 0, 0), At(120));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	// One red and one blue pixel.
	const string Red = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==";
	const string Blue = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYPj/HwADAgH/5ncLrgAAAABJRU5ErkJggg==";

	[Theory]
	[InlineData("""<Image Source="FILE" Stretch="Fill" Canvas.Left="20" Canvas.Top="20" Width="60" Height="60" />""")]
	[InlineData("""<Image Stretch="Fill" Canvas.Left="20" Canvas.Top="20" Width="60" Height="60"><Image.Source><BitmapImage UriSource="FILE" /></Image.Source></Image>""")]
	public async Task AnImageWithASource_IsDrawn_AndItsFileCanBeReplaced(string image)
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var file = Path.Combine(Path.GetTempPath(), "od-image-" + Guid.NewGuid().ToString("N") + ".png");
		await File.WriteAllBytesAsync(file, Convert.FromBase64String(Red), timeout.Token);
		DesignerDocumentSnapshot Page(long version) => WpfSurfaceHostRpcTests.Snapshot(version, $"""
			<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="200" Height="100" Background="White">
			  {image.Replace("FILE", new Uri(file).AbsoluteUri)}
			</Canvas>
			""");
		static (int, int, int) Middle(DesignerSessionState state)
		{
			Assert.True(state.Accepted, state.Error);
			var pixels = DesignerFrameCodec.DecodeDeflateBase64(state.Render!.Data);
			var at = (50 * state.Render.Width + 50) * 4;
			return (pixels[at], pixels[at + 1], pixels[at + 2]);
		}
		try {
			var opened = await client.OpenAsync(Page(1), timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			var drawn = !opened.Diagnostics.Any(item => item.Message.Contains("software fallback frame", StringComparison.Ordinal)); // no GPU
			if (drawn) Assert.Equal((0, 0, 255), Middle(opened));
			// While the page shows it; Windows refuses this for a file that is open.
			File.Delete(file);
			await File.WriteAllBytesAsync(file, Convert.FromBase64String(Blue), timeout.Token);
			var again = await client.UpdateAsync(Page(2), timeout.Token);
			if (drawn) Assert.Equal((255, 0, 0), Middle(again));
		} finally {
			File.Delete(file);
		}
	}
}
