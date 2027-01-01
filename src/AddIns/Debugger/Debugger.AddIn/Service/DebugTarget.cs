using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Debugger.AddIn.Breakpoints;
using Debugger.AddIn.Service.Dap;
using ICSharpCode.SharpDevelop.Debugging;

namespace Debugger.AddIn.Service
{
	/// <summary>What <see cref="DebugFocus{T}"/> needs to know of a program being debugged.</summary>
	public interface IDebugFocusItem
	{
		/// <summary>Whether it is stopped, with its thread and stack frame known.</summary>
		bool IsStopped { get; }
	}

	/// <summary>
	/// Which of the programs being debugged the IDE shows. Each has an adapter process of its own and stops by itself, while the pads, the
	/// line marker and the Continue and Step commands belong to one: the program the user looks at keeps them while it is stopped, and one
	/// that stops meanwhile waits for its turn.
	/// </summary>
	public sealed class DebugFocus<T> where T : class, IDebugFocusItem
	{
		readonly object gate = new();
		readonly List<T> items = new();
		readonly List<T> waiting = new();
		/// <summary>Let run on by Continue; they still count as stopped until they say that they run.</summary>
		readonly HashSet<T> unanswered = new();
		T chosenAgain;
		T[] leftFor = Array.Empty<T>();
		readonly Func<DateTime> now;
		volatile T current;
		DateTime stepUntil;

		/// <summary>How long the next stop of a program that steps is waited for before another stopped program is shown.</summary>
		public static readonly TimeSpan StepGrace = TimeSpan.FromSeconds(1);

		public DebugFocus(Func<DateTime> now = null)
		{
			this.now = now ?? (() => DateTime.UtcNow);
		}

		public T Current => current;

		public IReadOnlyList<T> Items {
			get { lock (gate) return items.ToArray(); }
		}

		/// <summary>The first one becomes the current one.</summary>
		public void Add(T item)
		{
			lock (gate) {
				items.Add(item);
				current ??= item;
			}
		}

		/// <summary>Removes a program that ended. The next stopped one takes its place, else any other.</summary>
		/// <returns>Whether it was the current one, and whether it was the last.</returns>
		public (bool WasCurrent, bool WasLast) Remove(T item)
		{
			lock (gate) {
				if (!items.Remove(item))
					return (false, false);
				waiting.Remove(item);
				unanswered.Remove(item);
				bool wasCurrent = ReferenceEquals(current, item);
				if (wasCurrent) {
					stepUntil = default;
					current = TakeWaiting() ?? items.FirstOrDefault();
				}
				return (wasCurrent, items.Count == 0);
			}
		}

		/// <summary>A program stopped. True when it is the one to show now.</summary>
		public bool Stopped(T item)
		{
			lock (gate) {
				if (!items.Contains(item))
					return false;
				// Stopped again: nothing is unanswered any more.
				unanswered.Remove(item);
				if (ReferenceEquals(chosenAgain, item))
					chosenAgain = null;
				if (ReferenceEquals(current, item)) {
					stepUntil = default;
					return true;
				}
				waiting.Remove(item);
				if (current == null || !IsBusy()) {
					current = item;
					return true;
				}
				waiting.Add(item);
				return false;
			}
		}

		/// <summary>The user stepped in the current program: it keeps the focus until it stops again, for a short time.</summary>
		public void Stepping()
		{
			lock (gate)
				stepUntil = now() + StepGrace;
		}

		/// <summary>
		/// The user lets the current program run on, and <paramref name="others"/> with it. The one that has waited longest takes its place at
		/// once: the program can stop again before anybody sees that it ran, and would keep the others waiting.
		/// </summary>
		/// <returns>The program to show now; null when the current one stays.</returns>
		public T Continuing(params T[] others)
		{
			lock (gate) {
				stepUntil = default;
				if (current != null)
					unanswered.Add(current);
				unanswered.UnionWith(others);
				waiting.RemoveAll(others.Contains);
				T next = TakeWaiting();
				if (next != null)
					current = next;
				return next;
			}
		}

		/// <summary>Moves on to the program that has waited longest, unless the current one is in use. Null when nothing changed.</summary>
		public T MoveToWaiting()
		{
			lock (gate) {
				if (current != null && IsBusy())
					return null;
				T next = TakeWaiting();
				if (next != null)
					current = next;
				return next;
			}
		}

		/// <summary>
		/// A program says that it runs. When the user had let it run on and chose it again before that was said, what was waiting at
		/// that time stays waiting: it was left for this one. A program that stopped since then is shown as usual.
		/// </summary>
		/// <returns>The program to show now, null when the current one stays; and whether this one was chosen again.</returns>
		public (T Next, bool CameBack) RanOn(T item)
		{
			lock (gate) {
				unanswered.Remove(item);
				bool cameBack = ReferenceEquals(chosenAgain, item);
				T[] passedBy = cameBack ? leftFor : Array.Empty<T>();
				if (cameBack)
					chosenAgain = null;
				if (!ReferenceEquals(current, item) || IsBusy())
					return (null, cameBack);
				waiting.RemoveAll(i => !i.IsStopped);
				T next = waiting.FirstOrDefault(i => !passedBy.Contains(i));
				if (next != null) {
					waiting.Remove(next);
					current = next;
				}
				return (next, cameBack);
			}
		}

		/// <summary>The user chose a program. One that is left stopped waits for its turn again.</summary>
		public bool Select(T item)
		{
			lock (gate) {
				if (!items.Contains(item) || ReferenceEquals(current, item))
					return false;
				if (current is { IsStopped: true } left)
					waiting.Add(left);
				waiting.Remove(item);
				stepUntil = default;
				current = item;
				chosenAgain = unanswered.Contains(item) ? item : null;
				if (chosenAgain != null)
					leftFor = waiting.ToArray();
				return true;
			}
		}

		bool IsBusy() => current.IsStopped || now() < stepUntil;

		T TakeWaiting()
		{
			// One that was let run on meanwhile, or ended, no longer waits.
			waiting.RemoveAll(i => !i.IsStopped);
			T next = waiting.FirstOrDefault();
			if (next != null)
				waiting.RemoveAt(0);
			return next;
		}
	}

	/// <summary>One program being debugged: its adapter session, and where it is stopped.</summary>
	public sealed class DebugTarget : IDebugFocusItem, IDebuggedProcess
	{
		readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly Action<DebugTarget> stop;
		int hasEnded;
		volatile bool stopShown;

		public DebugTarget(DapSession session, string name, bool isNoDebug, Action<DebugTarget> stop)
		{
			Session = session;
			Name = name;
			IsNoDebug = isNoDebug;
			this.stop = stop;
		}

		public DapSession Session { get; }
		public string Name { get; }

		/// <summary>Run Without Debugging through the adapter.</summary>
		public bool IsNoDebug { get; }

		public DapThreadInfo Thread { get; set; }
		public DapStackFrameInfo Frame { get; set; }

		/// <summary>The statements Hot Reload may not change now; null when it does not edit this program.</summary>
		internal ActiveStatement[] ActiveStatements { get; set; }

		/// <summary>The exception it stopped at, until the user was asked about it.</summary>
		public DapExceptionInfo PendingException { get; set; }
		public bool IsExceptionStop { get; set; }

		/// <summary>A pause was asked for it because another program stopped (Break All Processes); its next stop for the pause is that one.</summary>
		public bool BreakAllRequested { get; set; }

		/// <summary>It stands still only because another program stopped: Continue runs it on with that one, and it does not take the focus.</summary>
		public bool PausedWithOthers { get; set; }

		/// <summary>Why it stopped last, as the adapter said (<c>breakpoint</c>, <c>step</c>, <c>pause</c>, <c>exception</c>...).</summary>
		public string StopReason { get; set; }

		/// <summary>How long it ran before this stop, until shown as a PerfTip; null when no continue or step led here.</summary>
		public TimeSpan? Elapsed { get; set; }

		/// <summary>The user asked to stop it, so that a failing start is expected.</summary>
		public volatile bool StopRequested;

		/// <summary>The error its start failed with.</summary>
		public Exception Failure { get; set; }

		/// <summary>Started by <see cref="IDebuggerService.StartProcessAsync"/>: whoever did that decides about a restart.</summary>
		public bool IsOwned { get; set; }

		/// <summary>One of several startup projects, which are restarted together.</summary>
		public bool IsInStartupRun { get; init; }

		/// <summary>Builds and starts it again, for a program that its adapter did not start: an app on a device or in the iOS Simulator.</summary>
		public Action StartAgain { get; set; }

		/// <summary>The adapter refused a breakpointLocations request. Asked once instead of trusting the
		/// capability: SharpDbg answers the request without declaring supportsBreakpointLocationsRequest.</summary>
		public volatile bool RefusesBreakpointLocations;

		/// <summary>What this program's adapter said about each breakpoint: each adapter has its own ids. Main thread only.</summary>
		public Dictionary<BreakpointBookmark, DapBreakpointVerification> Breakpoints { get; } = new();

		/// <summary>Whether function breakpoints were sent, so that removing the last one is sent too.</summary>
		public bool SentFunctionBreakpoints { get; set; }

		/// <summary>The function breakpoints by the id the adapter gave them, which its later "breakpoint" events name.</summary>
		public Dictionary<int, Debugger.AddIn.Breakpoints.FunctionBreakpoint> FunctionBreakpointIds { get; } = new();

		/// <summary>Set once the thread and the frame of a stop are known, cleared when it runs on.</summary>
		public bool IsStopped {
			get { return stopShown && Session.IsPaused; }
			set { stopShown = value; }
		}

		/// <summary>Claims the one end of this program.</summary>
		public bool TryEnd() => Interlocked.Exchange(ref hasEnded, 1) == 0;

		public bool HasEnded => Volatile.Read(ref hasEnded) != 0;

		public void CompleteEnd() => ended.TrySetResult();

		public int? ProcessId => Session.DebuggeeProcessId;
		public Task Completion => ended.Task;
		public void Stop() => stop(this);
	}
}
