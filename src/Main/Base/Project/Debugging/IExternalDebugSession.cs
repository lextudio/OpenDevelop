using System;

namespace ICSharpCode.SharpDevelop.Debugging
{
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
		static volatile IExternalDebugSession current;

		public static IExternalDebugSession Current {
			get { return current; }
		}

		/// <summary>Makes <paramref name="session"/> the current one, replacing any other.</summary>
		public static void Register(IExternalDebugSession session)
		{
			if (session == null)
				throw new ArgumentNullException("session");
			current = session;
		}

		/// <summary>Clears the current session when it is <paramref name="session"/>; an older session cannot clear a newer one.</summary>
		public static void Unregister(IExternalDebugSession session)
		{
			#pragma warning disable 420
			if (ReferenceEquals(current, session))
				current = null;
			#pragma warning restore 420
		}
	}
}
