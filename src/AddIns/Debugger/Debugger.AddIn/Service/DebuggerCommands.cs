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
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Gui.Pads;
using Microsoft.Win32;
using Debugger.AddIn.Breakpoints;
using ICSharpCode.SharpDevelop.Services;

namespace Debugger.AddIn
{
	/// <summary>Set Next Statement, in the text editor's context menu while paused.</summary>
	[Contribution]
	public sealed class SetCurrentStatementCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.SetCurrentStatement}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Icon = "Icons.16x16.Debug.StepInto",
			Order = 10,
			VisibleWhen = DebuggerExtension.Paused,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync<Task>(RunAsync).Unwrap();

		static Task RunAsync()
		{
			ITextEditor textEditor = SD.GetActiveViewContentService<ITextEditor>();
			
			if (textEditor == null || WindowsDebugger.Instance is not { } debugger)
				return Task.CompletedTask;
			
			return debugger.SetInstructionPointerAsync(textEditor.FileName, textEditor.Caret.Line, textEditor.Caret.Column, false);
		}
	}

	/// <summary>
	/// Show Next Statement: back to the statement the current thread runs next, from another frame, thread view or document, as
	/// when the program stopped (the innermost frame in the user's code).
	/// </summary>
	[Contribution]
	public sealed class ShowNextStatementCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ShowNextStatement}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(156),
				CommandPlacement.KnownPlacements.TextEditorContextMenu,
			],
			Order = 9,
			VisibleWhen = DebuggerExtension.Paused,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				if (WindowsDebugger.CurrentSession is { IsPaused: true } && WindowsDebugger.CurrentThread is { } thread)
					WindowsDebugger.SwitchToThreadAsync(thread).FireAndForget();
			});
	}

	/// <summary>Restart the current debug session (relaunch or re-attach), like VS's Ctrl+Shift+F5.</summary>
	[Contribution]
	public sealed class RestartDebuggerCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Restart}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Icon = "Icons.16x16.Debug.Restart",
			Order = 20,
			VisibleWhen = DebuggerExtension.Debugging,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "F5"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			if (SD.Debugger is ICSharpCode.SharpDevelop.Services.WindowsDebugger windowsDebugger)
				windowsDebugger.RestartAsync().FireAndForget();
		}
	}

	/// <summary>Debug &gt; Pause on handled Exceptions: the same setting as in Tools &gt; Options &gt; Debugging.</summary>
	[Contribution]
	public sealed class PauseOnHandledExceptionsCommand : MainThreadToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Dialog.Options.IDEOptions.Debugging.PauseOnHandledExceptions}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(190)],
			ItemId = "PauseOnHandledExceptions",
		};

		public override bool GetIsChecked(object owner) => DebuggingOptions.Instance.PauseOnHandledExceptions;

		protected override void SetIsChecked(object owner, bool value) => DebuggingOptions.Instance.PauseOnHandledExceptions = value;
	}

	/// <summary>Run to Cursor: continue until the caret line is reached, using a temporary
	/// breakpoint that is removed once the debugger next stops (like VS's Ctrl+F10).</summary>
	[Contribution]
	public sealed class RunToCursorCommand : Command
	{
		static ITextEditor runToCursorEditor;
		static int runToCursorLine;
		static bool runToCursorAdded;
		static bool runToCursorForced;

		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.RunToCursor}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Icon = "Icons.16x16.Debug.StepInto",
			Order = 20,
			VisibleWhen = DebuggerExtension.Debugging,
			Shortcut = new CommandShortcut(ModifierKey.Control, "F10"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			if (editor != null)
				RunTo(editor, editor.Caret.Line);
		}

		/// <summary>
		/// Continues until <paramref name="line"/> of <paramref name="editor"/> is reached (Run to Cursor, Run to Click). Forced, it
		/// goes on past the other breakpoints on the way; anything else that stops the program (an exception, Break All) still does.
		/// </summary>
		internal static void RunTo(ITextEditor editor, int line, bool force = false)
		{
			if (editor == null || SD.Debugger == null || !SD.Debugger.IsDebugging)
				return;

			ClearRunToCursor();
			runToCursorEditor = editor;
			runToCursorLine = line;
			runToCursorForced = force;
			bool alreadySet = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>()
				.Any(b => b.FileName == editor.FileName && b.LineNumber == runToCursorLine);
			if (!alreadySet) {
				// Without a breakpoint there the program would run on past the cursor
				if (!BreakpointUtil.CheckCanSetBreakpoint(editor, runToCursorLine)) {
					runToCursorEditor = null;
					return;
				}
				SD.Debugger.ToggleBreakpointAt(editor, runToCursorLine); // adds and syncs with the adapter
				runToCursorAdded = true;
			}
			SD.Debugger.IsProcessRunningChanged += OnRunToCursorProcessRunningChanged;
			SD.Debugger.Continue();
		}

		static void OnRunToCursorProcessRunningChanged(object sender, EventArgs e)
		{
			if (SD.Debugger == null || SD.Debugger.IsProcessRunning)
				return;
			// The program can stop again before the notice that it went on is handled. Where it stopped is not known then, and
			// taking that for another breakpoint would send it on past the cursor; the stop is announced once its place is known.
			if (SD.Debugger.IsDebugging && WindowsDebugger.CurrentTarget is { IsStopped: false })
				return;
			if (runToCursorForced && WindowsDebugger.CurrentTarget is { } target && IsOtherBreakpoint(target)) {
				// Not yet there: on, once this change is over
				SD.MainThread.InvokeAsyncAndForget(() => {
					if (runToCursorEditor != null && SD.Debugger.IsDebugging && !SD.Debugger.IsProcessRunning)
						SD.Debugger.Continue();
				});
				return;
			}
			ClearRunToCursor();
		}

		/// <summary>A stop at a breakpoint that is not the one Run to Cursor waits for.</summary>
		static bool IsOtherBreakpoint(Debugger.AddIn.Service.DebugTarget target)
			=> target.StopReason?.Contains("breakpoint", StringComparison.OrdinalIgnoreCase) == true
				&& !(target.Frame is { } frame && frame.Line == runToCursorLine && runToCursorEditor != null
					&& FileUtility.IsEqualFileName(frame.FilePath, runToCursorEditor.FileName.ToString()));

		static void ClearRunToCursor()
		{
			if (SD.Debugger != null)
				SD.Debugger.IsProcessRunningChanged -= OnRunToCursorProcessRunningChanged;
			if (runToCursorAdded && runToCursorEditor != null && SD.Debugger != null) {
				SD.Debugger.ToggleBreakpointAt(runToCursorEditor, runToCursorLine); // removes and syncs
				runToCursorAdded = false;
			}
			runToCursorEditor = null;
			runToCursorForced = false;
		}
	}

	/// <summary>Force Run to Cursor: Run to Cursor that goes on past the breakpoints on the way.</summary>
	[Contribution]
	public sealed class ForceRunToCursorCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ForceRunToCursor}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 21,
			VisibleWhen = DebuggerExtension.Debugging,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Alt, "F10"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
				if (editor != null)
					RunToCursorCommand.RunTo(editor, editor.Caret.Line, force: true);
			});
	}

	/// <summary>
	/// The project's context menu: Debug &gt; Start New Instance and Step Into New Instance. The project is built as F5 builds it,
	/// then debugged beside the programs being debugged already; Step Into stops it at its first line.
	/// </summary>
	public abstract class NewInstanceCommand : Command
	{
		protected abstract bool StepInto { get; }

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				if (SD.ProjectService.CurrentProject is { } project)
					StartAsync(project, StepInto).FireAndForget();
			});

		internal static async Task StartAsync(ICSharpCode.SharpDevelop.Project.IProject project, bool stepInto)
		{
			if (ICSharpCode.SharpDevelop.Project.BuildOptions.BuildOnExecute != ICSharpCode.SharpDevelop.Project.BuildDetection.DoNotBuild) {
				var options = new ICSharpCode.SharpDevelop.Project.BuildOptions(ICSharpCode.SharpDevelop.Project.BuildTarget.Build) {
					BuildDetection = ICSharpCode.SharpDevelop.Project.BuildOptions.BuildOnExecute
				};
				var result = await SD.BuildService.BuildAsync(project, options);
				if (result.Result != ICSharpCode.SharpDevelop.Project.BuildResultCode.Success)
					return;
			}
			if (stepInto)
				SD.Debugger.BreakAtBeginning = true;
			// Part of a run, it joins the programs being debugged instead of being refused
			using var run = ICSharpCode.SharpDevelop.Project.StartupRun.Begin();
			project.Start(true);
		}
	}

	[Contribution]
	public sealed class StartNewInstanceCommand : NewInstanceCommand
	{
		protected override bool StepInto => false;

		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.StartNewInstance}") {
			Placements = [ICSharpCode.SharpDevelop.Extensibility.ShellPlacements.ProjectBrowserContextMenuProjectActions.WithPriority(25)],
			VisibleWhen = ICSharpCode.SharpDevelop.Extensibility.ShellExtension.ProjectHasProgram,
			Icon = "Icons.16x16.RunProgramIcon",
		};
	}

	[Contribution]
	public sealed class StepIntoNewInstanceCommand : NewInstanceCommand
	{
		protected override bool StepInto => true;

		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.StepIntoNewInstance}") {
			Placements = [ICSharpCode.SharpDevelop.Extensibility.ShellPlacements.ProjectBrowserContextMenuProjectActions.WithPriority(26)],
			VisibleWhen = ICSharpCode.SharpDevelop.Extensibility.ShellExtension.ProjectHasProgram,
			Icon = "Icons.16x16.Debug.StepInto",
		};
	}

	/// <summary>Debug &gt; Reattach to Process: the process last attached to, again.</summary>
	[Contribution]
	public sealed class ReattachToProcessCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ReattachToProcess}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(81)],
			Shortcut = new CommandShortcut(ModifierKey.Shift | ModifierKey.Alt, "P"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => (SD.Debugger as WindowsDebugger)?.Reattach());
	}
	
	/// <summary>Insert a logpoint at the caret: a breakpoint that logs a message and continues.</summary>
	[Contribution]
	public sealed class InsertLogpointCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.InsertLogpoint}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 30,
			SeparatorBefore = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run() => BreakpointUtil.ChangeBreakpointAtCaret(bookmark => {
			if (string.IsNullOrEmpty(bookmark.LogMessage))
				bookmark.LogMessage = "logpoint hit";
		});
	}

	/// <summary>Insert a snapshot point at the caret: a breakpoint that records the variables and continues.</summary>
	[Contribution]
	public sealed class InsertSnapshotPointCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.InsertSnapshotPoint}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 31,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => BreakpointUtil.ChangeBreakpointAtCaret(bookmark => bookmark.TakesSnapshot = true));
	}

	/// <summary>Insert a temporary breakpoint at the caret: one that is removed once it stops the program.</summary>
	[Contribution]
	public sealed class InsertTemporaryBreakpointCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.InsertTemporaryBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 32,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => BreakpointUtil.ChangeBreakpointAtCaret(bookmark => bookmark.IsTemporary = true));
	}

	/// <summary>Writes the breakpoints to a JSON file (<see cref="BreakpointFile"/>).</summary>
	[Contribution]
	public sealed class ExportBreakpointsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ExportBreakpoints}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar],
			Icon = "Icons.16x16.SaveIcon",
			Order = 40,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				var dialog = new SaveFileDialog {
					Filter = StringParser.Parse("${res:MainWindow.Windows.Debug.BreakpointFiles}|*.json"),
					FileName = "breakpoints.json",
					InitialDirectory = SD.ProjectService.CurrentSolution?.Directory?.ToString(),
				};
				if (dialog.ShowDialog() == true)
					BreakpointFile.Export(dialog.FileName);
			});
	}

	/// <summary>Adds the breakpoints of a JSON file (<see cref="BreakpointFile"/>) to the solution's.</summary>
	[Contribution]
	public sealed class ImportBreakpointsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ImportBreakpoints}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar],
			Icon = "Icons.16x16.OpenFileIcon",
			Order = 41,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				var dialog = new OpenFileDialog {
					Filter = StringParser.Parse("${res:MainWindow.Windows.Debug.BreakpointFiles}|*.json|${res:SharpDevelop.FileFilter.AllFiles}|*.*"),
					InitialDirectory = SD.ProjectService.CurrentSolution?.Directory?.ToString(),
				};
				if (dialog.ShowDialog() != true)
					return;
				try {
					BreakpointFile.Import(dialog.FileName);
				} catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException) {
					SD.MessageService.ShowError(ex.Message);
				}
			});
	}

	public static class BreakpointUtil
	{
		/// <summary>Changes the breakpoint on the caret's line, which gets one if it has none, also in a program being debugged.</summary>
		internal static void ChangeBreakpointAtCaret(Action<BreakpointBookmark> change)
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null)
				return;

			var bookmark = BreakpointUtil.BreakpointsOnCaret.FirstOrDefault();
			if (bookmark == null) {
				if (!BreakpointUtil.CheckCanSetBreakpoint(editor, editor.Caret.Line))
					return;
				bookmark = new BreakpointBookmark();
				SD.BookmarkManager.AddMark(bookmark, editor.Document, editor.Caret.Line);
			}
			change(bookmark);
			if (SD.Debugger is ICSharpCode.SharpDevelop.Services.WindowsDebugger windowsDebugger && windowsDebugger.IsDebugging)
				windowsDebugger.SyncBreakpointsForFileAsync(editor.FileName.ToString()).FireAndForget();
		}

		/// <summary>Enables or disables the breakpoints, also in a program being debugged.</summary>
		public static void SetEnabled(IEnumerable<BreakpointBookmark> breakpoints, bool enabled)
		{
			var all = breakpoints.ToList();
			foreach (var bp in all)
				bp.IsEnabled = enabled;
			Changed(all);
		}

		/// <summary>Deletes every breakpoint, function breakpoints included, also in a program being debugged.</summary>
		public static void DeleteAll()
		{
			var all = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().ToList();
			foreach (var bp in all)
				SD.BookmarkManager.RemoveMark(bp);
			Changed(all);
			FunctionBreakpoints.RemoveAll();
		}

		static void Changed(IEnumerable<BreakpointBookmark> breakpoints)
		{
			// A program being debugged is sent the breakpoints of a file at once.
			foreach (var file in breakpoints.Where(b => b.FileName != null).GroupBy(b => b.FileName))
				ICSharpCode.SharpDevelop.Services.WindowsDebugger.BreakpointsChanged(file.Key, file.First().LineNumber);
		}

		/// <summary>Whether a new breakpoint can go on the line; says why not in the status bar.</summary>
		public static bool CheckCanSetBreakpoint(ITextEditor editor, int lineNumber)
		{
			var document = editor.Document;
			if (lineNumber >= 1 && lineNumber <= document.LineCount
			    && BreakpointStatementLocator.CanHoldBreakpoint(editor.FileName?.ToString(), document.GetText(document.GetLineByNumber(lineNumber)))) {
				return true;
			}
			SD.StatusBar.SetMessage(StringParser.Parse("${res:MainWindow.Windows.Debug.NoBreakpointHere}"));
			return false;
		}

		public static IEnumerable<BreakpointBookmark> BreakpointsOnCaret {
			get {
				ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
				if (editor == null)
					return new BreakpointBookmark[0];
				
				return SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().Where(bp => bp.FileName == editor.FileName && bp.LineNumber == editor.Caret.Line);
			}
		}
	}
	
	/// <summary>Asks for a method name and sets a breakpoint on that method (DAP function breakpoint).</summary>
	[Contribution]
	public sealed class NewFunctionBreakpointCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.NewFunctionBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar, CommandPlacement.KnownPlacements.DebugMenu],
			Icon = "Icons.16x16.NewMethod",
			Order = 5,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string name = await SD.MessageService.ShowInputBoxAsync("${res:MainWindow.Windows.Debug.NewFunctionBreakpoint}",
				"${res:MainWindow.Windows.Debug.NewFunctionBreakpoint.Prompt}", string.Empty).ConfigureAwait(false);
			if (string.IsNullOrWhiteSpace(name))
				return;
			await DebuggerExtension.OnMainThread(() => FunctionBreakpoints.Add(name));
		}
	}

	/// <summary>Enables every breakpoint.</summary>
	[Contribution]
	public sealed class EnableAllBreakpointsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Conditional.Breakpoints.EnableBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar],
			Icon = "Icons.16x16.Debug.EnableAllBreakpoints",
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			BreakpointUtil.SetEnabled(SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>(), true);
			FunctionBreakpoints.SetEnabled(true);
		}
	}

	/// <summary>Disables every breakpoint.</summary>
	[Contribution]
	public sealed class DisableAllBreakpointsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Conditional.Breakpoints.DisableBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar],
			Icon = "Icons.16x16.Debug.DisableAllBreakpoints",
			Order = 20,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			BreakpointUtil.SetEnabled(SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>(), false);
			FunctionBreakpoints.SetEnabled(false);
		}
	}

	/// <summary>Deletes every breakpoint.</summary>
	[Contribution]
	public sealed class DeleteAllBreakpointsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.DeleteAllBreakpoints}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar],
			Icon = "Icons.16x16.Debug.DeleteAllBreakpoints",
			Order = 30,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			BreakpointUtil.DeleteAll();
		}
	}

	/// <summary>Debug &gt; Clear All DataTips: unpins every pinned data tip of the solution.</summary>
	[Contribution]
	public sealed class ClearAllDataTipsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.ClearAllDataTips}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Order = 31,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Debugger.AddIn.Tooltips.PinnedDataTips.RemoveAll);
	}

	/// <summary>Toggles the Call Stack pad's "Show External Code" (VS-like): hides frames the
	/// adapter marks as external until enabled.</summary>
	[Contribution]
	public sealed class ToggleShowExternalCodeCommand : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.CallStack.ShowExternalCode}") {
			Placements = [DebuggerExtension.CallStackMenu],
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			CallStackPadViewModel.ShowExternalCodeChanged += OnShowExternalCodeChanged;
			IsChecked = CallStackPadViewModel.ShowExternalCode;
			return Task.CompletedTask;
		}

		void OnShowExternalCodeChanged(object sender, EventArgs e) => IsChecked = CallStackPadViewModel.ShowExternalCode;

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(() => {
				CallStackPadViewModel.ShowExternalCode = !CallStackPadViewModel.ShowExternalCode;
				ICSharpCode.SharpDevelop.Services.WindowsDebugger.RefreshPads();
			});

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				CallStackPadViewModel.ShowExternalCodeChanged -= OnShowExternalCodeChanged;
			base.Dispose(isDisposing);
		}
	}

	[Contribution]
	public sealed class EnableBreakpointMenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Conditional.Breakpoints.EnableBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 60,
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Debugger.BreakpointAtCaret, "^disabled$"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			BreakpointUtil.SetEnabled(BreakpointUtil.BreakpointsOnCaret, true);
		}
	}
	
	[Contribution]
	public sealed class DisableBreakpointMenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.Conditional.Breakpoints.DisableBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu],
			Order = 50,
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Debugger.BreakpointAtCaret, "^enabled$"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			BreakpointUtil.SetEnabled(BreakpointUtil.BreakpointsOnCaret, false);
		}
	}
	
	/// <summary>Debug &gt; Debug Memory Dump: asks for a dump and opens it in the debugger.</summary>
	[Contribution]
	public sealed class DebugMemoryDumpCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.DebugMemoryDump}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Order = 11,
			EnabledWhen = DebuggerExtension.NotDebugging,
			InsertBefore = "ExecutionControlSeparator",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			// A core file of Linux or macOS often has no extension, or a number for one
			var dialog = new OpenFileDialog {
				Filter = StringParser.Parse("${res:AddIns.Profiler.FileFilter.Dump}|*.dmp;*.mdmp;*.hdmp|${res:SharpDevelop.FileFilter.AllFiles}|*.*"),
				RestoreDirectory = true
			};
			if (dialog.ShowDialog() == true && SD.Debugger is WindowsDebugger debugger)
				debugger.OpenDumpAsync(dialog.FileName).FireAndForget();
		}
	}

	/// <summary>Debug &gt; Save Dump As: a dump of the current program, for Debug Memory Dump later or elsewhere.</summary>
	[Contribution]
	public sealed class SaveDumpCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.SaveDumpAs}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Order = 12,
			EnabledWhen = DebuggerExtension.Debugging,
			InsertBefore = "ExecutionControlSeparator",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		static void Run()
		{
			if (SD.Debugger is not WindowsDebugger debugger || WindowsDebugger.CurrentTarget is not { } target)
				return;
			var dialog = new SaveFileDialog {
				Filter = StringParser.Parse("${res:AddIns.Profiler.FileFilter.Dump}|*.dmp"),
				FileName = target.Name + ".dmp",
				RestoreDirectory = true
			};
			if (dialog.ShowDialog() != true)
				return;
			string path = dialog.FileName;
			RunAsync().FireAndForget();

			async Task RunAsync()
			{
				try {
					await debugger.SaveDumpAsync(path);
				} catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Diagnostics.NETCore.Client.ServerNotAvailableException
						or Microsoft.Diagnostics.NETCore.Client.ServerErrorException or UnauthorizedAccessException) {
					await SD.JoinableTaskFactory.SwitchToMainThreadAsync();
					SD.MessageService.ShowError(StringParser.Parse("${res:MainWindow.Windows.Debug.SaveDumpAs.Failed}") + "\n" + ex.Message);
				}
			}
		}
	}

	/// <summary>Debug &gt; Debug Executable: asks for an executable and debugs it.</summary>
	[Contribution]
	public sealed class DebugExecutableMenuCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.Debug.DebugExecutable}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
			Order = 10,
			EnabledWhen = DebuggerExtension.NotDebugging,
			InsertBefore = "ExecutionControlSeparator",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DebuggerExtension.OnMainThread(Run);

		/// <summary>
		/// The debugger takes the program or its .dll. Only on Windows does the program have an extension, so elsewhere the .dll
		/// comes first and the program itself is among all files.
		/// </summary>
		internal static string FileFilter =>
			(OperatingSystem.IsWindows() ? ".NET executable|*.exe;*.dll|" : ".NET executable|*.dll;*.exe|")
			+ StringParser.Parse("${res:SharpDevelop.FileFilter.AllFiles}|*.*");

		internal static void Run()
		{
			if (DebuggingOptions.Instance.AskForArguments) {
				var window = new ExecuteProcessWindow { Owner = SD.Workbench.MainWindow };
				if (window.ShowDialog() == true) {
					string fileName = window.SelectedExecutable;
					
					// execute the process
					StartExecutable(fileName, window.WorkingDirectory, window.Arguments);
				}
			} else {
				OpenFileDialog dialog = new OpenFileDialog() {
					Filter = FileFilter,
					RestoreDirectory = true
				};
				if (dialog.ShowDialog() == true) {
					string fileName = dialog.FileName;
					// execute the process
					StartExecutable(fileName);
				}
			}
		}
		
		static void StartExecutable(string fileName, string workingDirectory = null, string arguments = null)
		{
			SD.Debugger.BreakAtBeginning = DebuggingOptions.Instance.BreakAtBeginning;
			SD.Debugger.Start(new ProcessStartInfo {
			                      	FileName = fileName,
			                      	WorkingDirectory = workingDirectory ?? Path.GetDirectoryName(fileName),
			                      	Arguments = arguments
			                      });
		}
	}
}
