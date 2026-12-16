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

		[DevFlowAction("od.debug.pad-snapshot", Description = "The current items of a debugger tool window (its class name: BreakPointsPad, CallStackPad, LoadedModulesPad, ThreadsPad, LocalVarPad or WatchPad), refreshed first; the window need not be shown")]
		public static async Task<string> GetPadSnapshotAsync(string padName)
		{
			Task<IEnumerable<object>> snapshot = padName switch {
				nameof(BreakPointsPad) => BreakPointsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(CallStackPad) => CallStackPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LoadedModulesPad) => LoadedModulesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ThreadsPad) => ThreadsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ProcessesPad) => ProcessesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LocalVarPad) => LocalVarPadViewModel.Instance.GetSnapshotAsync(),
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
