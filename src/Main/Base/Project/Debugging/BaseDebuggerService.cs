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
using System.Diagnostics;
using ICSharpCode.Core;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.SharpDevelop.Debugging
{
	public abstract class BaseDebuggerService : IDebuggerService
	{
		protected BaseDebuggerService()
		{
			MessageBus<SolutionOpenedMessageEventArgs>.Subscribers += delegate {
				ClearDebugMessages();
			};
			SD.ProjectService.SolutionClosing += OnSolutionClosing;
		}
		
		public virtual IDebuggerOptions Options {
			get { return DummyDebuggerOptions.Instance; }
		}

		public virtual void Dispose()
		{
			SD.ProjectService.SolutionClosing -= OnSolutionClosing;
		}

		const string DebugLayout = "Debug";
		string layoutBeforeDebugging = "Default";

		bool debuggerStarted;

		/// <summary>
		/// Gets whether the debugger is currently active.
		/// </summary>
		public bool IsDebuggerStarted {
			get {
				return debuggerStarted;
			}
		}

		public event EventHandler DebugStarted;

		protected virtual void OnDebugStarted(EventArgs e)
		{
			debuggerStarted = true;
			if (DebugStarted != null) {
				DebugStarted(this, e);
			}
		}

		IAnalyticsMonitorTrackedFeature debugFeature;

		public event EventHandler IsProcessRunningChanged;

		protected virtual void OnIsProcessRunningChanged(EventArgs e)
		{
			if (IsProcessRunningChanged != null) {
				IsProcessRunningChanged(this, e);
			}
		}

		public event EventHandler DebugStopped;

		protected virtual void OnDebugStopped(EventArgs e)
		{
			debuggerStarted = false;
			if (debugFeature != null)
				debugFeature.EndTracking();
			RemoveCurrentLineMarker();
			// Not when the user went to another layout in the meantime: that one stays.
			if (SD.Workbench.CurrentLayoutConfiguration == DebugLayout)
				SD.Workbench.CurrentLayoutConfiguration = layoutBeforeDebugging;
			if (DebugStopped != null) {
				DebugStopped(this, e);
			}
		}

		public event EventHandler DebugStarting;

		protected virtual void OnDebugStarting(EventArgs e)
		{
			// A debugger may announce a second start before the first one stopped (Debug is then already shown).
			if (SD.Workbench.CurrentLayoutConfiguration != DebugLayout) {
				layoutBeforeDebugging = SD.Workbench.CurrentLayoutConfiguration;
				SD.Workbench.CurrentLayoutConfiguration = DebugLayout;
			}
			debugFeature = SD.AnalyticsMonitor.TrackFeature("Debugger");
			// A run of several projects cleared them before the first one.
			if (!StartupRun.IsStarting)
				ClearDebugMessages();
			ActivateDebugCategory();
			if (DebugStarting != null)
				DebugStarting(null, e);
		}

		void OnSolutionClosing(object sender, SolutionClosingEventArgs e)
		{
			if (IsDebugging) {
				if (!e.AllowCancel) {
					Stop();
					return;
				}
				// IMessageService answers the CANCEL button in test mode, which for this prompt
				// means "no, don't stop" - i.e. cancel the solution close. That is the one answer
				// that blocks the run: every solution open closes the current solution first, so a
				// debug session left running would make every later open fail for the rest of the
				// process. Behave like the !AllowCancel path instead and stop debugging.
				if (TestMode.IsActive) {
					LoggingService.Info("OD_TEST_MODE: suppressed \"stop debugging?\" prompt on solution close, stopping the debug session instead of cancelling the close");
					Stop();
					return;
				}
				string caption = StringParser.Parse("${res:XML.MainMenu.DebugMenu.Stop}");
				string message = StringParser.Parse("${res:MainWindow.Windows.Debug.StopDebugging.Message}");
				string[] buttonLabels = new string[] {
					StringParser.Parse("${res:Global.Yes}"),
					StringParser.Parse("${res:Global.No}")
				};
				int result = SD.MessageService.ShowCustomDialog(caption, message, 0, // yes
				1, // no
				buttonLabels);
				if (result == 0) {
					Stop();
				} else {
					e.Cancel = true;
				}
			}
		}

		public abstract bool CanDebug(IProject project);

		public abstract bool Supports(DebuggerFeatures feature);

		public abstract void Start(ProcessStartInfo processStartInfo);

		public abstract void StartWithoutDebugging(ProcessStartInfo processStartInfo);

		public abstract void Stop();

		public abstract void Break();

		public abstract void Continue();

		public abstract void StepInto();

		public abstract void StepOver();

		public abstract void StepOut();

		public abstract void ShowAttachDialog();

		public abstract void Attach(Process process);

		public virtual void AttachToStoppedProcess(Process process, int resumeThreadId)
		{
			throw new NotSupportedException("This debugger cannot attach to a process that was created suspended.");
		}

		public abstract void Detach();

		public abstract bool SetInstructionPointer(string filename, int line, int column, bool dryRun);

		public virtual bool IsDebuggerLoaded {
			get {
				return true;
			}
		}

		public abstract bool IsDebugging {
			get;
		}

		public abstract bool IsProcessRunning {
			get;
		}

		public abstract bool BreakAtBeginning {
			get;
			set;
		}

		public abstract bool IsAttached {
			get;
		}

		/// <inheritdoc/>
		public virtual System.Threading.Tasks.Task<IDebuggedProcess> StartProcessAsync(ProcessStartInfo processStartInfo, Action<string, bool> output, System.Threading.CancellationToken cancellationToken)
			=> throw new NotSupportedException("This debugger cannot debug several programs at once.");

		/// <inheritdoc />
		public virtual int? DebuggedProcessId {
			get { return null; }
		}

		public abstract void HandleToolTipRequest(ToolTipRequestEventArgs e);

		static MessageViewCategory debugCategory = null;
		public static event Action<string> DebugMessagePrinted;

		static void EnsureDebugCategory()
		{
			if (debugCategory == null) {
				MessageViewCategory.Create(ref debugCategory, "Debug", "${res:MainWindow.Windows.OutputWindow.DebugCategory}");
			}
		}

		public static void ClearDebugMessages()
		{
			EnsureDebugCategory();
			debugCategory.ClearText();
		}

		public static void PrintDebugMessage(string msg)
		{
			DebugMessagePrinted?.Invoke(msg);
			// MessageViewCategory.AppendText is WPF-bound (backs an ObservableCollection the Output
			// pad displays) and throws/no-ops off the UI thread. WindowsDebugger.StartAsync's
			// synchronous prefix (everything before its first real await) runs on whatever thread
			// called Start() - a DevFlow action handler thread, not necessarily the UI thread - so a
			// cross-thread call here silently failed AND, worse, threw from inside the catch block
			// that was supposed to clean up after a failed/aborted debug session (clearing the stale
			// line marker, stopping the session, activating the Debug output channel), aborting that
			// cleanup entirely and leaving the UI looking like debugging might still be active.
			// Marshal internally so every caller, on any thread, is safe.
			SD.MainThread.InvokeIfRequired(() => {
				EnsureDebugCategory();
				debugCategory.AppendText(msg);
			});
		}

		/// <summary>
		/// Brings the Output pad's "Debug" category to the front so the user actually sees debug
		/// output.
		/// </summary>
		public static void ActivateDebugCategory()
		{
			SD.MainThread.InvokeIfRequired(() => {
				EnsureDebugCategory();
				((ICSharpCode.SharpDevelop.Workbench.IOutputCategory)debugCategory).Activate(true);
			});
		}

		/// <summary>
		/// As <see cref="ActivateDebugCategory"/>, but the keyboard stays where it is - used when a debug session ends
		/// (especially on an adapter error / premature debuggee exit) so the reason is visible instead of the session just
		/// silently vanishing.
		/// </summary>
		public static void ShowDebugCategory()
		{
			SD.MainThread.InvokeIfRequired(() => {
				EnsureDebugCategory();
				((ICSharpCode.SharpDevelop.Workbench.IOutputCategory)debugCategory).Activate(false);
				SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.CompilerMessageView")?.BringPadToFront(activate: false);
			});
		}

		public abstract void ToggleBreakpointAt(ITextEditor editor, int lineNumber);

		public virtual void ToggleBreakpointAt(ITextEditor editor, int lineNumber, int column)
		{
			ToggleBreakpointAt(editor, lineNumber);
		}

		public abstract void RemoveCurrentLineMarker();

		public virtual void JumpToCurrentLine(string sourceFullFilename, int startLine, int startColumn, int endLine, int endColumn)
		{
			SD.FileService.PreviewFilePosition(FileName.Create(sourceFullFilename), startLine, startColumn);
		}
	}
}
