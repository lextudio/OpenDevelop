using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.WpfDesign.SurfaceHost;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A slow first picture of the WPF designer must not leave it with the replacement picture for good.</summary>
public class FrameReadbackTests
{
	static readonly TimeSpan Long = TimeSpan.FromSeconds(30);
	static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50);

	[Fact]
	public async Task LateReadback_IsWaitedFor_AndLaterFramesAreRead()
	{
		var readback = new FrameReadback(Short, Long);
		using var gate = new ManualResetEventSlim();
		Assert.Null(readback.Read(() => { gate.Wait(TestContext.Current.CancellationToken); return new byte[] { 1 }; }));
		Assert.True(readback.IsPending);

		gate.Set();
		for (var i = 0; i < 200 && readback.IsPending; i++)
			await Task.Delay(25, TestContext.Current.CancellationToken);
		Assert.False(readback.IsPending);
		Assert.Equal(new byte[] { 2 }, readback.Read(() => new byte[] { 2 }));
	}

	[Fact]
	public void OnlyTheFirstReadback_HasTheLongLimit()
	{
		var readback = new FrameReadback(Long, Short);
		Assert.NotNull(readback.Read(() => { Thread.Sleep(300); return new byte[1]; }));
		using var gate = new ManualResetEventSlim();
		Assert.Null(readback.Read(() => { gate.Wait(TestContext.Current.CancellationToken); return new byte[1]; }));
		gate.Set();
	}

	[Fact]
	public async Task LateReadback_ThatFails_IsNotTriedAgain()
	{
		var readback = new FrameReadback(Short, Long);
		using var gate = new ManualResetEventSlim();
		Assert.Null(readback.Read(() => { gate.Wait(TestContext.Current.CancellationToken); throw new InvalidOperationException(); }));
		Assert.False(readback.HasFailed);
		gate.Set();
		for (var i = 0; i < 200 && readback.IsPending; i++)
			await Task.Delay(25, TestContext.Current.CancellationToken);
		Assert.True(readback.HasFailed);
	}

	[Fact]
	public void ErrorOfTheReadback_IsThrown_AndNothingStaysPending()
	{
		var readback = new FrameReadback(Long, Long);
		Assert.Throws<InvalidOperationException>(() => readback.Read(() => throw new InvalidOperationException()));
		Assert.False(readback.IsPending);
	}
}
