using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.SharpDevelop.Debugging
{
	/// <summary>Inspectable state of a paused external debug session.</summary>
	public interface IExternalDebugInspection
	{
		long PauseVersion { get; }
		IReadOnlyList<ExternalStackFrame> GetStackFrames();
		void ShowSelectedFrame();
		Task<IReadOnlyList<ExternalDebugValue>> GetLocalsAsync(string frameId, CancellationToken cancellationToken);
		Task<IReadOnlyList<ExternalDebugValue>> GetChildrenAsync(string objectId, CancellationToken cancellationToken);
		Task<ExternalDebugValue> EvaluateAsync(string frameId, string expression, CancellationToken cancellationToken);
	}

	public sealed record ExternalStackFrame(string Id, string Name, string FilePath, int Line, int Column);
	public sealed record ExternalDebugValue(string Name, string Value, string Type, string ObjectId);

	/// <summary>
	/// A debug session that is not run by <see cref="IDebuggerService"/>, for example a browser session debugging
	/// Blazor WebAssembly through its debug proxy. The Run/Continue, Step and Stop commands drive it while it is registered.
	/// </summary>
	public interface IExternalDebugSession
	{
		/// <summary>True while the debuggee is stopped, for example at a breakpoint.</summary>
		bool IsPaused { get; }

		void Continue();
		void StepInto();
		void StepOver();
		void StepOut();

		/// <summary>Ends the session.</summary>
		void Stop();
	}

	/// <summary>Holds the one running <see cref="IExternalDebugSession"/>, if any.</summary>
	public static class ExternalDebugSessions
	{
		static int browserFocused;
		public static bool BrowserFocused => Volatile.Read(ref browserFocused) != 0;
		public static void FocusBrowser() { Volatile.Write(ref browserFocused, 1); NotifyChanged(); }
		public static void FocusManaged() { Volatile.Write(ref browserFocused, 0); NotifyChanged(); }
		/// <summary>Routes commands to a paused browser, or keeps a standalone running browser from launching twice.</summary>
		public static bool HandlesExecutionCommands(IExternalDebugSession session, bool managedDebuggerRunning)
			=> session != null && ((session.IsPaused && (BrowserFocused || !managedDebuggerRunning)) || !managedDebuggerRunning);
		static volatile IExternalDebugSession current;
		static readonly object registrationGate = new();
		public static string SelectedFrameId { get; set; }
		public static event Action Changed;
		public static void NotifyChanged() => Changed?.Invoke();

		public static IExternalDebugSession Current {
			get { return current; }
		}

		/// <summary>Makes <paramref name="session"/> the current one, replacing any other.</summary>
		public static void Register(IExternalDebugSession session)
		{
			if (session == null)
				throw new ArgumentNullException("session");
			lock (registrationGate) {
				SelectedFrameId = null;
				Volatile.Write(ref browserFocused, 0);
				current = session;
			}
			NotifyChanged();
		}

		/// <summary>Clears the current session when it is <paramref name="session"/>; an older session cannot clear a newer one.</summary>
		public static void Unregister(IExternalDebugSession session)
		{
			bool removed;
			lock (registrationGate) {
				removed = ReferenceEquals(current, session);
				if (!removed) return;
				current = null;
				SelectedFrameId = null;
				Volatile.Write(ref browserFocused, 0);
			}
			NotifyChanged();
		}
	}
}
