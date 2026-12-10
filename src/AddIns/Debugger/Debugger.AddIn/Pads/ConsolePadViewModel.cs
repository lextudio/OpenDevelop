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
using System.Linq;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Services;
using ICSharpCode.ILSpy.ViewModels;
using Debugger.AddIn.Pads.Controls;
using Debugger.AddIn.Service.Dap;

namespace ICSharpCode.SharpDevelop.Gui.Pads
{
	/// <summary>
	/// Modern (doc/technotes/ilspy.md "Legacy Pad migration", 2026-08-09) replacement for the
	/// legacy AddInTree-registered <see cref="ConsolePad"/> (AddInTree pad id "ConsolePad").
	/// Not a MEF part - Debugger.AddIn's assembly is never scanned by <c>OpenDevelopMefHost</c>
	/// - so it is constructed with a plain <c>new</c> by the <see cref="ConsolePad"/> shim on
	/// first real use and registered with the real docking host via <c>IPaneModelHost.Add</c>.
	/// Hosts the shared <see cref="ConsolePadCore"/> (the same console body the legacy
	/// <see cref="AbstractConsolePad"/> wraps); the CommonConsole toolbar commands drive it
	/// through <see cref="IConsolePadHost"/>.
	/// </summary>
	sealed class ConsolePadViewModel : ToolPaneModel, IConsolePadHost, IEditable, IPositionable, IToolsHost
	{
		readonly ConsolePadCore core;

		public ConsolePadViewModel()
		{
			Title = ICSharpCode.Core.StringParser.Parse("${res:MainWindow.Windows.Debug.Console}");
			ContentId = "ConsolePad";
			IsVisible = false; // Matches the legacy Pad's `defaultPosition = "Bottom, Hidden"`.
			IsCloseable = true;
			LegacyPadClass = typeof(ConsolePad).FullName;
			PreferredDockSide = ICSharpCode.ILSpy.ViewModels.PreferredDockSide.Bottom;

			core = new ConsolePadCore(() => "> ", AcceptCommand, AbstractConsolePadTextEntered, BuildToolBar);
			core.UpdateToolBar();
			Content = core.Content;
			// The console doubles as the debugger's Eval window: C# input, evaluated in the active frame.
			core.SetHighlighting("C#");
		}

		/// <summary>Name of the highlighting attached to the input editor (DevFlow "od.debug.console-state").</summary>
		public string HighlightingName => core.HighlightingName;

		/// <summary>The console's whole text (DevFlow "od.debug.console-state").</summary>
		public string ConsoleText => core.Text;

		/// <summary>Whether the console wraps lines (DevFlow "od.debug.console-state").</summary>
		public bool WordWrap => core.WordWrap;

		/// <summary>Whether the toolbar's word wrap button, its only check box, is checked (DevFlow "od.debug.console-state").</summary>
		public bool? IsWordWrapButtonChecked => core.Panel.Children.OfType<ToolBar>().Single().Items.OfType<CheckBox>().Single().IsChecked;

		/// <summary>Runs <paramref name="code"/> exactly as an entered command and returns when it has finished.</summary>
		public System.Threading.Tasks.Task EvaluateForTestAsync(string code) => EvaluateAsync(code);

		ToolBar BuildToolBar(ConsoleControl console)
		{
			return ToolBarService.CreateToolBar(console, this, "/SharpDevelop/Pads/CommonConsole/ToolBar");
		}

		bool AcceptCommand(string command)
		{
			if (!string.IsNullOrEmpty(command)) {
				EvaluateAsync(command).FireAndForget();
			}
			return true;
		}

		async System.Threading.Tasks.Task EvaluateAsync(string code)
		{
			if (ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.BrowserFocused && ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current is ICSharpCode.SharpDevelop.Debugging.IExternalDebugSession { IsPaused: true } external
				&& external is ICSharpCode.SharpDevelop.Debugging.IExternalDebugInspection inspection) {
				var frame = ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.SelectedFrameId ?? inspection.GetStackFrames().FirstOrDefault()?.Id;
				if (frame == null) { core.Append(Environment.NewLine + "No call frame is available"); return; }
				var pauseVersion = inspection.PauseVersion;
				try {
					var value = await inspection.EvaluateAsync(frame, code, default).ConfigureAwait(true);
					if (!ReferenceEquals(external, ICSharpCode.SharpDevelop.Debugging.ExternalDebugSessions.Current) || !external.IsPaused || inspection.PauseVersion != pauseVersion) return;
					core.Append(Environment.NewLine + value.Value);
				} catch (Exception ex) { core.Append(Environment.NewLine + ex.Message); }
				return;
			}
			var session = WindowsDebugger.CurrentSession;
			if (session == null) {
				core.Append(Environment.NewLine + "No process is being debugged");
				return;
			}
			if (!session.IsPaused) {
				core.Append(Environment.NewLine + "The process is running");
				return;
			}

			try {
				var result = await WindowsDebugger.EvaluateAsync(code, "repl").ConfigureAwait(true);
				if (!string.IsNullOrEmpty(result.Value)) {
					core.Append(Environment.NewLine + result.Value);
				}
			} catch (DapEvaluationException ex) {
				core.Append(Environment.NewLine + ex.Message);
			}
		}

		async void AbstractConsolePadTextEntered(TextCompositionEventArgs e)
		{
			if (e.Text != ".")
				return;
			await ShowDotCompletionAsync().ConfigureAwait(true);
		}

		/// <summary>What typing '.' in the console does: complete the command text in the context frame.</summary>
		async System.Threading.Tasks.Task ShowDotCompletionAsync()
		{
			try {
				var frame = await WindowsDebugger.GetCompletionContextFrameAsync().ConfigureAwait(true);
				if (frame == null)
					return;
				await DebuggerDotCompletion.ShowCompletionAsync(core.Console.TextEditor, () => core.Console.CommandText,
					new FileName(frame.FilePath), frame.Line).ConfigureAwait(true);
			} catch (Exception ex) {
				// Reached from an async void handler: nothing above can observe a failure.
				LoggingService.Warn("Debugger: dot-completion in the console failed", ex);
			}
		}

		/// <summary>
		/// Types <paramref name="expression"/> (ending in '.') into the console and runs the very path
		/// typing '.' takes, then reports the completion popup the console editor now shows (and its selected item)
		/// (DevFlow "od.debug.console-type-dot").
		/// </summary>
		internal async System.Threading.Tasks.Task<(bool Shown, string Selected)> TypeDotForTestAsync(string expression)
		{
			core.Console.CommandText = expression;
			await ShowDotCompletionAsync().ConfigureAwait(true);
			var window = core.Console.TextEditor.ActiveCompletionWindow;
			string selected = window?.SelectedItem?.Text;
			window?.Close();
			return (window != null, selected);
		}

		/// <summary>
		/// Completions for <paramref name="expression"/> in the context of
		/// <see cref="WindowsDebugger.GetCompletionContextFrameAsync"/> (DevFlow
		/// "od.debug.console-completions"): the frame used and the completion result, both null when
		/// no frame with source is available.
		/// </summary>
		internal async System.Threading.Tasks.Task<(DapStackFrameInfo Frame, ICSharpCode.SharpDevelop.LanguageServices.CompletionResult Result)> GetCompletionsAsync(string expression)
		{
			var frame = await WindowsDebugger.GetCompletionContextFrameAsync().ConfigureAwait(true);
			if (frame == null)
				return (null, null);
			var result = await DebuggerDotCompletion.GetCompletionsAsync(new FileName(frame.FilePath), frame.Line, expression).ConfigureAwait(true);
			return (frame, result);
		}

		public ITextEditor TextEditor => core.TextEditor;

		public ITextSource CreateSnapshot() => core.CreateSnapshot();

		string IEditable.Text => core.Text;

		void IPositionable.JumpTo(int line, int column) => core.JumpTo(line, column);

		int IPositionable.Line => core.Line;

		int IPositionable.Column => core.Column;

		object IToolsHost.ToolsContent => null;

		void IConsolePadHost.ClearConsole() => core.ClearConsole();

		void IConsolePadHost.DeleteHistory() => core.DeleteHistory();

		bool IConsolePadHost.WordWrap {
			// The toolbar asks while the core is being constructed; the constructor updates it afterwards.
			get { return core?.WordWrap ?? false; }
			set { core.WordWrap = value; }
		}
	}
}
