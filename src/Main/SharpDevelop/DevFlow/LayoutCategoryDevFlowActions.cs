using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.SharpDevelop.DevFlow
{
	[DevFlowUIThread]
	public static class LayoutCategoryDevFlowActions
	{
		[DevFlowAction("od.property-pad.layout-category", Description = "Report the layout editor of the Properties pad and, when <part> is given, use it as the user does: Width or Height (text, then Enter), Margin or Padding (four texts with commas, then Enter), Location or Size (two), HorizontalAlignment or VerticalAlignment (click the button with this index, 0-3), rows (click)")]
		public static async Task<string> LayoutCategory(string part = "", string value = "")
		{
			var grid = OpenDevelopMefHost.ExportProvider.GetExportedValue<PropertyPadViewModel>().Grid;
			var editor = await PropertyPadRowMenuDevFlowActions.ScrollToAsync<LayoutCategoryEditor>(grid);
			if (editor == null)
				return JsonSerializer.Serialize(new { success = false, error = "The Properties pad shows no layout editor" });
			if (part == "rows")
				Click(editor.RowsButton);
			else if (part.Length > 0) {
				if (!System.Enum.TryParse<LayoutPart>(part, out var which))
					return JsonSerializer.Serialize(new { success = false, error = "No such part: " + part });
				if (editor.Alignment(which) is { Count: > 0 } buttons)
					Click(buttons[int.Parse(value)]);
				else {
					var boxes = editor.Boxes(which);
					var texts = value.Split(',');
					if (boxes.Count != texts.Length)
						return JsonSerializer.Serialize(new { success = false, error = part + " has " + boxes.Count + " boxes" });
					for (var i = 0; i < texts.Length; i++) boxes[i].Text = texts[i];
					boxes[0].RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
				}
			}
			await Task.Delay(100);
			editor = await PropertyPadRowMenuDevFlowActions.ScrollToAsync<LayoutCategoryEditor>(grid) ?? editor;
			string Boxes(LayoutPart which) => string.Join(",", editor.Boxes(which).Select(box => box.Text));
			string On(LayoutPart which) => string.Join(",", editor.Alignment(which).Select((button, index) => button.IsChecked == true ? index.ToString() : null).Where(index => index != null));
			return JsonSerializer.Serialize(new { success = true,
				state = $"{Boxes(LayoutPart.Width)}|{Boxes(LayoutPart.Height)}|{On(LayoutPart.HorizontalAlignment)}|{On(LayoutPart.VerticalAlignment)}|{Boxes(LayoutPart.Margin)}|{Boxes(LayoutPart.Padding)}",
				place = $"{Boxes(LayoutPart.Location)}|{Boxes(LayoutPart.Size)}",
				height = editor.ActualHeight, width = editor.ActualWidth, padWidth = grid.ActualWidth,
				// Of what stands in the editor, the right edge that reaches farthest.
				right = new FrameworkElement[] { editor.RowsButton }.Concat(System.Enum.GetValues<LayoutPart>().SelectMany(which => editor.Boxes(which).Cast<FrameworkElement>().Concat(editor.Alignment(which)))).Max(child => child.TranslatePoint(new Point(child.ActualWidth, 0), editor).X),
				rowHeights = editor.Items.Select(item => item.IsVisible ? item.ActualHeight : 0).ToArray() });
		}

		// As a mouse does: the button changes its state first.
		static void Click(ToggleButton button)
		{
			button.IsChecked = button.IsChecked != true;
			button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		}
	}
}
