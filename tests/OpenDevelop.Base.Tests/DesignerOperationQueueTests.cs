using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Designer.Shell;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class DesignerOperationQueueTests
{
	[Fact]
	public async Task OperationsRunInOrder_AndAFailureDoesNotStopTheNext()
	{
		var queue = new DesignerOperationQueue();
		var log = new List<string>();
		var answer = new TaskCompletionSource<int>();
		var first = queue.Run(async () => { log.Add("first"); return await answer.Task; }, isEdit: true);
		var second = queue.Run(() => { log.Add("second"); return Task.FromResult(2); });
		Assert.Equal(new[] { "first" }, log);
		Assert.Equal(2, queue.Pending);
		Assert.Equal(1, queue.PendingEdits);
		answer.SetException(new InvalidOperationException("refused"));
		Assert.Equal("refused", (await Assert.ThrowsAsync<InvalidOperationException>(() => first)).Message);
		Assert.Equal(2, await second);
		Assert.Equal(new[] { "first", "second" }, log);
		Assert.Equal(0, queue.Pending);
		Assert.Equal(0, queue.PendingEdits);
	}

	[Fact]
	public void AnOperationStartsAtOnceWhenNothingRuns()
	{
		var started = false;
		_ = new DesignerOperationQueue().Run(() => { started = true; return Task.FromResult(0); });
		Assert.True(started);
	}

	[Fact]
	public async Task AnOperationAskedForInsideAnotherWaitsForItsEnd()
	{
		var queue = new DesignerOperationQueue();
		var log = new List<string>();
		await queue.Run(async () => {
			_ = queue.Run(() => { log.Add("inner"); return Task.FromResult(0); });
			await Task.Yield();
			log.Add("outer ends");
			return 0;
		});
		await queue.WhenIdle();
		Assert.Equal(new[] { "outer ends", "inner" }, log);
	}

	[Fact]
	public async Task BecameIdleIsRaisedOnceAfterTheLastOperation()
	{
		var queue = new DesignerOperationQueue();
		var idle = 0;
		queue.BecameIdle += (_, _) => idle++;
		var answer = new TaskCompletionSource<int>();
		_ = queue.Run(() => answer.Task);
		var last = queue.Run(() => Task.FromResult(0));
		Assert.Equal(0, idle);
		answer.SetResult(0);
		await queue.WhenIdle();
		await last; // It ends after the event. Without a view's own thread, WhenIdle can return between the two.
		Assert.Equal(1, idle);
	}
}
