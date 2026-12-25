using System.Windows.Threading;

namespace OpenDevelop.Launchers.Browser;

/// <summary>
/// Waits for a task in a call that has to return its result. The page's one thread cannot block, but a nested dispatcher frame waits
/// while the page goes on, as Window.ShowDialog does.
/// </summary>
public static class PageWait
{
	/// <returns>Whether the task ended within that time; -1 waits without limit, 0 only asks.</returns>
	public static bool Until(Task task, int millisecondsTimeout = -1)
	{
		if (task.IsCompleted || millisecondsTimeout == 0)
			return task.IsCompleted;
		if (Dispatcher.FromThread(Thread.CurrentThread) == null)
			return Task.WaitAny([task], millisecondsTimeout) == 0; // Not the page's thread, on a system that has more.
		var frame = new DispatcherFrame();
		Task ends = millisecondsTimeout < 0 ? task : Task.WhenAny(task, Task.Delay(millisecondsTimeout));
		ends.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
		Dispatcher.PushFrame(frame);
		return task.IsCompleted;
	}
}
