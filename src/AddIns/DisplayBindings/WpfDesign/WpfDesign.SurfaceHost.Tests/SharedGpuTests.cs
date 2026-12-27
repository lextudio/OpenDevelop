using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace WpfDesign.SurfaceHost.Tests;

/// <summary>All pages of the OpenAvalon host are drawn with one GPU device: a page that closes, is slow, or finds the device lost must
/// not take the others along. The tests end early where there is no GPU, and with the Microsoft host. On Windows only the managed renderer
/// uses the GPU this way.</summary>
public sealed class SharedGpuTests
{
	/// <summary>A host process of its own, with its output. The pool of the clients has one host for each time limit.</summary>
	sealed class Host : IDisposable
	{
		static int hosts;
		readonly TimeSpan limit = TimeSpan.FromSeconds(60 + Interlocked.Increment(ref hosts));
		readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(150));
		readonly List<WpfSurfaceHostClient> pages = new();
		public ConcurrentQueue<string> Output { get; } = new();
		public CancellationToken Token => timeout.Token;

		public Host() => WpfSurfaceHostClient.OutputLineSink = Output.Enqueue;

		public async Task<WpfSurfaceHostClient> PageAsync()
		{
			var page = await WpfSurfaceHostClient.AcquireSharedAsync(WpfSurfaceHostRpcTests.HostDll(), Token, limit, managedRenderer: true);
			pages.Add(page);
			return page;
		}

		public int NewDevices => Output.Count(line => line.Contains("was lost; making a new one", StringComparison.Ordinal));

		public void Dispose()
		{
			foreach (var page in pages) page.Dispose();
			WpfSurfaceHostClient.OutputLineSink = null;
			timeout.Dispose();
		}
	}

	static DesignerDocumentSnapshot Page(long version, string color) => WpfSurfaceHostRpcTests.Snapshot(version, $"""
		<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="300" Height="200" Background="{color}">
		  <StackPanel Margin="60,40,20,20">
		    <TextBlock Text="Shared device" FontSize="20" />
		    <Button Content="Button" /><CheckBox Content="Check" /><TextBox Text="text" />
		    <Border CornerRadius="6" Height="30"><Border.Background><LinearGradientBrush><GradientStop Color="Red" /><GradientStop Color="Blue" Offset="1" /></LinearGradientBrush></Border.Background></Border>
		  </StackPanel>
		</Grid>
		""");

	/// <summary>The color of the page itself, and whether something is drawn on it that the replacement frame has not.</summary>
	static void AssertDrawn(DesignerSessionState state, byte blue, byte green, byte red)
	{
		Assert.True(state.Accepted, state.Error);
		Assert.False(state.Render!.IsTemporary);
		Assert.DoesNotContain(state.Diagnostics, item => item.Message.Contains("software fallback frame", StringComparison.Ordinal));
		var pixels = DesignerFrameCodec.DecodeDeflateBase64(state.Render.Data);
		var at = (10 * state.Render.Width + 10) * 4;
		Assert.Equal((blue, green, red), (pixels[at], pixels[at + 1], pixels[at + 2]));
		var colors = new HashSet<int>();
		for (var i = 0; i < pixels.Length; i += 4) colors.Add(BitConverter.ToInt32(pixels, i));
		Assert.True(colors.Count > 50, colors.Count + " colors");
	}

	static bool HasGpu(DesignerSessionState state) => !OperatingSystem.IsWindows()
		? !state.Diagnostics.Any(item => item.Message.Contains("software fallback frame", StringComparison.Ordinal))
		: !WpfSurfaceHostRpcTests.HostDll().Contains("Microsoft", StringComparison.Ordinal)
			&& !state.Diagnostics.Any(item => item.Message.Contains("software fallback frame", StringComparison.Ordinal));

	[Fact]
	public async Task LaterPages_AreQuick_AndDrawAfterAnotherClosed()
	{
		using var host = new Host();
		var first = await host.PageAsync();
		var opened = await first.OpenAsync(Page(1, "#FF102030"), host.Token);
		if (!HasGpu(opened)) return;
		AssertDrawn(opened, 0x30, 0x20, 0x10);
		var second = await host.PageAsync();
		Assert.Equal(first.ProcessId, second.ProcessId);
		var other = await second.OpenAsync(Page(1, "#FF405060"), host.Token);
		AssertDrawn(other, 0x60, 0x50, 0x40);
		TestContext.Current.TestOutputHelper?.WriteLine($"first page {opened.Render!.RenderMs:0} ms, second page {other.Render!.RenderMs:0} ms");

		first.Dispose();
		var changed = await second.UpdateAsync(Page(2, "#FF708090"), host.Token);
		AssertDrawn(changed, 0x90, 0x80, 0x70);
	}

	[Fact]
	public async Task APageThatIsClosedDuringItsReadback_DoesNotHoldUpAnother()
	{
		Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_READBACK_DELAY_MS", "20000");
		using var host = new Host();
		WpfSurfaceHostClient first;
		try {
			first = await host.PageAsync();
		} finally {
			Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_READBACK_DELAY_MS", null);
		}
		var second = await host.PageAsync();
		if (!(await first.OpenAsync(Page(1, "#FF102030"), host.Token)).Render!.IsTemporary) return;
		first.Dispose();
		var watch = Stopwatch.StartNew();
		var opened = await second.OpenAsync(Page(1, "#FF405060"), host.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.True(opened.Render!.IsTemporary);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), watch.Elapsed.ToString());

		DesignerSessionState answer;
		do {
			await Task.Delay(500, host.Token);
			answer = await second.SelectAsync(1, null, host.Token);
			// On a slow GPU the first real frame can be late once more; the IDE then asks again, too.
		} while (answer.Render is not { IsTemporary: false });
		AssertDrawn(answer, 0x60, 0x50, 0x40);
		Assert.DoesNotContain(host.Output, line => line.Contains("was not disposed", StringComparison.Ordinal));
	}

	static async Task<Host> LosingAsync(string draws, List<WpfSurfaceHostClient> pages)
	{
		Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_LOSE_GPU_AT", draws);
		try {
			var host = new Host();
			pages.Add(await host.PageAsync());
			pages.Add(await host.PageAsync());
			return host;
		} finally {
			Environment.SetEnvironmentVariable("OPENDEVELOP_WPF_LOSE_GPU_AT", null);
		}
	}

	[Fact]
	public async Task ALostDevice_IsReplacedOnceForAllPages()
	{
		var pages = new List<WpfSurfaceHostClient>();
		using var host = await LosingAsync("3", pages);
		var opened = await pages[0].OpenAsync(Page(1, "#FF102030"), host.Token);
		if (!HasGpu(opened)) return;
		AssertDrawn(await pages[1].OpenAsync(Page(1, "#FF405060"), host.Token), 0x60, 0x50, 0x40);
		AssertDrawn(await pages[0].UpdateAsync(Page(2, "#FF112233"), host.Token), 0x33, 0x22, 0x11);
		AssertDrawn(await pages[1].UpdateAsync(Page(2, "#FF445566"), host.Token), 0x66, 0x55, 0x44);
		Assert.Equal(1, host.NewDevices);
	}

	[Fact]
	public async Task ANewDeviceThatIsLostAtOnce_IsNotReplacedAgain()
	{
		var pages = new List<WpfSurfaceHostClient>();
		using var host = await LosingAsync("2,3", pages);
		if (!HasGpu(await pages[0].OpenAsync(Page(1, "#FF102030"), host.Token))) return;
		for (var version = 2; version < 5; version++) {
			var state = await pages[0].UpdateAsync(Page(version, "#FF112233"), host.Token);
			Assert.True(state.Accepted, state.Error);
			Assert.Contains(state.Diagnostics, item => item.Message.Contains("software fallback frame", StringComparison.Ordinal));
		}
		Assert.Contains((await pages[1].OpenAsync(Page(1, "#FF405060"), host.Token)).Diagnostics,
			item => item.Message.Contains("software fallback frame", StringComparison.Ordinal));
		Assert.Equal(1, host.NewDevices);
	}

	[Fact]
	public async Task PagesThatWereClosed_LeaveNoMemoryBehind()
	{
		using var host = new Host();
		var stays = await host.PageAsync();
		if (!HasGpu(await stays.OpenAsync(Page(1, "#FF102030"), host.Token))) return;
		async Task<long> CyclesAsync(int count)
		{
			for (var i = 0; i < count; i++) {
				using var page = await host.PageAsync();
				AssertDrawn(await page.OpenAsync(Page(1, "#FF405060"), host.Token), 0x60, 0x50, 0x40);
			}
			using var process = Process.GetProcessById(stays.ProcessId);
			return process.WorkingSet64 / (1024 * 1024);
		}
		var before = await CyclesAsync(15);
		var after = await CyclesAsync(30);
		TestContext.Current.TestOutputHelper?.WriteLine($"{before} MB after 15 pages, {after} MB after 45");
		// A device for each page takes far more than this for 30 pages.
		Assert.True(after - before < 150, $"{before} MB, then {after} MB");
	}
}
