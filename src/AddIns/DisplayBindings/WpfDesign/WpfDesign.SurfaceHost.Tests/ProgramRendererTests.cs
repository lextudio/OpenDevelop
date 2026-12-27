using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>The design host draws with the renderer that the running program uses: on Windows WPF's own, unless the project or the
/// environment asks for the managed one.</summary>
public sealed class ProgramRendererTests
{
	[Theory]
	[InlineData(null, null, false)]
	[InlineData("", null, false)]
	[InlineData("false", null, false)]
	[InlineData("True", null, true)]
	[InlineData("true", "0", false)]
	[InlineData("false", "1", true)]
	[InlineData("true", "yes", true)]
	public void TheVariable_WinsOverTheProject(string? project, string? variable, bool managed)
		=> Assert.Equal(managed, WpfSurfaceHostClient.UsesManagedRenderer(project, variable));

	[Fact]
	public async Task ProjectsThatDiffer_DoNotShareAHost()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var native = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token);
		using var managed = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token, managedRenderer: true);
		using var second = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token, managedRenderer: true);
		Assert.NotEqual(native.ProcessId, managed.ProcessId);
		Assert.Equal(managed.ProcessId, second.ProcessId);
	}

	[Fact]
	public async Task OnWindows_AFailureOfItsRenderer_IsSaid()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows() && !Path.GetFileName(WpfSurfaceHostRpcTests.HostDll()).StartsWith("Microsoft", StringComparison.Ordinal), "The OpenAvalon host on Windows has two renderers.");
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		WpfSurfaceHostClient client;
		Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_FAIL_NATIVE_RENDER", "1");
		try {
			client = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token, TimeSpan.FromSeconds(51));
		} finally {
			Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_FAIL_NATIVE_RENDER", null);
		}
		using (client) {
			var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
				<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100" Background="White" />
				"""), timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			Assert.True(opened.Render!.MayDifferFromProgram);
			Assert.NotEmpty(opened.Render.Data);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OnWindows_AGroupIsHalfTransparentAsOne_AndOnlyTheManagedRendererNeedsAGpu(bool managedRenderer)
	{
		Assert.SkipUnless(OperatingSystem.IsWindows() && !Path.GetFileName(WpfSurfaceHostRpcTests.HostDll()).StartsWith("Microsoft", StringComparison.Ordinal), "The OpenAvalon host on Windows has two renderers.");
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		using var client = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), timeout.Token, TimeSpan.FromSeconds(50), managedRenderer);
		var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
		WpfSurfaceHostClient.OutputLineSink = output.Enqueue;
		try {
			var opened = await client.OpenAsync(WpfSurfaceHostRpcTests.Snapshot(1, """
				<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100" Background="White">
				  <Grid Opacity="0.5"><Rectangle Fill="Red" /><Rectangle Fill="Blue" /></Grid>
				</Grid>
				"""), timeout.Token);
			Assert.True(opened.Accepted, opened.Error);
			Assert.False(opened.Render!.MayDifferFromProgram);
			TestContext.Current.TestOutputHelper?.WriteLine($"managed={managedRenderer}: {opened.Render.RenderMs:0} ms");
			Assert.Equal(managedRenderer, string.Join("\n", output).Contains("GPU composition starting", StringComparison.Ordinal));
			if (managedRenderer) return;
			// The blue rectangle covers the red one before the group becomes transparent: no red is left.
			var pixels = DesignerFrameCodec.DecodeDeflateBase64(opened.Render.Data);
			var at = (50 * opened.Render.Width + 50) * 4;
			Assert.Equal(255, pixels[at]);
			Assert.InRange(pixels[at + 2], 126, 129);
			Assert.Equal(pixels[at + 1], pixels[at + 2]);

			// A page that is black is drawn, too.
			var black = await client.UpdateAsync(WpfSurfaceHostRpcTests.Snapshot(2, """
				<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="100" Height="100" Background="Black" />
				"""), timeout.Token);
			Assert.False(black.Render!.MayDifferFromProgram);
		} finally {
			WpfSurfaceHostClient.OutputLineSink = null;
		}
	}
}
