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
