using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AspNetCore.AddIn;
using Xunit;

namespace AspNetCore.Tests;

public sealed class BrowserDebugLifecycleTests
{
	sealed class Session : IAsyncDisposable
	{
		public int DisposeCount;
		public ValueTask DisposeAsync() { DisposeCount++; return ValueTask.CompletedTask; }
	}

	[Fact]
	public async Task StopDuringStartDisposesLateSession()
	{
		var lifecycle = new BrowserDebugLifecycle();
		var completion = new TaskCompletionSource<IAsyncDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
		var session = new Session();
		var start = lifecycle.StartAsync(_ => completion.Task);
		await lifecycle.StopAsync();
		completion.SetResult(session);
		await start;
		Assert.Equal(1, session.DisposeCount);
		await lifecycle.StopAsync();
		Assert.Equal(1, session.DisposeCount);
	}

	[Fact]
	public async Task LaterStartSupersedesPendingSession()
	{
		var lifecycle = new BrowserDebugLifecycle();
		var completion = new TaskCompletionSource<IAsyncDisposable>(TaskCreationOptions.RunContinuationsAsynchronously);
		var oldSession = new Session();
		var newSession = new Session();
		var first = lifecycle.StartAsync(_ => completion.Task);
		await lifecycle.StartAsync(_ => Task.FromResult<IAsyncDisposable>(newSession));
		completion.SetResult(oldSession);
		await first;
		Assert.Equal(1, oldSession.DisposeCount);
		Assert.Equal(0, newSession.DisposeCount);
		await lifecycle.StopAsync();
		Assert.Equal(1, newSession.DisposeCount);
	}

	[Fact]
	public async Task StopCancelsTheTokenGivenToAPendingStart()
	{
		var lifecycle = new BrowserDebugLifecycle();
		var tokenSeen = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
		var start = lifecycle.StartAsync(async token => {
			tokenSeen.SetResult(token);
			await Task.Delay(Timeout.Infinite, token);
			return new Session();
		});
		var token = await tokenSeen.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await lifecycle.StopAsync();
		Assert.True(token.IsCancellationRequested);
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
	}

	[Fact]
	public async Task FailedStartLeavesTheLifecycleUsable()
	{
		var lifecycle = new BrowserDebugLifecycle();
		await Assert.ThrowsAsync<InvalidOperationException>(() => lifecycle.StartAsync(_ => throw new InvalidOperationException("no browser")));
		var session = new Session();
		await lifecycle.StartAsync(_ => Task.FromResult<IAsyncDisposable>(session));
		await lifecycle.StopAsync();
		Assert.Equal(1, session.DisposeCount);
	}

	[Fact]
	public async Task StartDisposesTheSessionItReplaces()
	{
		var lifecycle = new BrowserDebugLifecycle();
		var first = new Session();
		var second = new Session();
		await lifecycle.StartAsync(_ => Task.FromResult<IAsyncDisposable>(first));
		await lifecycle.StartAsync(_ => Task.FromResult<IAsyncDisposable>(second));
		Assert.Equal(1, first.DisposeCount);
		Assert.Equal(0, second.DisposeCount);
		await lifecycle.StopAsync();
		Assert.Equal(1, second.DisposeCount);
	}

	[Fact]
	public async Task StopWithoutASessionDoesNothing()
	{
		await new BrowserDebugLifecycle().StopAsync();
	}
}
