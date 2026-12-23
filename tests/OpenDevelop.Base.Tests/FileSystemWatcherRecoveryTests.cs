using System;
using System.IO;
using System.Threading;
using ICSharpCode.SharpDevelop;
using Xunit;

namespace OpenDevelop.Base.Tests;

[Collection(ProcessWideStateCollection.Name)]
public sealed class FileSystemWatcherRecoveryTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-watcher-recovery-" + Guid.NewGuid().ToString("N"));

	public FileSystemWatcherRecoveryTests() => Directory.CreateDirectory(directory);

	public void Dispose()
	{
		try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
	}

	static ErrorEventArgs Overflow() => new ErrorEventArgs(new InternalBufferOverflowException());

	[Fact]
	public void Restart_AfterAnOverflow_WatchesAgain()
	{
		using var watcher = FileWatchers.Create(directory);
		watcher.EnableRaisingEvents = true;
		using var created = new ManualResetEventSlim();
		watcher.Created += (_, _) => created.Set();

		Assert.True(FileSystemWatcherRecovery.Restart(watcher, Overflow(), "test"));

		Assert.True(watcher.EnableRaisingEvents);
		File.WriteAllText(Path.Combine(directory, "after-restart.txt"), "x");
		Assert.True(created.Wait(TimeSpan.FromSeconds(10)), "the restarted watcher did not report a new file");
	}

	[Fact]
	public void Restart_WhenTheDirectoryIsGone_LeavesItStoppedWithoutThrowing()
	{
		using var watcher = FileWatchers.Create(directory);
		watcher.EnableRaisingEvents = true;
		watcher.EnableRaisingEvents = false;
		Directory.Delete(directory, recursive: true);

		Assert.False(FileSystemWatcherRecovery.Restart(watcher, new ErrorEventArgs(new IOException("gone")), "test"));
		Assert.False(watcher.EnableRaisingEvents);
	}

	[Fact]
	public void Restart_ADisposedWatcher_ReturnsFalse()
	{
		var watcher = FileWatchers.Create(directory);
		watcher.Dispose();

		Assert.False(FileSystemWatcherRecovery.Restart(watcher, Overflow(), "test"));
		Assert.False(FileSystemWatcherRecovery.Restart(null, Overflow(), "test"));
	}
}
