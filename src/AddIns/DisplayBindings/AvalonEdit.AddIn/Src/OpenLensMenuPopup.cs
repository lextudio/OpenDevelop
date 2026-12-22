using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.LanguageServices.OpenLens;
using OpenDevelop.Extensibility;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// A small context-menu-style popup anchored to a lens row, showing the items of an
	/// <see cref="OpenLensMenu"/> a provider attached to its command (doc/technotes/openlens.md
	/// §20 Phase 4: the test lens's Run/Debug menu). An item with an icon renders icon-only (the
	/// title becomes its tooltip); one without an icon renders its title text. Clicking an item
	/// closes the popup and invokes that item's action; Escape closes without invoking.
	/// </summary>
	sealed class OpenLensMenuPopup : Popup
	{
		public OpenLensMenuPopup(UIElement placementTarget, OpenLensMenu menu)
		{
			PlacementTarget = placementTarget;
			Placement = PlacementMode.Bottom;
			StaysOpen = false;
			AllowsTransparency = true;
			PopupAnimation = PopupAnimation.Fade;

			var panel = new StackPanel {
				Background = ThemeBrush.Get(SystemColors.ControlBrushKey),
				MinWidth = 180,
			};
			foreach (var item in menu.Items) {
				if (item.IsSeparator) {
					panel.Children.Add(new Separator { Margin = new Thickness(4, 2, 4, 2) });
					continue;
				}
				panel.Children.Add(CreateRow(item));
			}

			// A theory with many cases scrolls instead of running off the screen.
			Child = new Border {
				BorderBrush = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey),
				BorderThickness = new Thickness(1),
				Child = new ScrollViewer {
					MaxHeight = 360,
					VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
					HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
					Content = panel,
				},
			};

			Opened += (sender, e) => {
				if (panel.Children.OfType<Grid>().FirstOrDefault()?.Children[0] is IInputElement first)
					Keyboard.Focus(first);
			};
			KeyDown += (sender, e) => {
				if (e.Key == Key.Escape) {
					IsOpen = false;
					e.Handled = true;
				}
			};
		}

		/// <summary>
		/// One row: a flat button with the icon, the title and the dimmed detail (left-aligned, the detail on the right), and
		/// the alternate action as a small icon button at the end.
		/// </summary>
		Grid CreateRow(OpenLensMenuItem item)
		{
			var content = new DockPanel { LastChildFill = true };
			var icon = LoadIcon(item.IconKey);
			if (icon != null) {
				icon.Margin = new Thickness(0, 0, 6, 0);
				icon.VerticalAlignment = VerticalAlignment.Center;
				DockPanel.SetDock(icon, Dock.Left);
				content.Children.Add(icon);
			}
			if (!string.IsNullOrEmpty(item.Detail)) {
				var detail = new TextBlock {
					Text = item.Detail,
					Foreground = Brushes.Gray,
					Margin = new Thickness(12, 0, 0, 0),
					VerticalAlignment = VerticalAlignment.Center,
				};
				DockPanel.SetDock(detail, Dock.Right);
				content.Children.Add(detail);
			}
			content.Children.Add(new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

			var button = FlatButton(content, new Thickness(6, 3, 8, 3));
			button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
			if (!string.IsNullOrEmpty(item.Tooltip))
				button.ToolTip = item.Tooltip;
			System.Windows.Automation.AutomationProperties.SetName(button, item.Title);
			button.Click += (sender, e) => {
				IsOpen = false;
				item.Action();
			};

			var row = new Grid();
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			row.Children.Add(button);
			if (item.Alternate is { } alternate) {
				var alternateIcon = LoadIcon(alternate.IconKey);
				var alternateButton = FlatButton(alternateIcon != null ? alternateIcon : new TextBlock { Text = alternate.Title }, new Thickness(4, 3, 4, 3));
				alternateButton.ToolTip = alternate.Title;
				System.Windows.Automation.AutomationProperties.SetName(alternateButton, alternate.Title);
				alternateButton.Click += (sender, e) => {
					IsOpen = false;
					alternate.Action();
				};
				// A vertical line between the row and its button, so the button reads as a separate action.
				var divider = new Border {
					Width = 1,
					Margin = new Thickness(2, 4, 2, 4),
					Background = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey),
				};
				Grid.SetColumn(divider, 1);
				row.Children.Add(divider);
				Grid.SetColumn(alternateButton, 2);
				row.Children.Add(alternateButton);
			}
			return row;
		}

		static Button FlatButton(object content, Thickness padding) => new Button {
			Margin = new Thickness(2, 1, 2, 1),
			Padding = padding,
			Background = Brushes.Transparent,
			BorderThickness = new Thickness(0),
			HorizontalAlignment = HorizontalAlignment.Stretch,
			HorizontalContentAlignment = HorizontalAlignment.Left,
			Content = content,
		};

		static Image LoadIcon(string iconKey)
		{
			if (string.IsNullOrEmpty(iconKey))
				return null;
			try {
				var icon = new Image {
					Source = PresentationResourceService.GetImageSource(iconKey),
					Width = 16,
					Height = 16,
				};
				return icon.Source == null ? null : icon;
			} catch (Exception ex) {
				AddInLog.Log.Warn("OpenLens: couldn't load menu icon '" + iconKey + "'. " + ex.Message);
				return null;
			}
		}
	}
}
