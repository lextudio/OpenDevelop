using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Waits for the edits of <see cref="IPendingEdits"/> views. Closing and saving are synchronous, so it waits as a dialog
	/// does: in a nested dispatcher frame, in which the answers arrive and windows are drawn, but the user starts nothing new.
	/// </summary>
	public static class PendingEdits
	{
		// Longer than a designer waits for its host (30 seconds, then the host is ended and the edit fails).
		static readonly TimeSpan defaultTimeLimit = TimeSpan.FromSeconds(40);

		/// <summary>
		/// Returns when no view has a pending edit any more. The result is null, or the reason why an edit is missing from the
		/// document. Views without <see cref="IPendingEdits"/> cost nothing. After a wait the views may have been closed.
		/// </summary>
		public static string Finish(IEnumerable<IViewContent> views, TimeSpan? timeLimit = null)
		{
			var limit = timeLimit ?? defaultTimeLimit;
			var pending = views.Where(view => view != null).ToArray() // the wait may change the caller's collection
				.Select(view => view.GetService<IPendingEdits>()).Where(edits => edits != null).Distinct().ToArray();
			string error = null;
			var watch = Stopwatch.StartNew();
			// Again when a view reports a new edit: a menu command of the platform is not stopped by the blocked input.
			while (pending.Any(edits => edits.HasPendingEdits)) {
				if (watch.Elapsed >= limit || Dispatcher.CurrentDispatcher.HasShutdownStarted)
					return "The designer did not answer in time.";
				Task landed = Task.WhenAll(pending.Where(edits => edits.HasPendingEdits).Select(edits => edits.WhenEditsLandedAsync()).ToArray());
				Wait(landed, () => watch.Elapsed >= limit || !pending.Any(edits => edits.HasPendingEdits));
				if (landed.IsFaulted || landed.IsCanceled) {
					error ??= landed.Exception?.GetBaseException().Message ?? "The edit was cancelled.";
					LoggingService.Warn("A pending edit failed: " + error);
				}
			}
			return error;
		}

		/// <summary>Before <paramref name="views"/> are saved. An edit that fails is reported by its view and is not part of the
		/// document, so the save goes on; an edit that is still under way would be missing from the file, which is said.</summary>
		internal static void FinishBeforeSave(IEnumerable<IViewContent> views)
		{
			var saved = views.Where(view => view != null).ToArray();
			string error = Finish(saved);
			if (error != null && saved.Any(view => view.GetService<IPendingEdits>()?.HasPendingEdits == true))
				SD.MessageService.ShowWarning("The last change in the designer is not in the saved file yet. " + error + " Save again when the designer has answered.");
		}

		/// <summary>Before <paramref name="file"/> is saved.</summary>
		internal static void FinishBeforeSave(OpenedFile file)
			=> FinishBeforeSave(SD.Workbench == null ? file.RegisteredViewContents
				: file.RegisteredViewContents.Concat(SD.Workbench.ViewContentCollection.Where(view => view.Files.Contains(file))));

		static void Wait(Task task, Func<bool> giveUp)
		{
			// Also with a completed task: the view may need one more round of the dispatcher to take notice of it.
			var frame = new DispatcherFrame();
			// Also ends the frame for a view that was closed and will not complete its task.
			var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(100) };
			timer.Tick += (_, _) => {
				if (giveUp()) frame.Continue = false;
			};
			var dispatcher = Dispatcher.CurrentDispatcher;
			task.ContinueWith(_ => dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => frame.Continue = false)), TaskScheduler.Default);
			timer.Start();
			var input = InputManager.Current;
			input.PreProcessInput += BlockInput;
			try {
				Dispatcher.PushFrame(frame);
			} finally {
				input.PreProcessInput -= BlockInput;
				timer.Stop();
			}
		}

		// Only what starts something. A button or key that is up again must be seen, or it seems held afterwards.
		static void BlockInput(object sender, PreProcessInputEventArgs e)
		{
			var routedEvent = e.StagingItem.Input.RoutedEvent;
			if (routedEvent == Mouse.PreviewMouseDownEvent || routedEvent == Mouse.MouseDownEvent
			    || routedEvent == Mouse.PreviewMouseWheelEvent || routedEvent == Mouse.MouseWheelEvent
			    || routedEvent == Keyboard.PreviewKeyDownEvent || routedEvent == Keyboard.KeyDownEvent
			    || routedEvent == TextCompositionManager.PreviewTextInputEvent || routedEvent == TextCompositionManager.TextInputEvent)
				e.Cancel();
		}
	}
}
