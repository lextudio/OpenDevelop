using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Waits for the edits of <see cref="IPendingEdits"/> views. Closing and saving are synchronous, so it waits as a dialog
	/// does: in a nested dispatcher frame, in which the answers arrive and windows are drawn, but the user starts nothing new.
	/// The text that is being typed in a box of any view counts too: a binding writes it when the box loses the focus, which a
	/// shortcut, a menu and a tool bar do not take away.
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
			var all = views.Where(view => view != null).ToArray(); // the wait may change the caller's collection
			CommitTypedText(all);
			var pending = all
				.Select(view => view.GetService<IPendingEdits>()).Where(edits => edits != null).Distinct().ToArray();
			string error = null;
			var watch = Stopwatch.StartNew();
			// Again when a view reports a new edit: a menu command of the platform is not stopped by the blocked input.
			while (pending.Any(edits => edits.HasPendingEdits)) {
				if (watch.Elapsed >= limit || Dispatcher.CurrentDispatcher.HasShutdownStarted)
					return ResourceText.Get("Designer.Edits.NoAnswer", "The designer did not answer in time.");
				Task landed = Task.WhenAll(pending.Where(edits => edits.HasPendingEdits).Select(edits => edits.WhenEditsLandedAsync()).ToArray());
				Wait(landed, () => watch.Elapsed >= limit || !pending.Any(edits => edits.HasPendingEdits));
				if (landed.IsFaulted || landed.IsCanceled) {
					error ??= landed.Exception?.GetBaseException().Message ?? ResourceText.Get("Designer.Edits.Cancelled", "The edit was cancelled.");
					LoggingService.Warn("A pending edit failed: " + error);
				}
			}
			return error;
		}

		/// <summary>Whether text typed in one of the views is not in its document yet, which its file does not know.</summary>
		internal static bool HasTypedText(IEnumerable<IViewContent> views)
			=> views.Any(view => FocusedElements(view).Any(element => TextBinding(element) is { IsDirty: true }));

		/// <summary>On a <see cref="DataGrid"/> whose rows take the text of a cell at once: the cell stays open when its text is
		/// written before a save, and the typing goes on. Other tables end the edit of the row.</summary>
		public static readonly DependencyProperty KeepsCellOpenProperty =
			DependencyProperty.RegisterAttached("KeepsCellOpen", typeof(bool), typeof(PendingEdits), new PropertyMetadata(false));
		public static bool GetKeepsCellOpen(DataGrid grid) => (bool)grid.GetValue(KeepsCellOpenProperty);
		public static void SetKeepsCellOpen(DataGrid grid, bool value) => grid.SetValue(KeepsCellOpenProperty, value);

		static void CommitTypedText(IEnumerable<IViewContent> views)
		{
			foreach (var element in views.SelectMany(FocusedElements).Distinct().ToArray()) {
				var binding = TextBinding(element);
				if (binding is { IsDirty: true })
					binding.UpdateSource();
				// Also for a table whose rows take the values of their cells only when the edit of the row ends.
				for (var parent = element; parent != null; parent = ParentOf(parent)) {
					if (parent is DataGridCell { IsEditing: true } && ItemsControl.ItemsControlFromItemContainer(RowOf(parent)) is DataGrid grid
					    && !(binding != null && GetKeepsCellOpen(grid)))
						grid.CommitEdit(DataGridEditingUnit.Row, true);
				}
			}
		}

		// The binding of an editable combo box is on the box itself, not on the text box in its template.
		static BindingExpressionBase TextBinding(DependencyObject element)
			=> element is TextBox { TemplatedParent: ComboBox combo } ? BindingOperations.GetBindingExpressionBase(combo, ComboBox.TextProperty)
				: element is TextBox ? BindingOperations.GetBindingExpressionBase(element, TextBox.TextProperty) : null;

		// An open menu has the keyboard, but its window still knows the box that had it.
		static IEnumerable<DependencyObject> FocusedElements(IViewContent view)
		{
			if (view?.Control is not DependencyObject control)
				yield break;
			var keyboard = Keyboard.FocusedElement as DependencyObject;
			if (IsInside(keyboard, control))
				yield return keyboard;
			if (FocusManager.GetFocusScope(control) is { } scope && FocusManager.GetFocusedElement(scope) is DependencyObject logical
			    && logical != keyboard && IsInside(logical, control))
				yield return logical;
		}

		static bool IsInside(DependencyObject element, DependencyObject control)
		{
			while (element != null && element != control)
				element = ParentOf(element);
			return element != null;
		}

		static DataGridRow RowOf(DependencyObject cell)
		{
			while (cell != null && cell is not DataGridRow)
				cell = ParentOf(cell);
			return cell as DataGridRow;
		}

		static DependencyObject ParentOf(DependencyObject element)
			=> (element is Visual ? VisualTreeHelper.GetParent(element) : null) ?? LogicalTreeHelper.GetParent(element);

		/// <summary>Before <paramref name="views"/> are saved. An edit that fails is reported by its view and is not part of the
		/// document, so the save goes on; an edit that is still under way would be missing from the file, which is said.</summary>
		internal static void FinishBeforeSave(IEnumerable<IViewContent> views)
		{
			var saved = views.Where(view => view != null).ToArray();
			string error = Finish(saved);
			if (error != null && saved.Any(view => view.GetService<IPendingEdits>()?.HasPendingEdits == true))
				SD.MessageService.ShowWarning(string.Format(ResourceText.Get("Designer.Edits.NotSaved", "The last change in the designer is not in the saved file yet. {0} Save again when the designer has answered."), error));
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
