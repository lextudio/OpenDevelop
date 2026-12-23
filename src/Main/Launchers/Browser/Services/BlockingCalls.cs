using System.Runtime.CompilerServices;

namespace OpenDevelop.Launchers.Browser.BlockingCalls;

// The Patcher sends calls of the IDE that block their thread to these methods, which wait with PageWait. It finds them by name and
// parameters: an instance method's object comes first. Each ends with the original call, for its result and its exceptions.

public static class TaskWait
{
	public static void Wait(Task task)
	{
		PageWait.Until(task);
		task.Wait();
	}

	public static bool Wait(Task task, int millisecondsTimeout) => PageWait.Until(task, millisecondsTimeout) && task.Wait(0);

	public static bool Wait(Task task, TimeSpan timeout) => Wait(task, (int)timeout.TotalMilliseconds);

	public static void Wait(Task task, CancellationToken cancellationToken) => Wait(task, -1, cancellationToken);

	public static bool Wait(Task task, int millisecondsTimeout, CancellationToken cancellationToken)
	{
		PageWait.Until(task.WaitAsync(cancellationToken), millisecondsTimeout);
		return task.Wait(0, cancellationToken);
	}

	public static void WaitAll(Task[] tasks)
	{
		PageWait.Until(Task.WhenAll(tasks));
		Task.WaitAll(tasks);
	}

	public static void WaitAll(ReadOnlySpan<Task> tasks) => WaitAll(tasks.ToArray());

	public static bool WaitAll(Task[] tasks, int millisecondsTimeout) => PageWait.Until(Task.WhenAll(tasks), millisecondsTimeout) && Task.WaitAll(tasks, 0);

	public static bool WaitAll(Task[] tasks, TimeSpan timeout) => WaitAll(tasks, (int)timeout.TotalMilliseconds);
}

public static class TaskResult<TResult>
{
	public static TResult get_Result(Task<TResult> task)
	{
		PageWait.Until(task);
		return task.Result;
	}
}

public static class AwaiterWait
{
	public static void GetResult(ref TaskAwaiter awaiter)
	{
		Until(awaiter.IsCompleted, awaiter);
		awaiter.GetResult();
	}

	public static void GetResult(ref ConfiguredTaskAwaitable.ConfiguredTaskAwaiter awaiter)
	{
		Until(awaiter.IsCompleted, awaiter);
		awaiter.GetResult();
	}

	internal static void Until(bool isCompleted, ICriticalNotifyCompletion awaiter)
	{
		if (isCompleted)
			return;
		var completion = new TaskCompletionSource();
		awaiter.UnsafeOnCompleted(completion.SetResult);
		PageWait.Until(completion.Task);
	}
}

public static class AwaiterResult<TResult>
{
	public static TResult GetResult(ref TaskAwaiter<TResult> awaiter)
	{
		AwaiterWait.Until(awaiter.IsCompleted, awaiter);
		return awaiter.GetResult();
	}

	public static TResult GetResult(ref ConfiguredTaskAwaitable<TResult>.ConfiguredTaskAwaiter awaiter)
	{
		AwaiterWait.Until(awaiter.IsCompleted, awaiter);
		return awaiter.GetResult();
	}
}
