using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;

namespace OpenDevelop.Launchers.Browser.Build.Debugging;

enum StepKind { Over, Into, Out }

/// <summary>
/// Stops the program and lets it go on. The thread that stops answers the IDE's requests itself, so that expressions run where they belong; the others
/// wait at their next statement.
/// </summary>
static class Execution
{
	/// <summary>How long a pause waits for a statement of the program, which may be asleep.</summary>
	static readonly TimeSpan pauseTimeout = TimeSpan.FromMilliseconds(500);

	/// <summary>Held by the thread that has stopped.</summary>
	static readonly Lock turn = new();
	/// <summary>Set while no thread has stopped.</summary>
	static readonly ManualResetEventSlim running = new(true);
	static readonly Lock handingOver = new();
	static readonly BlockingCollection<JsonObject> requests = [];
	static bool takesRequests;

	static volatile ProgramThread? stoppedThread;
	static volatile Step? step;
	static volatile bool stopsAtEntry, isPausing, hasEnded;
	[ThreadStatic]
	static Exception? lastException;

	/// <param name="Machine"><see cref="ProgramFrame.AsyncMachine"/> of the frame.</param>
	sealed record Step(StepKind Kind, ProgramThread Thread, ProgramFrame? Frame, object? Machine)
	{
		public int Depth => Frame?.Depth ?? 0;
	}

	public static ProgramThread? MainThread { get; private set; }
	public static ProgramThread? StoppedThread => stoppedThread;
	/// <summary>The one that the program has stopped for.</summary>
	public static Exception? CurrentException { get; private set; }
	public static bool IsCurrentExceptionUnhandled { get; private set; }

	/// <summary>Those that run the program's code, the main one first.</summary>
	public static ProgramThread[] Threads => [.. Hook.Threads.Where(thread => thread.Top != null || thread == MainThread).OrderByDescending(thread => thread == MainThread)];

	/// <summary>Called on the program's main thread.</summary>
	public static void Start(bool stopsAtEntry)
	{
		MainThread = Hook.CurrentThread;
		Execution.stopsAtEntry = stopsAtEntry;
		UpdateHook();
		AppDomain.CurrentDomain.FirstChanceException += OnThrown;
	}

	/// <summary>Nothing stops any more.</summary>
	public static void End()
	{
		hasEnded = true;
		UpdateHook();
	}

	/// <summary>For a process that goes on after the program: the threads that have stopped, or wait for one that has, go on to their end.</summary>
	public static void Release()
	{
		End();
		AppDomain.CurrentDomain.FirstChanceException -= OnThrown;
		stoppedThread = null;
		running.Set();
		requests.CompleteAdding();
	}

	static void UpdateHook() => Hook.WatchesEveryStatement = hasEnded || isPausing || stopsAtEntry || step != null || stoppedThread != null;

	#region Reasons to stop

	/// <summary>The thread is before a statement that may matter.</summary>
	public static void Check(ProgramFrame frame)
	{
		ProgramRun.CheckEnd();
		if (frame.Thread.IsBusy || hasEnded)
			return;
		WaitUntilRunning();
		List<int> breakpoints = Breakpoints.Hit(frame);
		string? reason = breakpoints.Count > 0 ? "breakpoint"
			: step is { } wanted && IsDone(wanted, frame) ? "step"
			: stopsAtEntry ? "entry"
			: isPausing ? "pause"
			: null;
		if (reason != null)
			Stop(frame.Thread, reason, breakpoints);
	}

	static bool IsDone(Step step, ProgramFrame frame)
	{
		// An asynchronous method goes on after an await, maybe on another thread.
		bool isSameCall = frame == step.Frame || step.Machine != null && frame.AsyncMachine == step.Machine;
		if (isSameCall)
			return step.Kind != StepKind.Out;
		bool isSameThread = frame.Thread == step.Thread;
		if (step.Kind == StepKind.Into && isSameThread && frame.Depth > step.Depth)
			return !frame.Method.IsSteppedOver;
		if (isSameThread && frame.Depth < step.Depth)
			return true;
		// The asynchronous method has ended: who waited for it goes on, called by it or by the thread pool.
		return step.Machine != null && frame.Method.IsAsynchronous && (isSameThread || frame.Depth == 1) && HasEnded(step.Machine);
	}

	static bool HasEnded(object machine) => machine.GetType().GetField("<>1__state", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(machine) is -2;

	/// <summary>Debugger.Break</summary>
	public static void Break(ProgramThread thread)
	{
		if (thread is { IsBusy: false, Top: not null })
			Stop(thread, "breakpoint", []);
	}

	static void OnThrown(object? sender, FirstChanceExceptionEventArgs e)
	{
		Exception exception = e.Exception;
		ProgramThread thread = Hook.CurrentThread;
		if (thread.IsBusy || thread.Top == null || hasEnded)
			return;
		bool isUnhandled = ExceptionFilters.IsUnhandled(thread, exception);
		if (!ExceptionFilters.Matches(exception, isUnhandled) || ReferenceEquals(exception, lastException) || !ProgramRun.IsOnStack)
			return;
		lastException = exception; // It is thrown again on its way up.
		Stop(thread, "exception", [], exception, isUnhandled);
	}

	public static void Pause()
	{
		isPausing = true;
		UpdateHook();
		_ = Task.Delay(pauseTimeout).ContinueWith(_ => PauseAsleep());
	}

	/// <summary>The program waits for something, so no thread of it can answer: the adapter does.</summary>
	static void PauseAsleep()
	{
		if (!isPausing || MainThread == null || !turn.TryEnter())
			return;
		try {
			if (!isPausing || stoppedThread != null || hasEnded)
				return;
			isPausing = false;
			running.Reset();
			stoppedThread = MainThread;
			UpdateHook();
			SendStopped(MainThread, "pause", []);
		} finally {
			turn.Exit();
		}
	}

	#endregion

	#region Stopping and going on

	static void WaitUntilRunning()
	{
		while (stoppedThread != null)
			running.Wait();
	}

	static void Stop(ProgramThread thread, string reason, List<int> breakpoints, Exception? exception = null, bool isUnhandled = false)
	{
		while (true) {
			WaitUntilRunning();
			lock (turn) {
				if (stoppedThread != null)
					continue;
				// Another thread was first.
				if (hasEnded || reason == "step" && step == null || reason == "pause" && !isPausing || reason == "entry" && !stopsAtEntry)
					return;
				step = null;
				isPausing = stopsAtEntry = false;
				(CurrentException, IsCurrentExceptionUnhandled) = (exception, isUnhandled);
				running.Reset();
				lock (handingOver)
					takesRequests = true;
				stoppedThread = thread;
				UpdateHook();
				SendStopped(thread, reason, breakpoints);
				AnswerRequests(thread);
				return;
			}
		}
	}

	static void AnswerRequests(ProgramThread thread)
	{
		thread.IsBusy = true; // Exceptions of the debugger itself are not the program's.
		try {
			ProgramRun.WhileStopped(() => {
				while (stoppedThread == thread)
					DebugAdapter.Handle(ProgramRun.TakeRequest(requests));
			});
		} finally {
			thread.IsBusy = false;
			lock (handingOver) {
				takesRequests = false;
				while (requests.TryTake(out JsonObject? late))
					DebugAdapter.Receive(late);
			}
		}
	}

	/// <summary>Gives a request to the thread that has stopped, if it takes any.</summary>
	public static bool TryHandOver(JsonObject request)
	{
		lock (handingOver) {
			if (takesRequests)
				requests.Add(request);
			return takesRequests;
		}
	}

	static void SendStopped(ProgramThread thread, string reason, List<int> breakpoints)
	{
		var body = new JsonObject { ["reason"] = reason, ["threadId"] = thread.Id, ["allThreadsStopped"] = true };
		if (breakpoints.Count > 0)
			body["hitBreakpointIds"] = DebugAdapter.ToArray(breakpoints.Select(id => JsonValue.Create(id)));
		if (CurrentException is { } exception) {
			body["text"] = exception.GetType().FullName;
			body["description"] = ValueFormat.GetTextOrError(() => exception.Message);
		}
		DebugAdapter.SendEvent("stopped", body);
	}

	public static void StartStep(StepKind kind, ProgramThread thread)
	{
		ProgramFrame? top = thread.Frames.FirstOrDefault();
		Continue(new Step(kind, thread, top, top?.AsyncMachine));
	}

	public static void Continue() => Continue(null);

	static void Continue(Step? next)
	{
		CurrentException = null;
		step = next;
		// Before the program can stop again.
		DebugAdapter.SendEvent("continued", new JsonObject { ["threadId"] = 0, ["allThreadsContinued"] = true });
		stoppedThread = null;
		UpdateHook();
		running.Set();
	}

	#endregion
}
