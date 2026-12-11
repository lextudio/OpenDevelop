using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui.Pads;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace Debugger.AddIn
{
	/// <summary>What integration tests read from the debugger's tool windows.</summary>
	[DevFlowUIThread]
	public static class DebuggerPadDevFlowActions
	{
		[DevFlowAction("od.debug.pad-snapshot", Description = "The current items of a debugger tool window (its class name: BreakPointsPad, CallStackPad, LoadedModulesPad, ThreadsPad, LocalVarPad or WatchPad), refreshed first; the window need not be shown")]
		public static async Task<string> GetPadSnapshotAsync(string padName)
		{
			Task<IEnumerable<object>> snapshot = padName switch {
				nameof(BreakPointsPad) => BreakPointsPadViewModel.Instance.GetSnapshotAsync(),
				nameof(CallStackPad) => CallStackPadViewModel.Instance.GetSnapshotAsync(),
				nameof(LoadedModulesPad) => LoadedModulesPadViewModel.Instance.GetSnapshotAsync(),
				nameof(ThreadsPad) => ThreadsPadViewModel.Instance.GetSnapshotAsync(),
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
