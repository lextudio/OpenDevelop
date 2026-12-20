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

		[DevFlowAction("od.debug.locals-pad.set-value", Description = "Type a new value into the Locals window's value cell of a local (its name), as the user does; returns success and the value the debuggee then shows")]
		public static async Task<string> SetLocalValueAsync(string name, string value)
			=> JsonSerializer.Serialize(await LocalVarPadViewModel.Instance.SetValueAsync(name, value));

		[DevFlowAction("od.debug.quickwatch", Description = "The QuickWatch window, a window outside the UI tree. command: state (the expression and the value), set (type value as the expression and press Reevaluate), add-watch (press Add Watch), close")]
		public static string QuickWatch(string command = "state", string value = "")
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
				success = true, open = true, type = global::Debugger.AddIn.Service.ExceptionHelperCard.TypeName(exception), message = exception.Message ?? exception.Description, exception.IsUnhandled, inner = exception.InnerExceptions,
				detailsShown = global::Debugger.AddIn.Service.ExceptionHelperCard.DetailsView?.Visibility == System.Windows.Visibility.Visible,
				copyText = global::Debugger.AddIn.Service.ExceptionHelperCard.Details(exception),
				breakOnHandled = box == null ? (bool?)null : box.IsChecked == true,
				filters = DebuggingOptions.Instance.ExceptionFilterList.Select(e => (e.IsActive ? "" : "!") + e.Expression).ToArray(),
			});
		}

		[DevFlowAction("od.debug.run-to-click", Description = "Run to Click's arrow in the active editor while paused. command: state, hover (show it on line, as the mouse over that line does), click (press it)")]
		public static string RunToClick(string command = "state", int line = 0)
		{
			switch (command) {
				case "hover":
					bool shown = global::Debugger.AddIn.Service.RunToClick.ShowAt(line);
					return JsonSerializer.Serialize(new { success = true, shown, line = global::Debugger.AddIn.Service.RunToClick.GlyphLine });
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

		[DevFlowAction("od.debug.perftip", Description = "The PerfTip at the end of the line the program stopped on: its text and line, or null and 0")]
		public static string PerfTip()
			=> JsonSerializer.Serialize(new { success = true, text = global::Debugger.AddIn.Service.PerfTip.Text, line = global::Debugger.AddIn.Service.PerfTip.Line });

		[DevFlowAction("od.debug.pinned-datatips", Description = "Pinned data tips. command: list (every pin, and what the active editor shows), pin-from-tooltip (build the data tip for expression at file:line as hovering it does, and press its pin button), unpin (press the shown tip's unpin button for expression), clear (Debug > Clear All DataTips)")]
		public static string PinnedDataTips(string command = "list", string file = "", int line = 0, string expression = "")
		{
			switch (command) {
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
			global::Debugger.AddIn.Tooltips.PinnedDataTipView.Update();
			return JsonSerializer.Serialize(new {
				success = true,
				pins = global::Debugger.AddIn.Tooltips.PinnedDataTips.All.Select(t => new { file = t.FileName, t.Line, t.Expression, value = t.LastValue, current = t.IsCurrent }).ToArray(),
				shown = global::Debugger.AddIn.Tooltips.PinnedDataTipView.Shown.Select(t => new { t.Tip.Expression, t.Tip.Line, t.Text }).ToArray(),
			});
		}

		[DevFlowAction("od.debug.pad-snapshot", Description = "The current items of a debugger tool window (its class name: BreakPointsPad, CallStackPad, LoadedModulesPad, ThreadsPad, LocalVarPad, AutosPad or WatchPad), refreshed first; the window need not be shown")]
		public static async Task<string> GetPadSnapshotAsync(string padName)
		{
			Task<IEnumerable<object>> snapshot = padName switch {
				nameof(BreakPointsPad) => BreakPointsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(CallStackPad) => CallStackPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LoadedModulesPad) => LoadedModulesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ThreadsPad) => ThreadsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ProcessesPad) => ProcessesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LocalVarPad) => LocalVarPadViewModel.Instance.GetSnapshotAsync(),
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
