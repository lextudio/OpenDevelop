// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>A page that is drawn for a zoom.</summary>
public class RenderScaleTests
{
	/// <summary>Whether the picture has more than the smaller one: not every square of pixels has one colour.</summary>
	static bool HasFinerPixels(DesignerRenderFrame frame, int scale)
	{
		var pixels = DesignerFrameCodec.DecodeBgra32(frame);
		int At(int x, int y) => BitConverter.ToInt32(pixels, (y * frame.Width + x) * 4);
		for (var y = 0; y < frame.Height; y++)
			for (var x = 0; x < frame.Width; x++)
				if (At(x, y) != At(x / scale * scale, y / scale * scale))
					return true;
		return false;
	}

	[Fact]
	public async Task AZoomedPage_IsDrawnWithMorePixels_AlsoAfterAnEdit()
	{
		const string xaml = """<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="800" Height="600" Background="White"><TextBlock Canvas.Left="20" Canvas.Top="20" FontSize="24" Text="Sharp text" /><Ellipse Canvas.Left="200" Canvas.Top="100" Width="150" Height="90" Fill="Red" /><Button Canvas.Left="20" Canvas.Top="100" Width="100" Height="30" Content="Button"><Button.Effect><DropShadowEffect /></Button.Effect></Button></Canvas>""";
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		using var client = await WpfSurfaceHostClient.StartAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		if (opened.Render!.IsTemporary || opened.Diagnostics.Any(diagnostic => diagnostic.Message.StartsWith("GPU rendering is unavailable", StringComparison.Ordinal)))
			Assert.Skip("No GPU draws here.");
		Assert.Equal((800, 600, 1d), (opened.Render.Width, opened.Render.Height, opened.Render.Dpi));

		foreach (var scale in new[] { 2, 4 }) {
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var drawn = await client.RenderAsync(opened.Version, scale, scale, timeout.Token);
			TestContext.Current.TestOutputHelper?.WriteLine($"first at {scale}: {clock.ElapsedMilliseconds} ms");
			Assert.True(drawn.Accepted, drawn.Error);
			Assert.Equal((800 * scale, 600 * scale, (double)scale), (drawn.Render!.Width, drawn.Render.Height, drawn.Render.Dpi));
			Assert.True(HasFinerPixels(drawn.Render, scale));
		}
		foreach (var scale in new[] { 1, 2, 4 }) {
			await client.RenderAsync(opened.Version, scale, scale, timeout.Token);
			var clock = System.Diagnostics.Stopwatch.StartNew();
			var drawn = await client.RenderAsync(opened.Version, scale, scale, timeout.Token);
			TestContext.Current.TestOutputHelper?.WriteLine($"again at {scale}: {clock.ElapsedMilliseconds} ms, {drawn.Render!.RenderMs:0} ms in the host, {drawn.Render.Data.Length / 1024} KB sent, {drawn.Render.Width * drawn.Render.Height * 4 / 1024 / 1024.0:0.0} MB");
			if (Environment.GetEnvironmentVariable("OD_SCALE_PICTURES") is { Length: > 0 } folder)
				File.WriteAllBytes(Path.Combine(folder, $"wpf-{scale}.bgra"), DesignerFrameCodec.DecodeBgra32(drawn.Render));
		}

		await client.RenderAsync(opened.Version, 2, 2, timeout.Token);
		var edited = await client.SetPropertyAsync(opened.Version, opened.Tree!.Children[2].Id, "Width", "120", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal((1600, 2d), (edited.Render!.Width, edited.Render.Dpi));
		// The places of the elements stay in units of the design.
		Assert.Equal(120, edited.Tree!.Children[2].Width);

		// Sharp for the screen only, with fast edits.
		var sharp = await client.RenderAsync(edited.Version, 2, 1, timeout.Token);
		Assert.Equal((1600, 2d), (sharp.Render!.Width, sharp.Render.Dpi));
		edited = await client.SetPropertyAsync(edited.Version, opened.Tree!.Children[2].Id, "Width", "130", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		Assert.Equal((800, 1d), (edited.Render!.Width, edited.Render.Dpi));
	}
}
