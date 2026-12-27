using LibreWinForms.Platform;

namespace OpenDevelop.Launchers.Browser.FormsHost;

/// <summary>The worker's one thread. Requests, timers and what Windows Forms posts run one after the other, as in the message loop of the desktop's
/// host. While one of them waits for the GPU, the browser goes on and may add more.</summary>
/// <param name="takeTurn">Has <see cref="RunAll"/> called soon.</param>
/// <param name="wait">Lets the browser go on for a moment.</param>
sealed class HostTurns(Action takeTurn, Action wait) : SynchronizationContext, ILibreDispatcher
{
	readonly Queue<Action> work = [];
	bool isRunning, isExitRequested;

	public int ManagedThreadId { get; } = Environment.CurrentManagedThreadId;
	public bool CheckAccess() => true;
	public override SynchronizationContext CreateCopy() => this;

	public void Post(Action callback)
	{
		work.Enqueue(callback);
		if (!isRunning && work.Count == 1)
			takeTurn();
	}

	public override void Post(SendOrPostCallback callback, object? state) => Post(() => callback(state));
	public void Send(Action callback) => callback();
	public override void Send(SendOrPostCallback callback, object? state) => callback(state);

	public void RunAll()
	{
		if (isRunning)
			return;
		isRunning = true;
		try {
			while (work.TryDequeue(out Action? next))
				Run(next);
		} finally {
			isRunning = false;
		}
	}

	static void Run(Action callback)
	{
		try {
			callback();
		} catch (Exception e) {
			Console.Error.WriteLine(e); // Of a designer's own timer, for example. A request reports its errors itself.
		}
	}

	/// <summary>Application.DoEvents. What is added meanwhile is for the next time.</summary>
	public void PumpOnce()
	{
		for (int count = work.Count; count > 0 && work.TryDequeue(out Action? next); count--)
			Run(next);
	}

	public void RequestExit() => isExitRequested = true;

	public void Run(CancellationToken cancellationToken)
	{
		isExitRequested = false;
		RunNested(() => !isExitRequested, cancellationToken);
	}

	public void RunNested(Func<bool> continueCondition, CancellationToken cancellationToken)
	{
		while (!cancellationToken.IsCancellationRequested && continueCondition()) {
			PumpOnce();
			if (continueCondition())
				wait();
		}
	}
}

sealed class HostTimers(HostTurns turns) : ILibreTimerService
{
	public IDisposable Start(TimeSpan interval, bool repeating, Action callback) => new Registration(turns, interval, repeating, callback);

	sealed class Registration : IDisposable
	{
		readonly Timer timer;
		bool isDue, hasEnded;

		public Registration(HostTurns turns, TimeSpan interval, bool repeating, Action callback)
		{
			timer = new Timer(_ => {
				if (isDue || hasEnded)
					return; // The last one still waits for its turn.
				isDue = true;
				turns.Post(() => {
					isDue = false;
					if (!hasEnded)
						callback();
				});
			}, null, interval, repeating ? interval : Timeout.InfiniteTimeSpan);
		}

		public void Dispose()
		{
			hasEnded = true;
			timer.Dispose();
		}
	}
}
