using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.SharpDevelop.Designer.Presentation;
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

		[DevFlowAction("od.property-pad.text-category", Description = "Report the font editor of the Text category and, when <part> is given, set size, B, I or U (True/False), rows (True/False: show each property) or search (the text of the pad's search box) as the user does")]
		public static async Task<string> TextCategory(string part = "", string value = "")
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			grid.UpdateLayout();
			if (part == "search") {
				grid.Filter = value;
				grid.UpdateLayout();
			}
			var editor = await ScrollToAsync<TextCategoryEditor>(grid);
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Properties pad shows no font editor", filter = grid.Filter,
					marked = grid.Properties?.OfType<PropertyItem>().Where(item => item.PropertyDescriptor?.Attributes.OfType<TextPartAttribute>().Any() == true).Select(item => item.PropertyName).ToArray(),
					panels = All<PropertyCategoryPanel>(grid).Select(panel => panel.Children.OfType<PropertyItem>().FirstOrDefault()?.Category).ToArray(),
					groups = All<GroupItem>(grid).Select(group => (group.Content as System.Windows.Data.CollectionViewGroup)?.Name?.ToString()).ToArray() });
			if (part == "size") {
				editor.SizeBox.Text = value;
				editor.SizeBox.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
			} else if (part.Length > 0 && part != "search") {
				var button = part == "rows" ? editor.RowsButton : editor.StyleButtons.FirstOrDefault(candidate => (candidate.Content as TextBlock)?.Text == part);
				if (button == null)
					return JsonSerializer.Serialize(new { success = false, error = "No such part: " + part });
				button.IsChecked = value == "True";
				button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
			}
			await Task.Delay(100);
			editor = await ScrollToAsync<TextCategoryEditor>(grid) ?? editor;
			return JsonSerializer.Serialize(new { success = true, family = (editor.FamilyEditor as ComboBox)?.Text, size = editor.SizeBox.Text,
				on = string.Concat(editor.StyleButtons.Where(button => button.IsChecked == true).Select(button => ((TextBlock)button.Content).Text)),
				shown = editor.IsVisible, height = editor.ActualHeight, width = editor.ActualWidth, padWidth = grid.ActualWidth,
				rowHeights = editor.Items.Select(item => item.IsVisible ? item.ActualHeight : 0).ToArray() });
		}

		[DevFlowAction("od.property-pad.menu-at-name", Description = "Whether a right click on the name of a Properties pad row finds the row's property")]
		public static async Task<string> MenuAtName(string propertyName)
		{
			// The row's first text is its name.
			var name = await ScrollToAsync<TextBlock>(OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid, text => text.IsVisible && text.Text == propertyName);
			return JsonSerializer.Serialize(new { success = name != null, property = name == null ? null : PropertyPadViewModel.PropertyAt(name) });
		}

		[DevFlowAction("od.property-pad.event-handlers", Description = "List the methods that the button of a row in the Events view offers and, when <choice> is given, click that one. The Events view has to be shown")]
		public static async Task<string> EventHandlers(string eventName, string choice = "")
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			var button = await ScrollToAsync<EventHandlersButton>(grid, candidate => (candidate.DataContext as EventItem)?.Name == eventName);
			if (button == null)
				return JsonSerializer.Serialize(new { success = false, error = "No row of an event: " + eventName });
			var list = button.IsVisible ? await button.CreateListAsync() : null;
			var entries = list?.Items.OfType<MenuItem>().Where(entry => entry.IsEnabled).ToArray() ?? [];
			string Name(MenuItem entry) => ((TextBlock)entry.Header).Text;
			var chosen = entries.FirstOrDefault(entry => Name(entry) == choice);
			var names = entries.Select(Name).ToArray();
			chosen?.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
			return JsonSerializer.Serialize(new { success = list != null && (choice.Length == 0 || chosen != null), shown = button.IsVisible, height = button.ActualHeight, width = button.ActualWidth, methods = names });
		}

		[DevFlowAction("od.property-pad.double-click-event-name", Description = "Press twice on the name of a row in the Events view of the Properties pad, on the text itself, which a mouse event names as its source on Windows")]
		public static string DoubleClickEventName(string eventName)
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			var row = PropertyPadViewModel.FindEventRowElement(grid, eventName);
			var run = row == null ? null : All<TextBlock>(row).FirstOrDefault(text => text.Text == eventName)?.Inlines.FirstInline;
			for (var press = 0; run != null && press < 2; press++)
				run.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
			return JsonSerializer.Serialize(new { success = run != null, pressed = run?.GetType().Name });
		}

		[DevFlowAction("od.property-pad.brush-area", Description = "Report the brush editor below the brush rows of the Properties pad. With a property ('FlatAppearance.BorderColor' for a row in an unfolded row) it first clicks that row's brush; with a script (see edit-brush) it changes the brush as the user does in the editor")]
		public static async Task<string> BrushEditor(string propertyName = "", string script = "")
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			grid.UpdateLayout();
			if (propertyName.Length > 0) {
				var row = await ScrollToAsync<BrushRowEditor>(grid, candidate => BrushArea.PathOf(candidate) == propertyName);
				if (row == null)
					return JsonSerializer.Serialize(new { success = false, error = "No brush row: " + propertyName });
				row.RaiseEvent(new RoutedEventArgs(BrushRowEditor.OpenEvent, row));
				await Task.Delay(100);
			}
			var area = await ScrollToAsync<BrushArea>(grid);
			if (area == null)
				return JsonSerializer.Serialize(new { success = true, open = (string)null });
			if (script.Length > 0) {
				area.Editor.ApplyScript(script);
				await Task.Delay(100);
				area = await ScrollToAsync<BrushArea>(grid) ?? area;
			}
			var tabs = All<System.Windows.Controls.Primitives.ToggleButton>(area).Where(tab => tab.IsVisible && tab.Content is System.Windows.Shapes.Shape).ToArray();
			return JsonSerializer.Serialize(new { success = true, open = area.PropertyName, kind = area.Editor.Model.Kind, color = BrushEditModel.FormatColor(area.Editor.Model.SelectedColor),
				isSet = All<PropertyItem>(grid).FirstOrDefault(item => BrushArea.PathOf(item) == area.PropertyName)?.IsDefaultValue == false,
				selectedStop = area.Editor.Model.SelectedStop, tabs = tabs.Select(tab => (string)tab.ToolTip).ToArray(), tab = tabs.FirstOrDefault(tab => tab.IsChecked == true)?.ToolTip as string,
				shown = area.IsVisible, height = area.ActualHeight, width = area.ActualWidth, padWidth = grid.ActualWidth });
		}

		[DevFlowAction("od.property-pad.columns", Description = "Where the values of the Properties pad's rows begin and where the grip is that moves this line, from the left of the pad")]
		public static string Columns()
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			grid.UpdateLayout();
			var value = All<Border>(grid).FirstOrDefault(border => border.Name == "PART_Editor" && border.IsVisible);
			var grip = grid.Template.FindName("PART_DragThumb", grid) as FrameworkElement;
			return JsonSerializer.Serialize(new { success = value != null && grip != null, line = value?.TranslatePoint(default, grid).X, grip = grip?.TranslatePoint(new Point(grip.ActualWidth / 2, 0), grid).X });
		}

		// The grid creates only the categories in view.
		internal static async Task<T> ScrollToAsync<T>(PropertyGrid grid, Func<T, bool> matches = null) where T : DependencyObject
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
