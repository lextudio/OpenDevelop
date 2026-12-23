using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using Debugger.AddIn.Breakpoints;
using Debugger.AddIn.Service.Dap;
using Debugger.AddIn.TreeModel;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Services;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace Debugger.AddIn
{
	/// <summary>
	/// Narrow integration-test probes for the debugger visualizer production path. These remain in
	/// the loaded add-in so they can construct the real <see cref="ValueNode"/> and execute the
	/// same <see cref="IVisualizerCommand"/> selected by <c>VisualizerPicker</c>.
	/// </summary>
	[DevFlowUIThread]
	public static class DebuggerVisualizerDevFlowActions
	{
		[DevFlowAction("od.debug.set-all-breakpoints-enabled", Description = "Enable or disable every breakpoint, resyncing with the adapter")]
		public static string SetAllBreakpointsEnabled(bool enabled)
		{
			var all = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().ToList();
			foreach (var bp in all)
				bp.IsEnabled = enabled;
			ResyncBreakpoints(all);
			return JsonSerializer.Serialize(new { success = true, count = all.Count });
		}

		[DevFlowAction("od.debug.breakpoint-popup", Description = "The open breakpoint popup (the list of a line's breakpoints, or a breakpoint's editor), which is a window outside the UI tree. command: state, row-toggle, row-edit, row-remove, row-jump (with the row index), set-condition (with value), close")]
		public static string BreakpointPopup(string command = "state", int index = 0, string value = "")
		{
			var list = BreakpointLinePopup.Current;
			var editor = BreakpointEditorPopup.Current;
			if (command == "state") {
				return JsonSerializer.Serialize(new {
					success = true,
					kind = editor != null ? "editor" : list != null ? "list" : "none",
					rows = list == null ? null : PopupRows(list).Select(row => new {
						text = row.Children.OfType<TextBlock>().Single().Text,
						enabled = row.Children.OfType<CheckBox>().Single().IsChecked == true
					}).ToArray(),
					header = editor?.StatementHeaderText,
					condition = (editor?.DataContext as BreakpointBookmark)?.Condition
				});
			}
			if (command == "close") {
				if (editor != null) editor.IsOpen = false;
				if (list != null) list.IsOpen = false;
				return JsonSerializer.Serialize(new { success = editor != null || list != null });
			}
			if (command == "set-condition") {
				if (editor == null)
					return JsonSerializer.Serialize(new { success = false, error = "No breakpoint editor is open" });
				editor.SetConditionForTest(value);
				return JsonSerializer.Serialize(new { success = true });
			}
			if (list == null)
				return JsonSerializer.Serialize(new { success = false, error = "No breakpoint list is open" });
			var rows = PopupRows(list);
			if (index < 0 || index >= rows.Count)
				return JsonSerializer.Serialize(new { success = false, error = "No row " + index });
			var target = rows[index];
			switch (command) {
				case "row-toggle":
					var check = target.Children.OfType<CheckBox>().Single();
					check.IsChecked = check.IsChecked != true;
					check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					break;
				case "row-edit":
				case "row-remove":
					var button = target.Children.OfType<Button>().Single(b => (string)b.Content == (command == "row-edit" ? "…" : "×"));
					button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					break;
				case "row-jump":
					target.Children.OfType<TextBlock>().Single().RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
						System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
					break;
				default:
					return JsonSerializer.Serialize(new { success = false, error = "Unknown command " + command });
			}
			return JsonSerializer.Serialize(new { success = true });
		}

		static List<DockPanel> PopupRows(System.Windows.Controls.Primitives.Popup list)
		{
			return ((StackPanel)((Border)list.Child).Child).Children.OfType<DockPanel>().ToList();
		}

		[DevFlowAction("od.debug.breakpoint-rules", Description = "Set what the breakpoint at file:line does as the editor does: rule is temporary, filter, labels, snapshotLimit, snapshotExpressions (value as text) or waitFor (value: the line of the breakpoint of the same file to wait for; empty for none). Reports the breakpoint")]
		public static string BreakpointRules(string filePath, int line, string rule, string value)
		{
			var fileName = FileName.Create(filePath);
			var breakpoints = SD.BookmarkManager.GetBookmarks(fileName).OfType<BreakpointBookmark>().ToList();
			var bookmark = breakpoints.FirstOrDefault(b => b.LineNumber == line);
			if (bookmark == null)
				return JsonSerializer.Serialize(new { success = false, error = "No breakpoint on line " + line });
			switch (rule) {
				case "temporary": bookmark.IsTemporary = value == "true"; break;
				case "filter": bookmark.Filter = value; break;
				case "labels": bookmark.Labels = value; break;
				case "snapshotLimit": bookmark.SnapshotLimit = int.Parse(value); break;
				case "snapshotExpressions": bookmark.SnapshotExpressions = value; break;
				case "waitFor":
					var other = string.IsNullOrEmpty(value) ? null : breakpoints.FirstOrDefault(b => b.LineNumber == int.Parse(value));
					if (!string.IsNullOrEmpty(value) && other == null)
						return JsonSerializer.Serialize(new { success = false, error = "No breakpoint on line " + value });
					bookmark.WaitFor = other?.EnsureKey();
					break;
				default:
					return JsonSerializer.Serialize(new { success = false, error = "Unknown rule " + rule });
			}
			ResyncBreakpoints(new[] { bookmark });
			return JsonSerializer.Serialize(new { success = true, behaviour = bookmark.BehaviourText, waitsFor = bookmark.WaitForBreakpoint?.LineNumber });
		}

		[DevFlowAction("od.debug.breakpoints-file", Description = "export or import (command) the breakpoints to or from a JSON file (path), as the Breakpoints window's toolbar does")]
		public static string BreakpointsFile(string command, string path)
		{
			try {
				if (command == "export") {
					BreakpointFile.Export(path);
					return JsonSerializer.Serialize(new { success = true, text = System.IO.File.ReadAllText(path) });
				}
				if (command == "import")
					return JsonSerializer.Serialize(new { success = true, added = BreakpointFile.Import(path) });
				return JsonSerializer.Serialize(new { success = false, error = "Unknown command " + command });
			} catch (Exception ex) when (ex is FormatException or System.IO.IOException) {
				return JsonSerializer.Serialize(new { success = false, error = ex.Message });
			}
		}

		[DevFlowAction("od.debug.breakpoints-search", Description = "Type text into the Breakpoints window's search box; read the window with od.debug.pad-snapshot BreakPointsPad")]
		public static string BreakpointsSearch(string text)
		{
			ICSharpCode.SharpDevelop.Gui.Pads.BreakPointsPadViewModel.Instance.Search(text);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.debug.breakpoint-groups", Description = "Group the Breakpoints window (groupBy: None, Label or File; empty keeps it) and, with toggle, click the check box of that group; reports each group's name, breakpoint lines and state (true: all enabled, false: none, null: some)")]
		public static string BreakpointGroupsAction(string groupBy = null, string toggle = null)
		{
			var pad = ICSharpCode.SharpDevelop.Gui.Pads.BreakPointsPadViewModel.Instance;
			_ = pad.Control; // the window's content, made when first needed
			if (!string.IsNullOrEmpty(groupBy)) {
				if (!Enum.TryParse<ICSharpCode.SharpDevelop.Gui.Pads.BreakpointGrouping>(groupBy, true, out var grouping))
					return JsonSerializer.Serialize(new { success = false, error = "Unknown grouping " + groupBy });
				pad.GroupBy(grouping);
			}
			if (!string.IsNullOrEmpty(toggle)) {
				var group = pad.Groups.FirstOrDefault(g => g.Name == toggle || System.IO.Path.GetFileName(g.Name) == toggle);
				if (group.Items == null)
					return JsonSerializer.Serialize(new { success = false, error = "No group " + toggle, groups = pad.Groups.Select(g => g.Name).ToArray() });
				ICSharpCode.SharpDevelop.Gui.Pads.BreakpointGroups.SetEnabled(group.Items, ICSharpCode.SharpDevelop.Gui.Pads.BreakpointGroups.State(group.Items) != true);
			}
			return JsonSerializer.Serialize(new {
				success = true,
				grouping = pad.Grouping.ToString(),
				groups = pad.Groups.Select(g => new {
					name = g.Name,
					lines = g.Items.OfType<BreakpointBookmark>().Select(b => b.LineNumber).ToArray(),
					count = g.Items.Count,
					enabled = ICSharpCode.SharpDevelop.Gui.Pads.BreakpointGroups.State(g.Items),
				}).ToArray(),
			});
		}

		[DevFlowAction("od.debug.hex-display", Description = "Turn Hexadecimal Display on or off as its context menu command does (state: on, off, or empty to only read it); reports whether it is on")]
		public static string HexDisplay(string state = "")
		{
			if (state is "on" or "off")
				Service.Dap.DebuggerValueFormat.SetHex(state == "on");
			return JsonSerializer.Serialize(new { success = true, hex = Service.Dap.DebuggerValueFormat.Hex });
		}

		[DevFlowAction("od.debug.add-watch", Description = "Add an expression to the Watch pad")]
		public static string AddWatch(string expression)
		{
			ICSharpCode.SharpDevelop.Gui.Pads.WatchPadViewModel.Instance.AddWatch(expression);
			return JsonSerializer.Serialize(new { success = true });
		}

		[DevFlowAction("od.debug.delete-all-breakpoints", Description = "Delete every breakpoint")]
		public static string DeleteAllBreakpoints()
		{
			var all = SD.BookmarkManager.Bookmarks.OfType<BreakpointBookmark>().ToList();
			foreach (var bp in all)
				SD.BookmarkManager.RemoveMark(bp);
			ResyncBreakpoints(all);
			return JsonSerializer.Serialize(new { success = true, count = all.Count });
		}

		static void ResyncBreakpoints(IEnumerable<BreakpointBookmark> bookmarks)
		{
			if (SD.Debugger is WindowsDebugger windowsDebugger && windowsDebugger.IsDebugging) {
				foreach (var file in bookmarks.Where(b => b.FileName != null).Select(b => b.FileName.ToString()).Distinct(StringComparer.OrdinalIgnoreCase))
					windowsDebugger.SyncBreakpointsForFileAsync(file).FireAndForget();
			}
		}

		[DevFlowAction("od.debug.show-external-code", Description = "Enable or disable the Call Stack pad's Show External Code filter")]
		public static string ShowExternalCode(bool enabled)
		{
			ICSharpCode.SharpDevelop.Gui.Pads.CallStackPadViewModel.ShowExternalCode = enabled;
			WindowsDebugger.RefreshPads();
			return JsonSerializer.Serialize(new { success = true, showExternalCode = ICSharpCode.SharpDevelop.Gui.Pads.CallStackPadViewModel.ShowExternalCode });
		}

		[DevFlowAction("od.debug.open-frame", Description = "Open a call-stack frame exactly as double-clicking it does (source file, or the decompiled type for a sourceless external frame). frame: 'external' for the first frame without source, or a zero-based index")]
		public static async System.Threading.Tasks.Task<string> OpenFrame(string frame = "external")
		{
			var frames = await ICSharpCode.SharpDevelop.Gui.Pads.CallStackPadViewModel.GetAllFramesAsync();
			DapStackFrameInfo target = string.Equals(frame, "external", StringComparison.OrdinalIgnoreCase)
				? frames.FirstOrDefault(f => string.IsNullOrEmpty(f.FilePath) && f.IsExternalCode)
				: (int.TryParse(frame, out int index) && index >= 0 && index < frames.Count ? frames[index] : null);
			if (target == null)
				return JsonSerializer.Serialize(new { success = false, error = "No matching frame", frames = frames.Select(f => f.Name).ToArray() });

			string refBefore = target.InstructionPointerReference;
			bool resolvedBefore = target.IsResolved;
			var result = await WindowsDebugger.OpenFrameAsync(target);
			var editor = SD.Workbench.ActiveViewContent?.GetService<ITextEditor>();
			int caretLine = editor != null ? editor.Caret.Line : 0;
			return JsonSerializer.Serialize(new {
				success = true,
				frame = result.Frame.Name,
				resolved = result.Resolved,
				instructionPointerBefore = refBefore,
				resolvedBefore,
				instructionPointer = result.Frame.InstructionPointerReference,
				resolvedFilePath = result.Frame.FilePath,
				resolvedLine = result.Frame.Line,
				decompiledType = result.Frame.DecompiledSource?.TypeFullName,
				decompiledAssembly = result.Frame.DecompiledSource?.AssemblyPath,
				methodToken = result.Frame.MethodToken,
				ilOffset = result.Frame.ILOffset,
				decompiledDocument = result.DecompiledDocument,
				activeDocument = SD.Workbench.ActiveViewContent?.PrimaryFileName?.ToString(),
				caretLine,
				lineCount = editor != null ? editor.Document.LineCount : 0,
				caretLineText = editor != null && caretLine > 0 ? editor.Document.GetText(editor.Document.GetLineByNumber(caretLine)) : null
			});
		}

		[DevFlowAction("od.debug.console-state", Description = "Report the Debug Console (Eval) pad: attached highlighting name, word wrap with the state of its toolbar button, and its text")]
		public static string ConsoleState()
		{
			var vm = ICSharpCode.SharpDevelop.Gui.Pads.ConsolePadViewModel.Instance;
			return JsonSerializer.Serialize(new {
				hasHighlighting = vm.HighlightingName != null,
				highlightingName = vm.HighlightingName,
				wordWrap = vm.WordWrap,
				wordWrapButtonChecked = vm.IsWordWrapButtonChecked,
				text = vm.ConsoleText
			});
		}

		[DevFlowAction("od.debug.console-eval", Description = "Run a command in the Debug Console (Eval) pad as if entered, and return the console text")]
		public static async System.Threading.Tasks.Task<string> ConsoleEval(string code)
		{
			var vm = ICSharpCode.SharpDevelop.Gui.Pads.ConsolePadViewModel.Instance;
			await vm.EvaluateForTestAsync(code);
			return JsonSerializer.Serialize(new { success = true, text = vm.ConsoleText });
		}

		[DevFlowAction("od.debug.console-completions", Description = "Debug Console dot-completion for an expression (include the trailing '.'): which stack frame (file, line, method) it resolves in and the completion labels - the same path typing '.' takes")]
		public static async System.Threading.Tasks.Task<string> ConsoleCompletions(string expression = "")
		{
			var vm = ICSharpCode.SharpDevelop.Gui.Pads.ConsolePadViewModel.Instance;
			var (frame, result) = await vm.GetCompletionsAsync(expression);
			return JsonSerializer.Serialize(new {
				hasContext = frame != null,
				file = frame?.FilePath,
				line = frame?.Line ?? 0,
				frame = frame?.Name,
				count = result?.Items.Count ?? 0,
				labels = result?.Items.Select(i => i.InsertionText).Take(400).ToArray() ?? new string[0]
			});
		}

		[DevFlowAction("od.debug.console-type-dot", Description = "Type an expression ending in '.' into the Debug Console and run the path typing '.' takes; report whether the console editor now shows a completion popup and its selected item (the popup is closed again)")]
		public static async System.Threading.Tasks.Task<string> ConsoleTypeDot(string expression)
		{
			var vm = ICSharpCode.SharpDevelop.Gui.Pads.ConsolePadViewModel.Instance;
			var (shown, selected) = await vm.TypeDotForTestAsync(expression);
			return JsonSerializer.Serialize(new { popupShown = shown, selected });
		}

		[DevFlowAction("od.debug.add-logpoint", Description = "Add a logpoint (a breakpoint that logs a message with {expr} interpolation and continues) at file:line; or, without a message, one that takes a snapshot")]
		public static string AddLogpoint(string filePath, int line, string message)
		{
			var fileName = FileName.Create(filePath);
			var viewContent = SD.FileService.OpenFile(fileName);
			var editor = viewContent?.GetService<ITextEditor>();
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "No text editor for " + filePath });

			var bookmark = SD.BookmarkManager.GetBookmarks(fileName).OfType<BreakpointBookmark>().FirstOrDefault(b => b.LineNumber == line);
			if (bookmark == null) {
				if (!BreakpointUtil.CheckCanSetBreakpoint(editor, line))
					return JsonSerializer.Serialize(new { success = false, error = "Line " + line + " has no code to stop on." });
				bookmark = new BreakpointBookmark();
				SD.BookmarkManager.AddMark(bookmark, editor.Document, line);
			}
			if (string.IsNullOrEmpty(message))
				bookmark.TakesSnapshot = true;
			else
				bookmark.LogMessage = message;
			if (SD.Debugger is WindowsDebugger windowsDebugger && windowsDebugger.IsDebugging)
				windowsDebugger.SyncBreakpointsForFileAsync(fileName.ToString()).FireAndForget();
			return JsonSerializer.Serialize(new { success = true, file = filePath, line });
		}

		[DevFlowAction("od.debug.visualizer.inspect", Description = "Execute a real paused-local visualizer, inspect its modal WPF window while displayed, and close it for SharpDbg integration testing. variableName: a local, or else an expression evaluated in the current frame as the Watch window does. For the collection visualizer, filter is typed into its filter box and exportPath gets its CSV export (as the Export button writes it) before the rows are read")]
		public static async Task<string> InspectVisualizer(string variableName, string visualizerName, string filter = null, string exportPath = null)
		{
			var node = (await ValueNode.GetLocalVariablesAsync()).OfType<ValueNode>()
				.FirstOrDefault(candidate => string.Equals(candidate.Name, variableName, StringComparison.Ordinal));
			if (node == null) {
				node = new ValueNode(null, variableName, variableName);
				await node.Evaluated;
				if (node.ErrorMessage != null || node.EvaluationFailed)
					return JsonSerializer.Serialize(new { success = false, error = "Neither a local nor an expression that evaluates: " + variableName + " (" + (node.ErrorMessage ?? node.Value) + ")" });
			}

			var commands = node.VisualizerCommands?.ToArray() ?? Array.Empty<IVisualizerCommand>();
			var command = commands.FirstOrDefault(candidate => string.Equals(candidate.ToString(), visualizerName, StringComparison.Ordinal));
			if (command == null)
				return JsonSerializer.Serialize(new {
					success = false,
					error = "Visualizer was not available: " + visualizerName,
					availableVisualizers = commands.Select(candidate => candidate.ToString()).ToArray()
				});

			var preexistingWindows = Application.Current.Windows.OfType<Window>().ToHashSet();
			VisualizerWindowSnapshot snapshot = null;
			var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher) {
				Interval = TimeSpan.FromMilliseconds(20)
			};
			timer.Tick += (_, _) => {
				var window = Application.Current.Windows.OfType<Window>()
					.FirstOrDefault(candidate => !preexistingWindows.Contains(candidate) && candidate.IsVisible);
				if (window == null)
					return;
				if (window is Visualizers.GridVisualizer.GridVisualizerWindow grid) {
					if (!grid.Reading.IsCompleted)
						return;
					if (filter != null)
						grid.Filter = filter;
					if (!string.IsNullOrEmpty(exportPath))
						grid.ExportCsv(exportPath);
				}
				snapshot = Capture(window);
				if (window.FindName("btnOpenInBrowser") is Button { IsVisible: true } open) {
					var launcher = ICSharpCode.SharpDevelop.Commands.LinkCommand.WebLauncher;
					ICSharpCode.SharpDevelop.Commands.LinkCommand.WebLauncher = address => snapshot.OpenedInBrowser = address;
					try {
						open.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					} finally {
						ICSharpCode.SharpDevelop.Commands.LinkCommand.WebLauncher = launcher;
					}
				}
				timer.Stop();
				window.Close();
			};

			timer.Start();
			try {
				// Must be the real command: each currently uses ShowDialog(), whose nested dispatcher
				// loop lets the timer observe the rendered window before closing it.
				command.Execute();
				// One that asks the program first opens its window later.
				for (int i = 0; i < 250 && snapshot == null; i++)
					await Task.Delay(20);
			} finally {
				timer.Stop();
			}

			object result = snapshot == null
				? new { success = false, error = "Visualizer command returned without showing a window", availableVisualizers = commands.Select(candidate => candidate.ToString()).ToArray() }
				: new {
					success = true,
					availableVisualizers = commands.Select(candidate => candidate.ToString()).ToArray(),
					title = snapshot.Title,
					text = snapshot.Text,
					highlighting = snapshot.Highlighting,
					rows = snapshot.Rows,
					columns = snapshot.Columns,
					status = snapshot.Status,
					openedInBrowser = snapshot.OpenedInBrowser
				};
			return JsonSerializer.Serialize(result);
		}

		static VisualizerWindowSnapshot Capture(Window window)
		{
			if (window is Visualizers.JsonVisualizer.JsonVisualizerWindow json)
				return new VisualizerWindowSnapshot {
					Title = window.Title, Text = json.FormattedText, Highlighting = json.HighlightingName ?? string.Empty,
					Rows = json.TreeLines.Cast<object>().ToArray()
				};
			if (window is Visualizers.ImageVisualizer.ImageVisualizerWindow image)
				return new VisualizerWindowSnapshot {
					Title = window.Title, Text = image.Description, Highlighting = string.Empty,
					Rows = new object[] { new { Width = image.PixelWidth, Height = image.PixelHeight } }
				};
			if (window is Visualizers.GridVisualizer.GridVisualizerWindow gridWindow)
				return new VisualizerWindowSnapshot {
					Title = window.Title, Text = string.Empty, Highlighting = string.Empty,
					Columns = gridWindow.Table?.Columns.Select(column => column.Key).ToArray() ?? Array.Empty<string>(),
					Rows = gridWindow.ShownRows.Cast<object>().ToArray(),
					Status = gridWindow.Status,
				};
			var editor = window.FindName("textEditor") as ICSharpCode.AvalonEdit.TextEditor;
			if (editor != null)
				return new VisualizerWindowSnapshot {
					Title = window.Title,
					Text = editor.Text,
					Highlighting = (window as Visualizers.TextVisualizer.TextVisualizerWindow)?.HighlightingName ?? string.Empty,
					Rows = Array.Empty<object>()
				};

			var list = window.FindName("listView") as ListView;
			return new VisualizerWindowSnapshot {
				Title = window.Title,
				Text = string.Empty,
				Highlighting = string.Empty,
				Rows = list?.Items.OfType<Service.Dap.DapVariableInfo>()
					.Select(row => (object)new { row.Name, row.Value, row.Type }).ToArray() ?? Array.Empty<object>()
			};
		}

		sealed class VisualizerWindowSnapshot
		{
			public string Title { get; init; }
			public string Text { get; init; }
			public string Highlighting { get; init; }
			public object[] Rows { get; init; }
			public string[] Columns { get; init; } = Array.Empty<string>();
			public string Status { get; init; }
			public string OpenedInBrowser { get; set; }
		}
	}
}
