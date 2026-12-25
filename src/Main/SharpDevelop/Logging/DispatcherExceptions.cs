using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace ICSharpCode.SharpDevelop.Logging
{
	/// <summary>
	/// Decides what happens after an exception that nothing on the UI thread caught: it is logged, the user is asked once,
	/// and the program ends only if the user chooses that. A question that cannot be shown is no such choice, since the end
	/// would cost all unsaved text.
	/// </summary>
	sealed class DispatcherExceptions
	{
		/// <summary>How often an exception that comes again and again is written to the log.</summary>
		static readonly TimeSpan LogInterval = TimeSpan.FromSeconds(30);

		readonly Func<Exception, bool, bool?> ask;
		readonly Func<bool> canGoOn;
		readonly Action<string, Exception> log;
		readonly DispatcherTimer retry;
		readonly FailedLayout layout = new FailedLayout();
		// The exceptions the user was not, or need not be, asked about again, with the time of their last log entry.
		readonly Dictionary<string, DateTime> unanswerable = new Dictionary<string, DateTime>();
		readonly Dictionary<string, DateTime> ofHiddenElements = new Dictionary<string, DateTime>();

		/// <param name="dispatcher">The dispatcher of the UI thread.</param>
		/// <param name="ask">Asks the user whether to go on; null when the question could not be shown. The second argument tells whether a
		/// part of a window is hidden now because its layout fails.</param>
		/// <param name="canGoOn">Whether there is a program to go on with: false before the main window is there.</param>
		/// <param name="log">Writes to the log.</param>
		public DispatcherExceptions(Dispatcher dispatcher, Func<Exception, bool, bool?> ask, Func<bool> canGoOn, Action<string, Exception> log)
		{
			this.ask = ask;
			this.canGoOn = canGoOn;
			this.log = log;
			retry = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(1) };
			retry.Tick += (_, _) => ShowHiddenAgain();
		}

		/// <summary>Whether an element is hidden because its layout fails.</summary>
		internal bool IsHiding => layout.IsHiding;

		/// <summary>Handles the exception. Returns whether the program goes on.</summary>
		public bool Handle(Exception exception)
		{
			string key = exception.GetType().FullName + ": " + exception.Message;
			bool known = IsRepeated(unanswerable, key) | IsRepeated(ofHiddenElements, key);
			if (!known)
				log("Unhandled dispatcher exception.", exception);

			bool hid = layout.Hide(retry.Dispatcher);
			if (hid)
				ofHiddenElements.TryAdd(key, DateTime.UtcNow);
			try {
				if (known)
					return canGoOn();
				bool? answer = ask(exception, hid);
				if (answer == null)
					unanswerable[key] = DateTime.UtcNow;
				return answer ?? canGoOn();
			} finally {
				// Not before the answer: the dialog needs the failing element out of the way.
				if (layout.IsHiding)
					retry.Start();
			}
		}

		bool IsRepeated(Dictionary<string, DateTime> times, string key)
		{
			if (!times.TryGetValue(key, out DateTime logged))
				return false;
			if (DateTime.UtcNow - logged > LogInterval) {
				times[key] = DateTime.UtcNow;
				log("Unhandled dispatcher exception, still the same: " + key, null);
			}
			return true;
		}

		/// <summary>Tries the hidden elements again; the timer does it every second until they can be shown.</summary>
		internal void ShowHiddenAgain()
		{
			if (!layout.TryShowAgain())
				return;
			retry.Stop();
			ofHiddenElements.Clear();
		}
	}
}
