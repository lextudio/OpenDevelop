using ICSharpCode.Core.Presentation;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Breakpoints
{
	/// <summary>
	/// Lists the breakpoints of one line, for the margin icon that stands for all of them: each row names its
	/// statement, goes to it, enables or disables it, opens its editor or removes it.
	/// </summary>
	static class BreakpointLinePopup
	{
		/// <summary>The list that is open now, for the DevFlow "od.debug.breakpoint-popup" test action: a popup is a window of its own, outside the main UI tree.</summary>
		internal static Popup Current { get; private set; }

		public static void Show(BreakpointBookmark any, UIElement target)
		{
			var popup = new Popup { StaysOpen = false, Placement = PlacementMode.MousePoint, PlacementTarget = target, AllowsTransparency = false };
			var rows = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(2) };
			popup.Child = new Border {
				BorderBrush = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey), BorderThickness = new Thickness(1),
				Background = ThemeBrush.Get(SystemColors.WindowBrushKey), Child = rows, MinWidth = 260
			};
			foreach (var breakpoint in any.Neighbours.Concat(new[] { any }).OrderBy(b => b.ColumnNumber)) {
				rows.Children.Add(CreateRow(breakpoint, popup));
			}
			popup.Closed += delegate {
				if (Current == popup)
					Current = null;
			};
			Current = popup;
			popup.IsOpen = true;
		}

		static UIElement CreateRow(BreakpointBookmark breakpoint, Popup popup)
		{
			var row = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 1, 2, 1) };

			var enabled = new CheckBox { IsChecked = breakpoint.IsEnabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
			enabled.Click += delegate {
				breakpoint.IsEnabled = enabled.IsChecked == true;
				ICSharpCode.SharpDevelop.Services.WindowsDebugger.BreakpointsChanged(breakpoint.FileName, breakpoint.LineNumber);
			};
			DockPanel.SetDock(enabled, Dock.Left);
			row.Children.Add(enabled);

			var remove = CreateButton("×");
			remove.Click += delegate {
				popup.IsOpen = false;
				breakpoint.Remove();
			};
			DockPanel.SetDock(remove, Dock.Right);
			row.Children.Add(remove);

			var edit = CreateButton("…");
			edit.Click += delegate {
				// The editor opens once this list is gone: opened from here, it is closed again with the list
				var target = popup.PlacementTarget;
				popup.Closed += delegate {
					target.Dispatcher.BeginInvoke(new Action(() => breakpoint.OpenEditor(target, PlacementMode.MousePoint)), System.Windows.Threading.DispatcherPriority.Input);
				};
				popup.IsOpen = false;
			};
			DockPanel.SetDock(edit, Dock.Right);
			row.Children.Add(edit);

			var icon = new Image { Source = breakpoint.Image.ImageSource, Width = 12, Height = 12, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
			DockPanel.SetDock(icon, Dock.Left);
			row.Children.Add(icon);

			string behaviour = breakpoint.BehaviourText;
			var text = new TextBlock {
				Text = breakpoint.ColumnNumber + "   " + breakpoint.StatementText + (behaviour.Length > 0 ? "   [" + behaviour + "]" : string.Empty),
				Foreground = ThemeBrush.Get(SystemColors.WindowTextBrushKey),
				VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
				MaxWidth = 480, Margin = new Thickness(0, 0, 8, 0), Cursor = Cursors.Hand
			};
			text.MouseLeftButtonUp += (sender, e) => {
				e.Handled = true;
				popup.IsOpen = false;
				SD.FileService.JumpToFilePosition(breakpoint.FileName, breakpoint.LineNumber, breakpoint.ColumnNumber);
			};
			row.Children.Add(text);
			return row;
		}

		static Button CreateButton(string content)
		{
			return new Button {
				Content = content, Width = 20, Height = 20, Padding = new Thickness(0), Margin = new Thickness(2, 0, 0, 0),
				VerticalAlignment = VerticalAlignment.Center, Focusable = false
			};
		}
	}
}
