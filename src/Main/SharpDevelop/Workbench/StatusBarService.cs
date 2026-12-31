// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Workbench
{
	sealed class StatusBarService : IStatusBarService
	{
		readonly SDStatusBar statusBar;
		
		public StatusBarService(SDStatusBar statusBar)
		{
			if (statusBar == null)
				throw new ArgumentNullException("statusBar");
			this.statusBar = statusBar;
			// Every panel text is a ${res:...} template parsed when it was set. Remember how each
			// panel was last rendered and re-render it on a UI language switch, instead of keeping
			// the old language until the next caret move / message.
			SD.ResourceService.LanguageChanged += delegate {
				refreshCaret?.Invoke();
				refreshSelection?.Invoke();
				refreshMode?.Invoke();
				refreshMessage?.Invoke();
			};
		}

		Action refreshCaret, refreshSelection, refreshMode, refreshMessage;

		public bool Visible {
			get {
				return statusBar.Visibility == Visibility.Visible;
			}
			set {
				statusBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
			}
		}
		
		public void SetCaretPosition(int x, int y, int charOffset)
		{
			refreshCaret = () => statusBar.CursorStatusBarPanel.Content = StringParser.Parse(
				"${res:StatusBarService.CursorStatusBarPanelText}",
				new StringTagPair("Line", String.Format("{0,-10}", y)),
				new StringTagPair("Column", String.Format("{0,-5}", x)),
				new StringTagPair("Character", String.Format("{0,-5}", charOffset))
			);
			refreshCaret();
		}

		public void SetSelectionSingle(int length)
		{
			refreshSelection = () => {
				if (length > 0) {
					statusBar.SelectionStatusBarPanel.Content = StringParser.Parse(
						"${res:StatusBarService.SelectionStatusBarPanelTextSingle}",
						new StringTagPair("Length", String.Format("{0,-10}", length)));
				} else {
					statusBar.SelectionStatusBarPanel.Content = null;
				}
			};
			refreshSelection();
		}

		public void SetSelectionMulti(int rows, int cols)
		{
			refreshSelection = () => {
				if (rows > 0 && cols > 0) {
					statusBar.SelectionStatusBarPanel.Content = StringParser.Parse(
						"${res:StatusBarService.SelectionStatusBarPanelTextMulti}",
						new StringTagPair("Rows", String.Format("{0}", rows)),
						new StringTagPair("Cols", String.Format("{0}", cols)),
						new StringTagPair("Total", String.Format("{0}", rows * cols)));
				} else {
					statusBar.SelectionStatusBarPanel.Content = null;
				}
			};
			refreshSelection();
		}

		public void SetInsertMode(bool insertMode)
		{
			refreshMode = () => statusBar.ModeStatusBarPanel.Content = insertMode ? StringParser.Parse("${res:StatusBarService.CaretModes.Insert}") : StringParser.Parse("${res:StatusBarService.CaretModes.Overwrite}");
			refreshMode();
		}

		/// <summary>Without a document there is no caret, no selection and no insert mode to tell of.</summary>
		internal void ClearDocumentPanels()
		{
			refreshCaret = refreshSelection = refreshMode = null;
			statusBar.CursorStatusBarPanel.Content = null;
			statusBar.SelectionStatusBarPanel.Content = null;
			statusBar.ModeStatusBarPanel.Content = null;
		}

		/// <summary>The message and action label last set on the left-most pane, as shown (for diagnostics and integration tests).</summary>
		internal (string Message, string ActionText) CurrentMessageAndAction { get; private set; }

		internal (string Task, System.Windows.Controls.Button Cancel) ShownProgress => statusBar.ShownProgress;

		string IStatusBarService.CurrentMessage => CurrentMessageAndAction.Message;

		public void SetMessage(string message, bool highlighted, IImage icon, string actionText, Action action)
		{
			CurrentMessageAndAction = (StringParser.Parse(message), actionText == null ? null : StringParser.Parse(actionText));
			// Only re-render a ${res:...} template; a message the caller already resolved to plain
			// text has nothing to re-localize (and re-parsing it could expand stray ${...}). The
			// optional action label follows the same rule: both pieces must change language together.
			refreshMessage = (message != null && message.Contains("${"))
				|| (actionText != null && actionText.Contains("${"))
				? () => {
					CurrentMessageAndAction = (StringParser.Parse(message), actionText == null ? null : StringParser.Parse(actionText));
					statusBar.SetMessage(CurrentMessageAndAction.Message, highlighted, CurrentMessageAndAction.ActionText, action);
				}
				: null;
			statusBar.SetMessage(StringParser.Parse(message), highlighted, StringParser.Parse(actionText), action);
		}

		public void SetLocalizedMessage(Func<string> message)
		{
			refreshMessage = () => {
				CurrentMessageAndAction = (message(), null);
				statusBar.SetMessage(CurrentMessageAndAction.Message, highlighted: false);
			};
			refreshMessage();
		}
		
		#region Progress Monitor
		Stack<ProgressCollector> waitingProgresses = new Stack<ProgressCollector>();
		ProgressCollector currentProgress;
		
		public IProgressMonitor CreateProgressMonitor(CancellationToken cancellationToken = default(CancellationToken))
		{
			ProgressCollector progress = new ProgressCollector(SD.MainThread.SynchronizingObject, cancellationToken);
			AddProgress(progress);
			return progress.ProgressMonitor;
		}

		public IProgressMonitor CreateCancellableProgressMonitor(CancellationTokenSource cancellationTokenSource)
		{
			ProgressCollector progress = new ProgressCollector(SD.MainThread.SynchronizingObject, cancellationTokenSource);
			AddProgress(progress);
			return progress.ProgressMonitor;
		}

		public void AddProgress(ProgressCollector progress)
		{
			if (progress == null)
				throw new ArgumentNullException("progress");
			SD.MainThread.VerifyAccess();
			if (currentProgress != null) {
				currentProgress.ProgressMonitorDisposed -= progress_ProgressMonitorDisposed;
				currentProgress.PropertyChanged -= progress_PropertyChanged;
			}
			waitingProgresses.Push(currentProgress); // push even if currentProgress==null
			SetActiveProgress(progress);
		}
		
		void SetActiveProgress(ProgressCollector progress)
		{
			SD.MainThread.VerifyAccess();
			currentProgress = progress;
			statusBar.SetCancelProgress(progress is { IsCancellable: true, ProgressMonitorIsDisposed: false } ? progress.Cancel : null);
			if (progress == null) {
				statusBar.HideProgress();
				return;
			}
			
			progress.ProgressMonitorDisposed += progress_ProgressMonitorDisposed;
			if (progress.ProgressMonitorIsDisposed) {
				progress_ProgressMonitorDisposed(progress, null);
				return;
			}
			progress.PropertyChanged += progress_PropertyChanged;
		}
		
		void progress_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			Debug.Assert(sender == currentProgress);
			statusBar.DisplayProgress(currentProgress.TaskName, currentProgress.Progress, currentProgress.Status);
		}
		
		void progress_ProgressMonitorDisposed(object sender, EventArgs e)
		{
			Debug.Assert(sender == currentProgress);
			SetActiveProgress(waitingProgresses.Pop()); // stack is never empty: we push null as first element
		}
		#endregion
	}
}
