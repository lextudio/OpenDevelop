namespace ICSharpCode.SharpDevelop.Designer.Shell;

/// <summary>
/// Runs a designer view's calls to its design host one after another, without blocking the thread that asks for them. An operation
/// starts at once when nothing runs, otherwise when the ones before it have ended, whether they failed or not. Use it from the
/// view's own thread only; an operation must not wait for another one of the same queue.
/// </summary>
/// <remarks>A view that lets go of its host takes a new queue, so that a call which never answers cannot hold up the next host.</remarks>
public sealed class DesignerOperationQueue
{
	Task tail = Task.CompletedTask;

	/// <summary>The operations that run or wait.</summary>
	public int Pending { get; private set; }

	/// <summary>Those of them that change the document.</summary>
	public int PendingEdits { get; private set; }

	/// <summary>Raised when the last operation has ended.</summary>
	public event EventHandler? BecameIdle;

	public async Task<T> Run<T>(Func<Task<T>> operation, bool isEdit = false)
	{
		ArgumentNullException.ThrowIfNull(operation);
		var previous = tail;
		// Continuations run later, not inside SetResult: the caller of an operation goes on before the next operation starts to matter.
		var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		tail = ended.Task;
		Pending++;
		if (isEdit) PendingEdits++;
		try {
			if (!previous.IsCompleted) await previous;
			return await operation();
		} finally {
			var last = --Pending == 0; // Asked before the next operation can go on: without a view's own thread it may end first.
			if (isEdit) PendingEdits--;
			ended.SetResult();
			if (last) BecameIdle?.Invoke(this, EventArgs.Empty);
		}
	}

	/// <summary>Completes when everything asked for so far, and whatever that asked for in turn, has ended. Never fails.</summary>
	public async Task WhenIdle()
	{
		while (Pending > 0) await tail;
	}
}
