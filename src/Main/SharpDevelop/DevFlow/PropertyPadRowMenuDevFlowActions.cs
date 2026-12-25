using System.Linq;
using System.Text.Json;
using System.Windows.Controls;

using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class PropertyPadRowMenuDevFlowActions
	{
		[DevFlowAction("od.property-pad.row-menu", Description = "List the context menu of a Properties pad row and, when <choice> is given, click that entry")]
		public static string RowMenu(string propertyName, string choice = "")
		{
			var pad = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>();
			var menu = pad.CreateRowMenu(propertyName);
			var entries = menu?.Items.OfType<MenuItem>().ToArray() ?? [];
			var texts = entries.Select(entry => (string)entry.Header).ToArray();
			if (string.IsNullOrEmpty(choice))
				return JsonSerializer.Serialize(new { success = true, entries = texts });
			var chosen = entries.FirstOrDefault(entry => (string)entry.Header == choice);
			if (chosen == null)
				return JsonSerializer.Serialize(new { success = false, error = "Not in the menu: " + choice, entries = texts });
			chosen.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
			return JsonSerializer.Serialize(new { success = true, entries = texts });
		}
	}
}
