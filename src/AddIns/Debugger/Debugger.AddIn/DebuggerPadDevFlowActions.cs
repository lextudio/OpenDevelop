using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.Pads;
using ICSharpCode.SharpDevelop.Services;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace Debugger.AddIn
{
	/// <summary>What integration tests read from the debugger's tool windows.</summary>
	[DevFlowUIThread]
	public static class DebuggerPadDevFlowActions
	{
		[DevFlowAction("od.debug.select-process", Description = "Make the debugger windows and commands follow a program being debugged (its process id), as a double click there does")]
		public static string SelectProcess(int processId)
		{
			var target = WindowsDebugger.Targets.FirstOrDefault(t => t.ProcessId == processId);
			if (target != null)
				WindowsDebugger.Instance.SelectTarget(target);
			return JsonSerializer.Serialize(new { success = target != null, current = WindowsDebugger.CurrentTarget?.ProcessId });
		}

		[DevFlowAction("od.debug.targets", Description = "The programs being debugged: process id, name, whether stopped, whether it stands still only because another one stopped (Break All Processes), and which is current")]
		public static string Targets()
			=> JsonSerializer.Serialize(new {
				success = true, current = WindowsDebugger.CurrentTarget?.ProcessId,
				targets = WindowsDebugger.Targets.Select(t => new { processId = t.ProcessId, name = t.Name, stopped = t.Session.IsPaused, pausedWithOthers = t.PausedWithOthers, ended = t.HasEnded, reason = t.StopReason, line = t.Frame?.Line }).ToArray(),
			});

		[DevFlowAction("od.debug.save-dump", Description = "Debug > Save Dump As with the file already chosen; returns once it is written, with its size")]
		public static async Task<string> SaveDumpAsync(string path)
		{
			try {
				await WindowsDebugger.Instance.SaveDumpAsync(path);
				return JsonSerializer.Serialize(new { success = true, bytes = new System.IO.FileInfo(path).Length });
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.GetType().Name + ": " + ex.Message });
			}
		}

		[DevFlowAction("od.debug.reattach", Description = "Debug > Reattach to Process. command: state (the process last attached to and the running ones it may mean), run")]
		public static string Reattach(string command = "state")
		{
			if (command == "run")
				WindowsDebugger.Instance.Reattach();
			var last = WindowsDebugger.LastAttach;
			return JsonSerializer.Serialize(new { success = true, name = last?.Name, path = last?.Path, candidates = WindowsDebugger.Instance.FindReattachCandidates() });
		}

		[DevFlowAction("od.debug.run-to-cursor", Description = "Run to Cursor (force: Force Run to Cursor) to a line of the active editor, as the editor's context menu does; returns where the program stopped")]
		public static async Task<string> RunToCursorAsync(int line, bool force = false, int timeoutSeconds = 30)
		{
			var editor = SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>();
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No editor is active." });
			if (WindowsDebugger.CurrentTarget is not { } started)
				return JsonSerializer.Serialize(new { success = false, error = "Nothing is being debugged." });
			// The stop it reports must come after the program went on, and its place be known: until then the target shows the last one
			bool resumed = false;
			Action onContinued = () => resumed = true;
			started.Session.Continued += onContinued;
			try {
				RunToCursorCommand.RunTo(editor, line, force);
				var waited = System.Diagnostics.Stopwatch.StartNew();
				// Forced, it may stop and go on again on the way
				while (waited.Elapsed < TimeSpan.FromSeconds(timeoutSeconds)) {
					await Task.Delay(200);
					if (resumed && WindowsDebugger.CurrentTarget is { IsStopped: true } target && target.Session.IsPaused && target.Frame != null
						&& (!force || target.Frame.Line == line || target.StopReason?.Contains("breakpoint", StringComparison.OrdinalIgnoreCase) != true))
						return JsonSerializer.Serialize(new { success = true, line = target.Frame.Line, reason = target.StopReason });
					if (!SD.Debugger.IsDebugging)
						break;
				}
			} finally {
				started.Session.Continued -= onContinued;
			}
			return JsonSerializer.Serialize(new { success = false, error = "It did not stop in time.", debugging = SD.Debugger.IsDebugging });
		}

		[DevFlowAction("od.debug.new-instance", Description = "A project's (its file) context menu Debug > Start New Instance, or Step Into New Instance with stepInto")]
		public static string NewInstance(string projectPath, bool stepInto = false)
		{
			var project = SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => string.Equals(p.FileName?.ToString(), projectPath, StringComparison.OrdinalIgnoreCase));
			if (project == null)
				return JsonSerializer.Serialize(new { success = false, error = "No project " + projectPath });
			NewInstanceCommand.StartAsync(project, stepInto).FireAndForget();
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.debug.open-dump", Description = "Debug > Debug Memory Dump with the file already chosen; returns once the session is stopped in the dump or has ended")]
		public static async Task<string> OpenDumpAsync(string path)
		{
			await WindowsDebugger.Instance.OpenDumpAsync(path);
			for (int i = 0; i < 100 && WindowsDebugger.CurrentTarget is { Frame: null }; i++)
				await Task.Delay(200);
			if (WindowsDebugger.CurrentTarget is not { Frame: null } target)
				return JsonSerializer.Serialize(new { success = WindowsDebugger.CurrentTarget != null });
			// Says whether the wrong thread was shown or no stack could be read
			var threads = new List<object>();
			foreach (var thread in await target.Session.GetThreadsAsync())
				threads.Add(new { thread.Id, thread.Name, shown = thread.Id == target.Thread?.Id, frames = (await target.Session.GetStackFramesAsync(thread.Id)).Select(f => f.Name).ToArray() });
			return JsonSerializer.Serialize(new { success = false, stopped = target.IsStopped, threads });
		}

		[DevFlowAction("od.debug.process-list", Description = "The Debug toolbar's list of programs being debugged: whether it is visible, its entries and the selected one; with a process id, that entry is chosen first as a click does")]
		public static string ProcessList(int processId = 0)
		{
			if (ProcessComboBox.Shown is not { } list)
				return JsonSerializer.Serialize(new { found = false });
			if (processId != 0)
				list.SelectedItem = list.Items.OfType<ProcessItem>().FirstOrDefault(i => i.Target.ProcessId == processId);
			return JsonSerializer.Serialize(new {
				found = true, visible = list.IsVisible, items = list.Items.OfType<ProcessItem>().Select(i => i.Label).ToArray(),
				selected = (list.SelectedItem as ProcessItem)?.Target.ProcessId,
			});
		}

		[DevFlowAction("od.debug.location-bar", Description = "The Debug toolbar's thread and stack frame lists (Visual Studio's Debug Location): whether each is shown (on the tool bar or in its overflow), its entries and the selected one, read again first; with a thread id or a frame index (0 the innermost; -1 leaves it), that entry is chosen as a click does, and the lists are read once the choice has taken effect")]
		public static async Task<string> LocationBarAsync(int threadId = 0, int frameIndex = -1)
		{
			if (ThreadComboBox.Shown is not { } threads || StackFrameComboBox.Shown is not { } frames)
				return JsonSerializer.Serialize(new { found = false });
			await threads.RefreshAsync();
			await frames.RefreshAsync();
			if (threadId != 0) {
				threads.SelectedItem = threads.Items.OfType<ThreadChoice>().FirstOrDefault(i => i.Thread.Id == threadId);
				for (int i = 0; i < 50 && WindowsDebugger.CurrentThread?.Id != threadId; i++)
					await Task.Delay(100);
				await frames.RefreshAsync();
			}
			if (frameIndex >= 0 && frameIndex < frames.Items.Count) {
				var frame = ((FrameChoice)frames.Items[frameIndex]).Frame;
				frames.SelectedIndex = frameIndex;
				for (int i = 0; i < 50 && WindowsDebugger.CurrentStackFrame?.Id != frame.Id; i++)
					await Task.Delay(100);
			}
			await threads.RefreshAsync();
			await frames.RefreshAsync();
			return JsonSerializer.Serialize(new {
				found = true,
				threadsVisible = threads.Visibility == System.Windows.Visibility.Visible, threads = threads.Items.OfType<ThreadChoice>().Select(i => i.Label).ToArray(),
				selectedThread = (threads.SelectedItem as ThreadChoice)?.Thread.Id ?? 0,
				framesVisible = frames.Visibility == System.Windows.Visibility.Visible, frames = frames.Items.OfType<FrameChoice>().Select(i => i.Label).ToArray(),
				selectedFrame = frames.SelectedIndex,
				currentThread = WindowsDebugger.CurrentThread?.Id ?? 0,
				currentFile = WindowsDebugger.CurrentStackFrame?.FilePath, currentLine = WindowsDebugger.CurrentStackFrame?.Line ?? 0,
			});
		}

		[DevFlowAction("od.debug.variable-search", Description = "The search box of a variable window (pad: locals, autos or watch): opens it, types text, sets the search depth when depth > 0, and presses Enter (forward) or Shift+Enter, as the user does; returns the selected row's name, value and path, and what the bar then says")]
		public static async Task<string> VariableSearchAsync(string pad, string text, bool forward = true, int depth = 0)
		{
			VariableSearchBar bar = pad switch {
				"locals" => LocalVarPadViewModel.Instance.SearchBar,
				"autos" => AutosPadViewModel.Instance.SearchBar,
				"watch" => WatchPadViewModel.Instance.SearchBar,
				_ => null,
			};
			if (bar == null)
				return JsonSerializer.Serialize(new { success = false, error = "No variable window " + pad });
			// The rows come in after a stop; give them a moment, as the user would.
			await Task.Delay(300);
			bar.Open();
			if (depth > 0)
				bar.Depth = depth;
			bar.Text = text;
			var row = await bar.FindAsync(forward);
			var path = new List<string>();
			for (var node = row as ICSharpCode.ILSpyX.TreeView.SharpTreeNode; node is global::Debugger.AddIn.Pads.Controls.SharpTreeNodeAdapter adapter; node = node.Parent)
				path.Insert(0, adapter.Node.Name);
			return JsonSerializer.Serialize(new {
				success = true, found = row != null, name = row?.Node.Name, value = row?.Node.Value, path = string.Join("/", path),
				result = bar.Result, depth = bar.Depth,
			});
		}

		[DevFlowAction("od.debug.stack-trace-explorer", Description = "The Stack Trace Explorer window: with text, pastes it as the user does; with open >= 0, opens that line as a double click does and returns whether code was found and the active editor's file and caret line afterwards; always lists the lines it read (frame or not, method, type, file, line)")]
		public static async Task<string> StackTraceExplorerAsync(string text = null, int open = -1)
		{
			var explorer = StackTraceExplorerViewModel.Instance;
			if (text != null)
				explorer.Text = text;
			var lines = explorer.Lines;
			bool? opened = null;
			string file = null;
			int line = 0;
			if (open >= 0 && open < lines.Count) {
				opened = await explorer.OpenAsync(lines[open]);
				// The editor takes the jump a moment later.
				await Task.Delay(500);
				if (SD.GetActiveViewContentService<ICSharpCode.SharpDevelop.Editor.ITextEditor>() is { } editor) {
					file = editor.FileName?.ToString();
					line = editor.Caret.Line;
				}
			}
			return JsonSerializer.Serialize(new {
				success = true, opened, file, line, status = explorer.Status,
				lines = lines.Select(l => new { l.IsFrame, l.Method, l.TypeName, l.MethodName, l.File, l.Line }).ToArray(),
			});
		}

		[DevFlowAction("od.debug.locals-pad.set-value", Description = "Type a new value into the Locals window's value cell of a local (its name), as the user does; returns success and the value the debuggee then shows")]
		public static async Task<string> SetLocalValueAsync(string name, string value)
			=> JsonSerializer.Serialize(await LocalVarPadViewModel.Instance.SetValueAsync(name, value));

		[DevFlowAction("od.debug.locals-pad.children", Description = "Expand a row of the Locals window (path: the names it shows, joined by /, such as many/[0..99]) as the user does, and list the rows under it")]
		public static async Task<string> GetLocalChildrenAsync(string path)
			=> JsonSerializer.Serialize(await LocalVarPadViewModel.Instance.GetChildrenAsync(path));

		[DevFlowAction("od.debug.quickwatch", Description = "The QuickWatch window, a window outside the UI tree. command: state (the expression and the value), set (type value as the expression and press Reevaluate), add-watch (press Add Watch), close")]
		public static async Task<string> QuickWatch(string command = "state", string value = "")
		{
			var window = QuickWatchWindow.Current;
			if (window == null)
				return JsonSerializer.Serialize(new { success = command == "state", open = false });
			switch (command) {
				case "set":
					window.Expression = value;
					window.Reevaluate();
					break;
				case "add-watch":
					window.AddWatch();
					break;
				case "close":
					window.Close();
					return JsonSerializer.Serialize(new { success = true, open = false });
			}
			var node = window.Value;
			if (node is global::Debugger.AddIn.TreeModel.ValueNode evaluated)
				await evaluated.Evaluated;
			return JsonSerializer.Serialize(new {
				success = true, open = true, expression = window.Expression,
				value = node == null ? null : new { node.Name, node.Value, node.Type, HasChildren = node.HasChildren }
			});
		}

		[DevFlowAction("od.debug.exception-card", Description = "The exception helper card shown where the program stopped on an exception, a window outside the UI tree. command: state, details (press Show Exception Details), break-on-handled (value True/False: click its check box to that state), close")]
		public static string ExceptionCard(string command = "state", string value = "")
		{
			if (global::Debugger.AddIn.Service.ExceptionHelperCard.Current == null)
				return JsonSerializer.Serialize(new { success = command == "state", open = false });
			var box = global::Debugger.AddIn.Service.ExceptionHelperCard.BreakOnHandled;
			switch (command) {
				case "details":
					var details = global::Debugger.AddIn.Service.ExceptionHelperCard.DetailsView;
					if (details != null)
						details.Visibility = details.Visibility == System.Windows.Visibility.Visible ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
					break;
				case "break-on-handled":
					if (box == null)
						return JsonSerializer.Serialize(new { success = false, error = "The exception is unhandled: there is no Break on handled box." });
					box.IsChecked = bool.Parse(value);
					box.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					break;
				case "close":
					global::Debugger.AddIn.Service.ExceptionHelperCard.Close();
					return JsonSerializer.Serialize(new { success = true, open = false });
			}
			var exception = global::Debugger.AddIn.Service.ExceptionHelperCard.Exception;
			return JsonSerializer.Serialize(new {
				success = true, open = global::Debugger.AddIn.Service.ExceptionHelperCard.IsShown, type = global::Debugger.AddIn.Service.ExceptionHelperCard.TypeName(exception), message = exception.Message ?? exception.Description, exception.IsUnhandled, inner = exception.InnerExceptions,
				detailsShown = global::Debugger.AddIn.Service.ExceptionHelperCard.DetailsView?.Visibility == System.Windows.Visibility.Visible,
				copyText = global::Debugger.AddIn.Service.ExceptionHelperCard.Details(exception),
				breakOnHandled = box == null ? (bool?)null : box.IsChecked == true,
				filters = DebuggingOptions.Instance.ExceptionFilterList.Select(e => (e.IsActive ? "" : "!") + e.Expression).ToArray(),
			});
		}

		[DevFlowAction("od.debug.step-into-menu", Description = "The list of calls Step Into Specific shows, a window outside the UI tree: whether it is open and its entries; with an index, that entry is chosen as a click does")]
		public static string StepIntoMenu(int index = -1)
		{
			var menu = global::Debugger.AddIn.Service.StepIntoMenu.Current;
			if (menu == null)
				return JsonSerializer.Serialize(new { success = index < 0, open = false });
			var items = menu.Items.OfType<System.Windows.Controls.MenuItem>().ToList();
			if (index >= 0) {
				menu.IsOpen = false;
				items[index].RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
			}
			return JsonSerializer.Serialize(new { success = true, open = menu.IsOpen, items = items.Select(i => ((global::Debugger.AddIn.Service.Dap.DapStepInTarget)i.Tag).Label).ToArray() });
		}

		[DevFlowAction("od.debug.run-to-click", Description = "Run to Click's arrow in the active editor while paused. command: state, hover (show it on line, as the mouse over that line does, scrolling the line on screen first; reason says why none shows), click (press it)")]
		public static string RunToClick(string command = "state", int line = 0)
		{
			switch (command) {
				case "hover":
					string reason = global::Debugger.AddIn.Service.RunToClick.Hover(line);
					return JsonSerializer.Serialize(new { success = true, shown = reason == null, reason, line = global::Debugger.AddIn.Service.RunToClick.GlyphLine });
				case "click":
					if (global::Debugger.AddIn.Service.RunToClick.GlyphLine == 0)
						return JsonSerializer.Serialize(new { success = false, error = "No Run to Click arrow is shown." });
					global::Debugger.AddIn.Service.RunToClick.Press();
					return JsonSerializer.Serialize(new { success = true });
			}
			return JsonSerializer.Serialize(new {
				success = true, line = global::Debugger.AddIn.Service.RunToClick.GlyphLine,
				file = global::Debugger.AddIn.Service.RunToClick.Editor?.FileName?.ToString(),
			});
		}

		[DevFlowAction("od.debug.inline-info", Description = "What the editor shows in the stopped method: the values after its lines (line, text, whether one changed), the bubbles they are drawn in, with their colours, and the lines faded because this call will not run them any more")]
		public static string InlineInfo()
			=> JsonSerializer.Serialize(new {
				success = true, values = global::Debugger.AddIn.Service.InlineDebugInfo.Values.Select(v => new { line = v.Line, text = v.Text, changed = v.HasChanged }).ToArray(),
				bubbles = global::Debugger.AddIn.Service.InlineDebugInfo.Bubbles.Select(b => new {
					line = b.Line, text = b.Bubble.Text, kind = b.Bubble.Kind.ToString(), shown = b.Bubble.IsVisible, width = b.Bubble.ActualWidth, height = b.Bubble.ActualHeight,
					left = System.Windows.Controls.Canvas.GetLeft(b.Bubble), textColor = b.Bubble.Colors.Text.ToString(), background = b.Bubble.Colors.Background.ToString(),
				}).ToArray(),
				faded = global::Debugger.AddIn.Service.InlineDebugInfo.FadedLines.ToArray(),
			});

		[DevFlowAction("od.debug.perftip", Description = "The PerfTip at the end of the line the program stopped on: its text and line, or null and 0")]
		public static string PerfTip()
			=> JsonSerializer.Serialize(new { success = true, text = global::Debugger.AddIn.Service.PerfTip.Text, line = global::Debugger.AddIn.Service.PerfTip.Line });

		[DevFlowAction("od.debug.pinned-datatips", Description = "Pinned data tips. command: list (every pin, and what the active editor shows), pin-from-tooltip (build the data tip for expression at file:line as hovering it does, and press its pin button), unpin (press the shown tip's unpin button for expression), comment (press the shown tip's comment button for expression, type comment and press Enter; an empty one takes it away), clear (Debug > Clear All DataTips)")]
		public static async Task<string> PinnedDataTips(string command = "list", string file = "", int line = 0, string expression = "", string comment = "")
		{
			switch (command) {
				case "comment":
					var commented = global::Debugger.AddIn.Tooltips.PinnedDataTipView.Shown.FirstOrDefault(t => t.Tip.Expression == expression);
					if (commented.Edit == null)
						return JsonSerializer.Serialize(new { success = false, error = "No pinned data tip is shown for " + expression });
					commented.Edit.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					var box = global::Debugger.AddIn.Tooltips.PinnedDataTipView.CommentBox(commented.Tip);
					if (box == null)
						return JsonSerializer.Serialize(new { success = false, error = "The comment button opened no box." });
					box.Text = comment;
					global::Debugger.AddIn.Tooltips.PinnedDataTipView.CommitComment(commented.Tip, box);
					break;
				case "pin-from-tooltip":
					var tooltip = new global::Debugger.AddIn.Tooltips.DebuggerTooltipControl(new global::Debugger.AddIn.TreeModel.ValueNode(null, expression, expression)) {
						PinTarget = (file, line, expression),
					};
					tooltip.PressPin();
					break;
				case "unpin":
					var shownTip = global::Debugger.AddIn.Tooltips.PinnedDataTipView.Shown.FirstOrDefault(t => t.Tip.Expression == expression);
					if (shownTip.Unpin == null)
						return JsonSerializer.Serialize(new { success = false, error = "No pinned data tip is shown for " + expression });
					shownTip.Unpin.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					break;
				case "clear":
					global::Debugger.AddIn.Tooltips.PinnedDataTips.RemoveAll();
					break;
			}
			await global::Debugger.AddIn.Tooltips.PinnedDataTipView.UpdateAsync();
			return JsonSerializer.Serialize(new {
				success = true,
				pins = global::Debugger.AddIn.Tooltips.PinnedDataTips.All.Select(t => new { file = t.FileName, t.Line, t.Expression, value = t.LastValue, current = t.IsCurrent, t.Comment }).ToArray(),
				shown = global::Debugger.AddIn.Tooltips.PinnedDataTipView.Shown.Select(t => new { t.Tip.Expression, t.Tip.Line, t.Text, t.Comment }).ToArray(),
			});
		}

		[DevFlowAction("od.debug.context-menu", Description = "The context menu of an item of the ThreadsPad (its thread id) or the LocalVarPad (a local's name, \"local/member\" for a member), a window outside the UI tree: its entries; with an entry's text, that entry is chosen")]
		public static async Task<string> ContextMenuAsync(string padName, string item, string choose = "")
		{
			object owner;
			string path;
			if (padName == nameof(ThreadsPad)) {
				(owner, path) = await ThreadsPadViewModel.Instance.SelectForMenuAsync(int.Parse(item, System.Globalization.CultureInfo.InvariantCulture));
			} else {
				var node = await LocalVarPadViewModel.Instance.FindNodeAsync(item);
				(owner, path) = (node, node?.ContextMenuAddInTreeEntry);
			}
			if (path == null)
				return JsonSerializer.Serialize(new { success = false, items = Array.Empty<string>() });
			var entries = ICSharpCode.Core.Presentation.MenuService.CreateMenuItems(null, owner, path, "ContextMenu").OfType<System.Windows.Controls.MenuItem>().ToList();
			var chosen = entries.FirstOrDefault(e => e.Header?.ToString() == choose);
			chosen?.Command.Execute(chosen.CommandParameter);
			return JsonSerializer.Serialize(new { success = choose.Length == 0 || chosen != null, items = entries.Select(e => e.Header?.ToString()).ToArray() });
		}

		[DevFlowAction("od.debug.threads-pad.flagged-only", Description = "Check or clear Show Flagged Threads Only in the Threads window, as a click does; returns the threads it then lists")]
		public static async Task<string> ShowFlaggedThreadsOnlyAsync(bool flaggedOnly)
			=> JsonSerializer.Serialize(new { success = true, items = await ThreadsPadViewModel.Instance.ShowFlaggedOnlyAsync(flaggedOnly) });

		[DevFlowAction("od.debug.switch-thread", Description = "Double-click a thread in the Threads window; or, with a frame's text, that frame of the thread in the Parallel Stacks window")]
		public static async Task<string> SwitchThreadAsync(int threadId, string frame = "")
			=> JsonSerializer.Serialize(new { success = frame.Length == 0 ? await ThreadsPadViewModel.Instance.SwitchToAsync(threadId) : await ParallelStacksPadViewModel.Instance.OpenAsync(threadId, frame) });

		[DevFlowAction("od.debug.live-tree", Description = "The Live Visual Tree's elements, each with its depth (justMyXaml: true or false sets that filter first, empty keeps it); the window need not be shown")]
		public static async Task<string> LiveTreeAsync(string justMyXaml = "")
			=> JsonSerializer.Serialize(await LiveVisualTreeViewModel.Instance.GetSnapshotAsync(bool.TryParse(justMyXaml, out var filter) ? filter : null));

		[DevFlowAction("od.debug.live-tree-select", Description = "Select the first element of the Live Visual Tree with the given x:Name; reports its properties as the Live Property Explorer lists them")]
		public static async Task<string> LiveTreeSelectAsync(string name)
			=> JsonSerializer.Serialize(await LiveVisualTreeViewModel.Instance.SelectByNameAsync(name));

		[DevFlowAction("od.debug.live-tree-set", Description = "Set a property of the element selected in the Live Visual Tree, as typing its value in the Live Property Explorer does")]
		public static async Task<string> LiveTreeSetAsync(string property, string value)
			=> JsonSerializer.Serialize(await LiveVisualTreeViewModel.Instance.SetSelectedPropertyAsync(property, value));

		[DevFlowAction("od.debug.live-tree-type", Description = "Type a text into the value box of a property in the Live Property Explorer, without Enter and without leaving the box")]
		public static string LiveTreeType(string property, string text)
			=> JsonSerializer.Serialize(LiveVisualTreeViewModel.Instance.TypeProperty(property, text));

		[DevFlowAction("od.debug.live-tree-shown", Description = "What the Live Visual Tree and the Live Property Explorer show now, without reading the program's tree: rows with their expansion and selection, the scroll offset (scrollTo: scrolls there first), values and what is typed in their boxes")]
		public static string LiveTreeShown(string scrollTo = "")
			=> JsonSerializer.Serialize(LiveVisualTreeViewModel.Instance.GetShown(double.TryParse(scrollTo, System.Globalization.CultureInfo.InvariantCulture, out var offset) ? offset : null));

		[DevFlowAction("od.debug.live-tree-pick", Description = "Click the Live Visual Tree's button that lets the user pick an element in the running program; reports whether it picks now")]
		public static async Task<string> LiveTreePickAsync()
			=> JsonSerializer.Serialize(await LiveVisualTreeViewModel.Instance.TogglePickAsync());

		[DevFlowAction("od.debug.live-tree-open", Description = "Double-click the element selected in the Live Visual Tree: its XAML is shown in the editor")]
		public static string LiveTreeOpen()
			=> JsonSerializer.Serialize(LiveVisualTreeViewModel.Instance.OpenSelected());

		[DevFlowAction("od.debug.task-open", Description = "Double-click the first task in the Tasks window whose method name ends in the given text: an active task's thread becomes the current one, an awaiting task's await is shown in the editor")]
		public static async Task<string> OpenTaskAsync(string name)
			=> JsonSerializer.Serialize(new { success = await TasksPadViewModel.Instance.OpenAsync(name) });

		[DevFlowAction("od.debug.parallel-stacks-view", Description = "Choose the Threads or the Tasks view of the Parallel Stacks window (view: threads, tasks, or empty to only read it); reports the view")]
		public static async Task<string> ParallelStacksViewAsync(string view = "")
			=> JsonSerializer.Serialize(new { view = await ParallelStacksPadViewModel.Instance.SetViewAsync(view) });

		[DevFlowAction("od.debug.parallel-stacks-open", Description = "Double-click the line with the given text in the first box of the Parallel Stacks window that shows it")]
		public static async Task<string> ParallelStacksOpenAsync(string text)
			=> JsonSerializer.Serialize(new { success = await ParallelStacksPadViewModel.Instance.OpenLineAsync(text) });

		[DevFlowAction("od.debug.parallel-watch", Description = "The Parallel Watch window. command: add (type an expression into its box and press Enter), remove (an expression's column), open (double-click the row at index)")]
		public static async Task<string> ParallelWatchAsync(string command, string expression = "", int index = 0)
			=> JsonSerializer.Serialize(new { success = await ParallelWatchPadViewModel.Instance.InvokeAsync(command, expression, index) });

		[DevFlowAction("od.debug.disassembly", Description = "Give the Disassembly window the focus with the instruction at an address selected (none: the current one). command: focus, press-margin (as a click there does), or state, which changes nothing. Returns whether steps now go by instruction")]
		public static async Task<string> DisassemblyAsync(string command = "focus", string address = "")
			=> JsonSerializer.Serialize(new { inUse = await DisassemblyPadViewModel.Instance.InvokeAsync(command, address) });

		[DevFlowAction("od.debug.memory", Description = "Enter an address or expression in the Memory window and, when bytes are given, replace those of the first row; returns the window's message")]
		public static async Task<string> ShowMemoryAsync(string expression, string bytes = "")
			=> JsonSerializer.Serialize(new { message = await MemoryPadViewModel.Instance.EnterAsync(expression, bytes) });

		[DevFlowAction("od.debug.pad-snapshot", Description = "The current items of a debugger tool window (its class name: BreakPointsPad, CallStackPad, LoadedModulesPad, ThreadsPad, ParallelStacksPad, ParallelWatchPad, TasksPad, LocalVarPad, AutosPad, MemoryPad, RegistersPad, DisassemblyPad, SnapshotsPad or WatchPad), refreshed first; the window need not be shown")]
		public static async Task<string> GetPadSnapshotAsync(string padName)
		{
			Task<IEnumerable<object>> snapshot = padName switch {
				nameof(BreakPointsPad) => BreakPointsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(CallStackPad) => CallStackPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LoadedModulesPad) => LoadedModulesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ThreadsPad) => ThreadsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ParallelStacksPad) => ParallelStacksPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ParallelWatchPad) => ParallelWatchPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ProcessesPad) => ProcessesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(TasksPad) => TasksPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LocalVarPad) => LocalVarPadViewModel.Instance.GetSnapshotAsync(),
				nameof(MemoryPad) => MemoryPadViewModel.Instance.GetSnapshotAsync(),
				nameof(RegistersPad) => RegistersPadViewModel.Instance.GetSnapshotAsync(),
				nameof(DisassemblyPad) => DisassemblyPadViewModel.Instance.GetSnapshotAsync(),
				nameof(SnapshotsPad) => SnapshotsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(AutosPad) => AutosPadViewModel.Instance.GetSnapshotAsync(),
				nameof(WatchPad) => WatchPadViewModel.Instance.GetSnapshotAsync(),
				_ => null,
			};
			if (snapshot == null)
				return JsonSerializer.Serialize(new { found = false, padName, items = Array.Empty<object>() });
			object[] items = (await snapshot).ToArray();
			PadDescriptor pad = SD.Workbench.PadContentCollection.First(p => p.Class == typeof(WatchPad).Namespace + "." + padName);
			return JsonSerializer.Serialize(new { found = true, title = pad.Title, category = pad.Category, className = pad.Class, items });
		}
	}
}
