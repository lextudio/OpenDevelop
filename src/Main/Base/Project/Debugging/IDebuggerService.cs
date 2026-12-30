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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.TypeSystem;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.TypeSystem.Utils;

namespace ICSharpCode.SharpDevelop.Debugging
{
	[SDService("SD.Debugger", FallbackImplementation = typeof(DebuggerServiceFallback))]
	public interface IDebuggerService : IDisposable, ITextAreaToolTipProvider
	{
		/// <summary>
		/// Allows (read-only) access to the currently used debugger options from other AddIns.
		/// </summary>
		IDebuggerOptions Options {
			get;
		}
		
		/// <summary>
		/// Returns true if debugger is loaded.
		/// </summary>
		bool IsDebuggerLoaded {
			get;
		}
		
		bool IsDebuggerStarted {
			get;
		}
		
		/// <summary>
		/// Returns true if debugger is attached to a process
		/// </summary>
		bool IsDebugging {
			get;
		}
		
		/// <summary>
		/// Returns true if process is running
		/// Returns false if breakpoint is hit, program is breaked, program is stepped, etc...
		/// </summary>
		bool IsProcessRunning {
			get;
		}
		
		/// <summary>
		/// Gets or sets whether the debugger should break at the first line of execution.
		/// </summary>
		bool BreakAtBeginning {
			get; set;
		}
		
		bool IsAttached {
			get;
		}
		
		/// <summary>
		/// The operating system id of the process being debugged, or <c>null</c> when there is none or the debugger does not know it.
		/// Lets other tools, such as the profiler, tell whether a process they were handed is the one under the debugger.
		/// </summary>
		int? DebuggedProcessId {
			get;
		}
		
		bool CanDebug(IProject project);
		
		bool Supports(DebuggerFeatures feature);
		
		/// <summary>
		/// Starts process and attaches debugger
		/// </summary>
		void Start(ProcessStartInfo processStartInfo);
		
		/// <summary>
		/// Starts a program under the debugger beside those it debugs already, which <see cref="Start"/> refuses. Returns when the
		/// program runs. On the main thread; <paramref name="output"/> gets its lines, and whether they are from standard error, on any.
		/// </summary>
		/// <exception cref="InvalidOperationException">The program could not be started.</exception>
		Task<IDebuggedProcess> StartProcessAsync(ProcessStartInfo processStartInfo, Action<string, bool> output, CancellationToken cancellationToken);

		void StartWithoutDebugging(ProcessStartInfo processStartInfo);
		
		/// <summary>
		/// Stops/terminates every program being debugged.
		/// </summary>
		void Stop();
		
		// ExecutionControl:
		
		void Break();
		
		void Continue();
		
		// Stepping:
		
		void StepInto();
		
		void StepOver();
		
		void StepOut();
		
		/// <summary>
		/// Shows a dialog so the user can attach to a process.
		/// </summary>
		void ShowAttachDialog();
		
		/// <summary>
		/// Used to attach to an existing process.
		/// </summary>
		void Attach(Process process);

		/// <summary>
		/// Attaches to a process that was created suspended; the debugger resumes its thread <paramref name="resumeThreadId"/> once it is
		/// registered for the runtime's start-up, so code that runs at startup can be debugged.
		/// </summary>
		void AttachToStoppedProcess(Process process, int resumeThreadId);
		
		void Detach();
		
		/// <summary>
		/// Set the instruction pointer to a given position.
		/// </summary>
		/// <returns>True if successful. False otherwise</returns>
		bool SetInstructionPointer(string filename, int line, int column, bool dryRun);
		
		void ToggleBreakpointAt(ITextEditor editor, int lineNumber);
		
		/// <summary>
		/// Toggles the breakpoint of the statement at a position: a line with several statements can hold one
		/// breakpoint each. A debugger without such breakpoints toggles the line's.
		/// </summary>
		void ToggleBreakpointAt(ITextEditor editor, int lineNumber, int column)
		{
			ToggleBreakpointAt(editor, lineNumber);
		}

		void RemoveCurrentLineMarker();
		
		/// <summary>Shows the statement where the program is stopped. An <paramref name="endColumn"/> of 0 means that its end is not known: the line's text is marked.</summary>
		void JumpToCurrentLine(string sourceFullFilename, int startLine, int startColumn, int endLine, int endColumn);
		
		/// <summary>
		/// Ocurrs when the debugger is starting.
		/// </summary>
		event EventHandler DebugStarting;
		
		/// <summary>
		/// Ocurrs after the debugger has started.
		/// </summary>
		event EventHandler DebugStarted;
		
		/// <summary>
		/// Ocurrs when the value of IsProcessRunning changes.
		/// </summary>
		event EventHandler IsProcessRunningChanged;
		
		/// <summary>
		/// Ocurrs after the debugging of program is finished.
		/// </summary>
		event EventHandler DebugStopped;
	}
	
	/// <summary>A program started with <see cref="IDebuggerService.StartProcessAsync"/>.</summary>
	public interface IDebuggedProcess
	{
		/// <summary>The operating system id, or null when the debugger does not know it.</summary>
		int? ProcessId { get; }

		/// <summary>Completes when the program is no longer being debugged.</summary>
		Task Completion { get; }

		/// <summary>Ends this program and no other. Nothing happens when it has ended.</summary>
		void Stop();
	}

	/// <summary>
	/// Abstraction of some debugger options.
	/// Allows (read-only) access to the currently used debugger options from other AddIns.
	/// </summary>
	public interface IDebuggerOptions
	{
		bool EnableJustMyCode { get; }
		bool SuppressJITOptimization { get; }
		bool SuppressNGENOptimization { get; }
		bool StepOverDebuggerAttributes { get; }
		bool StepOverAllProperties { get; }
		bool StepOverFieldAccessProperties { get; }
		IEnumerable<string> SymbolsSearchPaths { get; }
		bool PauseOnHandledExceptions { get; }
	}
	
	public enum DebuggerFeatures
	{
		Start,
		StartWithoutDebugging,
		Stop,
		ExecutionControl,
		Stepping,
		Attaching,
		Detaching
	}
	
	/// <summary>
	/// Provides the default debugger tooltips on the text area.
	/// </summary>
	/// <remarks>
	/// This class must be public because it is accessed via the AddInTree.
	/// </remarks>
	public class DebuggerTextAreaToolTipProvider : ITextAreaToolTipProvider
	{
		public void HandleToolTipRequest(ToolTipRequestEventArgs e)
		{
			if (SD.Debugger.IsDebuggerLoaded)
				SD.Debugger.HandleToolTipRequest(e);
		}
	}
	
	sealed class DummyDebuggerOptions : IDebuggerOptions
	{
		DummyDebuggerOptions() {}
		
		public bool EnableJustMyCode {
			get { return true; }
		}
		public bool SuppressJITOptimization {
			get { return false; }
		}
		public bool SuppressNGENOptimization {
			get { return false; }
		}
		public bool StepOverDebuggerAttributes {
			get { return false; }
		}
		public bool StepOverAllProperties {
			get { return false; }
		}
		public bool StepOverFieldAccessProperties {
			get { return false; }
		}
		public IEnumerable<string> SymbolsSearchPaths {
			get { return EmptyList<string>.Instance; }
		}
		public bool PauseOnHandledExceptions {
			get { return false; }
		}
		public IEnumerable<string> ExceptionFilterList {
			get { return EmptyList<string>.Instance; }
		}
		
		public static readonly DummyDebuggerOptions Instance = new DummyDebuggerOptions();
	}
	
	class DebuggerServiceFallback : BaseDebuggerService
	{
		Process attachedProcess = null;
		
		public override bool IsDebugging {
			get {
				return attachedProcess != null;
			}
		}
		
		public override bool IsProcessRunning {
			get {
				return IsDebugging;
			}
		}
		
		/// <inheritdoc/>
		public override bool BreakAtBeginning {
			get; set;
		}
		
		public override bool CanDebug(IProject project)
		{
			return true;
		}
		
		public override bool Supports(DebuggerFeatures feature)
		{
			switch (feature) {
				case DebuggerFeatures.Start:
				case DebuggerFeatures.StartWithoutDebugging:
				case DebuggerFeatures.Stop:
					return true;
				case DebuggerFeatures.ExecutionControl:
				case DebuggerFeatures.Stepping:
				case DebuggerFeatures.Attaching:
				case DebuggerFeatures.Detaching:
					return false;
				default:
					throw new ArgumentOutOfRangeException();
		}
		}
		
		public override void Start(ProcessStartInfo processStartInfo)
		{
			if (attachedProcess != null) {
				return;
			}
			
			OnDebugStarting(EventArgs.Empty);
			try {
				attachedProcess = new Process();
				attachedProcess.StartInfo = processStartInfo;
				attachedProcess.Exited += new EventHandler(AttachedProcessExited);
				attachedProcess.EnableRaisingEvents = true;
				attachedProcess.Start();
				OnDebugStarted(EventArgs.Empty);
			} catch (Exception) {
				// Drop the half-built Process before reporting the failure. IsDebugging is just
				// "attachedProcess != null", so leaving it set leaves the whole IDE permanently
				// believing a debug session is live: Stop() then throws ("No process is associated
				// with this object") instead of clearing it, and BaseDebuggerService's
				// SolutionClosing handler cancels every later solution close - so one failed
				// launch makes every subsequent solution open fail for the rest of the process.
				var failed = attachedProcess;
				attachedProcess = null;
				if (failed != null) {
					failed.Exited -= AttachedProcessExited;
					failed.Dispose();
				}
				OnDebugStopped(EventArgs.Empty);
				throw new ApplicationException("Can't execute \"" + processStartInfo.FileName + "\"\n");
			}
		}
		
		public override void ShowAttachDialog()
		{
		}
		
		public override void Attach(Process process)
		{
		}
		
		public override void Detach()
		{
		}
		
		void AttachedProcessExited(object sender, EventArgs e)
		{
			attachedProcess.Exited -= AttachedProcessExited;
			attachedProcess.Dispose();
			attachedProcess = null;
			SD.MainThread.InvokeAsyncAndForget(() => new Action<EventArgs>(OnDebugStopped)(EventArgs.Empty));
		}
		
		public override void StartWithoutDebugging(ProcessStartInfo processStartInfo)
		{
			WorkspaceTrust.ThrowIfDenied(TrustCapability.RunProgram);
			Process.Start(processStartInfo);
		}
		
		public override void Stop()
		{
			if (attachedProcess != null) {
				attachedProcess.Exited -= AttachedProcessExited;
				// Clear the field even when Kill() fails. The process may have exited on its own
				// (or never started), and Process.Kill() then throws InvalidOperationException
				// ("No process is associated with this object") - which used to escape before the
				// field was reset, leaving Stop() unable to ever end the session it was called to
				// end. Stopping something already stopped is success, not an error.
				try {
					attachedProcess.Kill();
				} catch (InvalidOperationException) {
				} catch (System.ComponentModel.Win32Exception) {
				}
				attachedProcess.Dispose();
				attachedProcess = null;
			}
		}
		
		// ExecutionControl:
		
		public override void Break()
		{
			throw new NotSupportedException();
		}
		
		public override void Continue()
		{
			throw new NotSupportedException();
		}
		// Stepping:
		
		public override void StepInto()
		{
			throw new NotSupportedException();
		}
		
		public override void StepOver()
		{
			throw new NotSupportedException();
		}
		
		public override void StepOut()
		{
			throw new NotSupportedException();
		}
		
		public override void HandleToolTipRequest(ToolTipRequestEventArgs e)
		{
		}
		
		public override bool SetInstructionPointer(string filename, int line, int column, bool dryRun)
		{
			return false;
		}
		
		public override void Dispose()
		{
			Stop();
			base.Dispose();
		}
		
		public override bool IsAttached {
			get {
				return false;
			}
		}
		
		public override void RemoveCurrentLineMarker()
		{
		}
		
		public override void ToggleBreakpointAt(ITextEditor editor, int lineNumber)
		{
		}
	}
}
