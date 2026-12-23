using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class CustomThreadPoolTaskSchedulerTests
{
	[Fact]
	public async Task Tasks_RunOnTheirOwnThreads_AndNoMoreThanTheLimitAtOnce()
	{
		using var scheduler = new CustomThreadPoolTaskScheduler(2);
		var running = 0;
		var most = 0;
		var pooled = new ConcurrentBag<bool>();
		using var two = new CountdownEvent(2);
		var tasks = Enumerable.Range(0, 8).Select(i => Task.Factory.StartNew(() => {
			var now = Interlocked.Increment(ref running);
			lock (pooled)
				most = int.Max(most, now);
			pooled.Add(Thread.CurrentThread.IsThreadPoolThread);
			if (i < 2) {
				// Both of the first two have to run at the same time to get past this.
				two.Signal();
				Assert.True(two.Wait(10_000));
			}
			Interlocked.Decrement(ref running);
		}, CancellationToken.None, TaskCreationOptions.None, scheduler)).ToArray();

		await Task.WhenAll(tasks).WaitAsync(TestContext.Current.CancellationToken);

		Assert.Equal(2, most);
		Assert.Equal(8, pooled.Count);
		Assert.DoesNotContain(true, pooled);
	}

	[Fact]
	public async Task ATaskAddedAfterTheThreadsEnded_StillRuns()
	{
		using var scheduler = new CustomThreadPoolTaskScheduler(1);
		for (var i = 0; i < 50; i++)
			await Task.Factory.StartNew(() => { }, CancellationToken.None, TaskCreationOptions.None, scheduler).WaitAsync(TestContext.Current.CancellationToken);
	}
}
