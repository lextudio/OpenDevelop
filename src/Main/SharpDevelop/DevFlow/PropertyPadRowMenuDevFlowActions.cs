using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xceed.Wpf.Toolkit.PropertyGrid;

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

		[DevFlowAction("od.property-pad.menu-at-name", Description = "Whether a right click on the name of a Properties pad row finds the row's property")]
		public static async Task<string> MenuAtName(string propertyName)
		{
			// The row's first text is its name.
			var name = await ScrollToAsync<TextBlock>(OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid, text => text.IsVisible && text.Text == propertyName);
			return JsonSerializer.Serialize(new { success = name != null, property = name == null ? null : PropertyPadViewModel.PropertyAt(name) });
		}

		// The grid creates only the categories in view.
		static async Task<T> ScrollToAsync<T>(PropertyGrid grid, Func<T, bool> matches = null) where T : DependencyObject
		{
			grid.UpdateLayout();
			T Shown() => All<T>(grid).FirstOrDefault(matches ?? (_ => true));
			if (Shown() is { } shown) return shown;
			if (All<ScrollViewer>(grid).FirstOrDefault(viewer => viewer.ScrollableHeight > 0) is not { } scroll) return null;
			for (var offset = 0.0; ; offset += scroll.ViewportHeight / 2) {
				scroll.ScrollToVerticalOffset(offset);
				await Task.Delay(30);
				grid.UpdateLayout();
				if (Shown() is { } found) return found;
				if (offset >= scroll.ScrollableHeight) return null;
			}
		}

		static IEnumerable<T> All<T>(DependencyObject parent) where T : DependencyObject
		{
			for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++) {
				var child = VisualTreeHelper.GetChild(parent, i);
				if (child is T match) yield return match;
				foreach (var deeper in All<T>(child)) yield return deeper;
			}
		}
	}
}
