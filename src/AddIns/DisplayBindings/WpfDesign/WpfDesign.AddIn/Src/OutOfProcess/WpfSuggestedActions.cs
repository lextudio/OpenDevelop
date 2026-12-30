#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;

using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.WpfDesign.AddIn.OutOfProcess
{
	/// <summary>
	/// The light bulb beside the selected element: its most used properties, with the editors of the Properties pad, and a tab that
	/// binds one of them.
	/// </summary>
	sealed class WpfSuggestedActions
	{
		const double GlyphSize = 16;

		// In the order they are shown. An element offers those it has.
		static readonly string[] commonProperties = {
			"Text", "Content", "Header", "Source", "Stretch", "Command", "IsChecked", "IsReadOnly", "SelectedIndex", "ShowSampleData", "TextWrapping",
			"TextAlignment", "Orientation", "RowDefinitions", "ColumnDefinitions", "FontSize", "Foreground", "Background", "BorderBrush",
			"BorderThickness", "CornerRadius", "HorizontalAlignment", "VerticalAlignment", "Margin"
		};
		static readonly string[] bindableProperties = {
			"Text", "Content", "Header", "Source", "ItemsSource", "SelectedItem", "SelectedValue", "IsChecked", "Value", "Command", "CommandParameter",
			"DataContext", "IsEnabled", "Visibility", "Foreground", "Background", "ToolTip"
		};
		// What the design host accepts as {Binding path}.
		static readonly Regex bindingPath = new(@"^[\w.\[\]()]*$");

		readonly Func<WpfSurfaceElementPropertyAdapter?> selectedElement;
		readonly Popup popup;
		readonly PropertyGrid grid = new() {
			ShowSearchBox = false, ShowSortOptions = false, ShowTitle = false, ShowSummary = false, IsCategorized = false,
			BorderThickness = new Thickness(0), Width = 320
		};
		readonly ComboBox bindingTarget = new() { Margin = new Thickness(0, 2, 0, 8) };
		readonly TextBox bindingText = new() { Margin = new Thickness(0, 2, 0, 8) };
		readonly Button bindButton = new() { MinWidth = 75, Margin = new Thickness(0, 0, 8, 0) };
		readonly Button removeButton = new() { MinWidth = 75 };
		readonly TabControl tabs = new();
		string? elementId;

		public WpfSuggestedActions(Func<WpfSurfaceElementPropertyAdapter?> selectedElement)
		{
			this.selectedElement = selectedElement;
			Glyph = new Border {
				Width = GlyphSize, Height = GlyphSize, Cursor = Cursors.Hand, Visibility = Visibility.Collapsed,
				Background = ThemeBrush.Get(SystemColors.WindowBrushKey),
				ToolTip = ResourceService.GetString("WpfDesign.SuggestedActions.ToolTip"),
				Child = new Image { Source = PresentationResourceService.GetImageSource("Icons.16x16.IntellisenseLightBulb") }
			};
			// On the release: a popup that opens on the press closes with the release, which is outside of it.
			var isPressed = false;
			Glyph.MouseLeftButtonDown += (_, e) => e.Handled = isPressed = true;
			Glyph.MouseLeave += (_, _) => isPressed = false;
			Glyph.MouseLeftButtonUp += (_, e) => {
				if (!isPressed) return;
				isPressed = false;
				e.Handled = true;
				Open();
			};
			tabs.Items.Add(new TabItem { Header = ResourceService.GetString("WpfDesign.SuggestedActions.Properties"), Content = grid });
			tabs.Items.Add(new TabItem { Header = ResourceService.GetString("WpfDesign.SuggestedActions.Binding"), Content = CreateBindingTab() });
			popup = new Popup {
				PlacementTarget = Glyph, Placement = PlacementMode.Right, StaysOpen = false, AllowsTransparency = true,
				Child = new Border {
					Background = ThemeBrush.Get(SystemColors.WindowBrushKey), BorderBrush = ThemeBrush.Get(SystemColors.ActiveBorderBrushKey),
					BorderThickness = new Thickness(1), Padding = new Thickness(4), Child = tabs
				}
			};
			popup.Closed += (_, _) => grid.SelectedObject = null;
		}

		public FrameworkElement Glyph { get; }

		public bool IsOpen => popup.IsOpen;

		internal PropertyGrid Grid => grid;

		FrameworkElement CreateBindingTab()
		{
			bindButton.Content = ResourceService.GetString("WpfDesign.SuggestedActions.Bind");
			removeButton.Content = DesignerText.Button("Global.RemoveButtonText", "Remove");
			bindingTarget.SelectionChanged += (_, _) => ShowBinding();
			bindingText.TextChanged += (_, _) => bindButton.IsEnabled = bindingPath.IsMatch(bindingText.Text.Trim());
			bindingText.KeyDown += (_, e) => {
				if (e.Key != Key.Enter)
					return;
				e.Handled = true;
				Bind();
			};
			bindButton.Click += (_, _) => Bind();
			removeButton.Click += (_, _) => RemoveBinding();
			return new StackPanel {
				Width = 320, Margin = new Thickness(8),
				Children = {
					new TextBlock { Text = ResourceService.GetString("WpfDesign.SuggestedActions.Property") }, bindingTarget,
					new TextBlock { Text = ResourceService.GetString("WpfDesign.SuggestedActions.Path") }, bindingText,
					new StackPanel { Orientation = Orientation.Horizontal, Children = { bindButton, removeButton } }
				}
			};
		}

		/// <summary>Follows the selection: <paramref name="node"/> is the one selected element, or null when the light bulb has nothing to offer.</summary>
		public void Update(DesignerElementNode? node)
		{
			var offered = node != null && node.Properties.Any(property => commonProperties.Contains(property.Name));
			Glyph.Visibility = offered ? Visibility.Visible : Visibility.Collapsed;
			if (!popup.IsOpen)
				return;
			if (offered && node!.Id == elementId)
				Fill();
			else
				popup.IsOpen = false;
		}

		public bool Open()
		{
			if (Glyph.Visibility != Visibility.Visible)
				return false;
			tabs.SelectedIndex = 0;
			bindingTarget.SelectedItem = null;
			if (!Fill())
				return false;
			popup.IsOpen = true;
			return true;
		}

		bool Fill()
		{
			if (selectedElement() is not { } element)
				return false;
			elementId = element.ElementId;
			element.ShownProperties = commonProperties;
			grid.SelectedObject = element;
			grid.Height = Math.Min(360, 12 + 27 * element.GetProperties().Count);

			var target = bindingTarget.SelectedItem as string;
			var names = bindableProperties.Where(name => element.FindProperty(name) != null).ToArray();
			bindingTarget.ItemsSource = names;
			bindingTarget.SelectedItem = target != null && names.Contains(target) ? target
				: names.FirstOrDefault(element.HasBinding) ?? names.FirstOrDefault();
			ShowBinding();
			return true;
		}

		void ShowBinding()
		{
			var bound = Element is { } element && bindingTarget.SelectedItem is string name && element.HasBinding(name);
			bindingText.Text = bound ? Element!.FindProperty((string)bindingTarget.SelectedItem)!.Value : "";
			removeButton.IsEnabled = bound;
		}

		WpfSurfaceElementPropertyAdapter? Element => grid.SelectedObject as WpfSurfaceElementPropertyAdapter;

		void Bind()
		{
			var path = bindingText.Text.Trim();
			if (Element is not { } element || bindingTarget.SelectedItem is not string name || !bindingPath.IsMatch(path))
				return;
			// An existing Binding keeps its other options.
			if (element.HasBinding(name))
				element.SetBindingPath(name, path);
			else
				element.SetProperty(name, path.Length == 0 ? "{Binding}" : "{Binding " + path + "}");
		}

		void RemoveBinding()
		{
			if (Element is { } element && bindingTarget.SelectedItem is string name && element.HasBinding(name))
				element.ResetProperty(name);
		}

		/// <summary>Types into the Binding tab and presses its button, for tests; false when the tab does not offer that.</summary>
		internal bool InputBinding(string property, string? path)
		{
			tabs.SelectedIndex = 1;
			bindingTarget.SelectedItem = property;
			if (bindingTarget.SelectedItem as string != property)
				return false;
			var button = path == null ? removeButton : bindButton;
			if (path != null)
				bindingText.Text = path;
			if (!button.IsEnabled)
				return false;
			button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			return true;
		}
	}
}
