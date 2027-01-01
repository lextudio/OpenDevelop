using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A build starts only when the restore in the background has ended: both write the same files in obj.</summary>
public sealed class RestoreBeforeBuildTests
{
	static readonly TimeSpan Long = TimeSpan.FromMinutes(1);
	static readonly TimeSpan Short = TimeSpan.FromMilliseconds(20);

	readonly TaskCompletionSource restore = new(TaskCreationOptions.RunContinuationsAsynchronously);
	int stopped;

	Task Wait(TimeSpan limit, Action stop, CancellationToken cancellationToken = default)
		=> RestoreBeforeBuild.WaitAsync(token => restore.Task.WaitAsync(token), () => { stopped++; stop(); }, limit, Short, cancellationToken);

	[Fact]
	public void NoRestore_BuildsAtOnce()
	{
		restore.SetResult();
		Assert.True(Wait(Long, () => { }).IsCompletedSuccessfully);
	}

	[Fact]
	public async Task ARunningRestoreIsWaitedFor()
	{
		var wait = Wait(Long, () => { });
		Assert.False(wait.IsCompleted);
		restore.SetResult();
		await wait;
		Assert.Equal(0, stopped);
	}

	[Fact]
	public async Task AFailedRestoreLetsTheBuildStart()
	{
		var wait = Wait(Long, () => { });
		restore.SetException(new InvalidOperationException("No network."));
		await wait;
		Assert.Equal(0, stopped);
	}

	[Fact]
	public async Task ARestoreThatHangsIsStopped_AndTheBuildWaitsForItsEnd()
	{
		await Wait(Short, () => restore.SetResult());
		Assert.Equal(1, stopped);
	}

	[Fact]
	public async Task ARestoreThatDoesNotStopHoldsUpNoBuild()
	{
		await Wait(Short, () => { });
		Assert.Equal(1, stopped);
		Assert.False(restore.Task.IsCompleted);
	}

	[Fact]
	public async Task CancellingTheBuildEndsTheWait_AndLeavesTheRestoreAlone()
	{
		using var build = new CancellationTokenSource();
		var wait = Wait(Long, () => { }, build.Token);
		build.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
		Assert.Equal(0, stopped);
		Assert.False(restore.Task.IsCompleted);
	}
}
