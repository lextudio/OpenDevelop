// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// Runs a package operation (an install, uninstall or update, including its <c>dotnet restore</c>) on a pool thread so
	/// the dialog stays alive, and lets only one run at a time: while it runs the dialog's commands report
	/// <see cref="IsBusy"/> through CanExecute. The work reaches the UI only through <see cref="PackageManagementEvents"/>
	/// (which marshals every event to the UI thread) and the project model calls of
	/// <see cref="SdkStylePackageReferenceService"/> (which marshal themselves).
	/// </summary>
	public static class PackageOperationGate
	{
		static int busy;

		/// <summary>Raised on the UI thread whenever <see cref="IsBusy"/> changes.</summary>
		public static event EventHandler? Changed;

		public static bool IsBusy => System.Threading.Volatile.Read(ref busy) != 0;

		// Of the operation that runs, until it is too late to cancel it.
		static System.Threading.CancellationTokenSource? cancellation;

		/// <summary>Whether <see cref="Cancel"/> still has an effect.</summary>
		public static bool CanCancel => System.Threading.Volatile.Read(ref cancellation) != null && !IsCancelling;

		/// <summary>The user has cancelled the operation, and it has not ended yet.</summary>
		public static bool IsCancelling { get; private set; }

		/// <summary>
		/// Ends the operation before its next project, or ends its restore. Does nothing when none runs or everything is done already.
		/// UI thread.
		/// </summary>
		public static void Cancel()
		{
			if (!CanCancel || System.Threading.Volatile.Read(ref cancellation) is not { } source)
				return;
			IsCancelling = true;
			_ = source.CancelAsync(); // ending the programs of a restore takes a moment
			Raise();
		}

		/// <summary>From now on the operation cannot be cancelled. Returns whether it was.</summary>
		internal static bool EndCancellation(System.Threading.CancellationToken cancelled)
		{
			// Work outside of the operation has a token that nobody cancels.
			if (cancelled.CanBeCanceled) {
				System.Threading.Volatile.Write(ref cancellation, null);
				Raise();
			}
			return cancelled.IsCancellationRequested;
		}

		/// <summary>
		/// Starts <paramref name="work"/> on a pool thread. <paramref name="failed"/> and <paramref name="completed"/> run on
		/// the UI thread afterwards (failed only when the work threw, and not when the user cancelled it). Returns null, running nothing, when an operation is
		/// already in progress. <paramref name="logger"/> gets what the operation did, or what is left of it after a cancel: the dialog
		/// that shows it may be closed by then.
		/// </summary>
		public static Task? Run(Action work, Action<Exception> failed, Action? completed = null, NuGet.ILogger? logger = null)
		{
			if (System.Threading.Interlocked.CompareExchange(ref busy, 1, 0) != 0) {
				return null;
			}
			PackageOperationProgress.Reset();
			IsCancelling = false;
			var source = cancellation = new System.Threading.CancellationTokenSource();
			Raise();
			return Task.Run(() => {
				try {
					PackageOperationProgress.Run(work, source.Token);
					LogResult(logger);
				} catch (OperationCanceledException) when (source.IsCancellationRequested) {
					LogResult(logger);
				} catch (Exception ex) {
					UiThread.Invoke(() => failed(ex));
				} finally {
					System.Threading.Volatile.Write(ref cancellation, null);
					IsCancelling = false;
					System.Threading.Volatile.Write(ref busy, 0);
					UiThread.Invoke(() => {
						try {
							completed?.Invoke();
						} finally {
							Raise();
						}
					});
				}
			});
		}

		static void LogResult(NuGet.ILogger? logger)
		{
			if (PackageOperationProgress.Result.Length > 0)
				logger?.Log(NuGet.MessageLevel.Info, "{0}", PackageOperationProgress.Result);
		}

		static void Raise()
		{
			UiThread.Post(() => {
				CommandManager.InvalidateRequerySuggested();
				Changed?.Invoke(null, EventArgs.Empty);
			});
		}
	}

	/// <summary>Moves calls to the UI thread when there is a dispatcher and the caller is not on it (otherwise just calls).</summary>
	static class UiThread
	{
		static Dispatcher? lastDispatcher;

		/// <summary>Kept, because Application.Current is null while the IDE ends: calls must not run on the caller's thread then.</summary>
		static Dispatcher? Dispatcher {
			get {
				Dispatcher? dispatcher = Application.Current?.Dispatcher is { } current ? lastDispatcher = current : lastDispatcher;
				// In a test run the thread of the Application may have ended: a call to it would wait for ever.
				return dispatcher?.Thread.IsAlive == true ? dispatcher : null;
			}
		}

		public static void Invoke(Action action)
		{
			Dispatcher? dispatcher = Dispatcher;
			if (dispatcher == null || dispatcher.CheckAccess()) {
				action();
			} else {
				dispatcher.Invoke(action);
			}
		}

		public static T Invoke<T>(Func<T> func)
		{
			T result = default!;
			Invoke((Action)(() => result = func())); // the Action overload: a bare lambda would bind to this method again
			return result;
		}

		public static void Post(Action action)
		{
			Dispatcher? dispatcher = Dispatcher;
			if (dispatcher == null) {
				action();
			} else {
				dispatcher.BeginInvoke(action);
			}
		}
	}
}
