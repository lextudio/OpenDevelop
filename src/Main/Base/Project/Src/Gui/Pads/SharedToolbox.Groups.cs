// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ICSharpCode.SharpDevelop.Gui
{
	/// <summary>The groups of the Toolbox fold. At first only that of the common controls is open. What the user opens or folds stays so until
	/// the IDE is closed; a search opens every group that has a result, and changes nothing for later.</summary>
	public sealed partial class SharedToolbox
	{
		readonly HashSet<string> openAtFirst = new(StringComparer.Ordinal);
		readonly Dictionary<string, bool> groupChoices = new(StringComparer.Ordinal);
		readonly HashSet<string> foldedInSearch = new(StringComparer.Ordinal);
		// A refresh of the list makes its rows and headers anew, so the state is not kept in them.
		readonly Dictionary<string, ToolboxGroup> groups = new(StringComparer.Ordinal);

		/// <summary>Names a group that is open until the user folds it. Where a designer shows none of these, its first group is open.</summary>
		public void OpenAtFirst(string categoryName)
		{
			openAtFirst.Add(categoryName);
			UpdateGroups();
		}

		public bool IsGroupOpen(string categoryName)
		{
			if (filterText.Length > 0) return !foldedInSearch.Contains(categoryName);
			if (groupChoices.TryGetValue(categoryName, out var isOpen)) return isOpen;
			var shown = itemsView.View.Groups?.OfType<CollectionViewGroup>().Select(group => group.Name as string).ToList() ?? [];
			return shown.Any(openAtFirst.Contains) ? openAtFirst.Contains(categoryName) : shown.FirstOrDefault() == categoryName;
		}

		public void SetGroupOpen(string categoryName, bool isOpen)
		{
			if (filterText.Length == 0) groupChoices[categoryName] = isOpen;
			else if (isOpen) foldedInSearch.Remove(categoryName);
			else foldedInSearch.Add(categoryName);
			UpdateGroups();
		}

		void RenameGroups(Dictionary<string, string> renamed)
		{
			foreach (var names in new[] { openAtFirst, foldedInSearch }) {
				var current = names.Select(name => renamed.GetValueOrDefault(name, name)).ToList();
				names.Clear();
				names.UnionWith(current);
			}
			var choices = groupChoices.ToList();
			groupChoices.Clear();
			foreach (var (name, isOpen) in choices) groupChoices[renamed.GetValueOrDefault(name, name)] = isOpen;
			groups.Clear();
		}

		void UpdateGroups()
		{
			foreach (var group in groups.Values) group.Update();
		}

		ToolboxGroup GroupOf(string categoryName)
			=> groups.TryGetValue(categoryName, out var group) ? group : groups[categoryName] = new ToolboxGroup(this, categoryName);

		sealed class ToolboxGroup(SharedToolbox toolbox, string name) : INotifyPropertyChanged
		{
			public string Name => name;
			public bool IsOpen {
				get => toolbox.IsGroupOpen(name);
				set => toolbox.SetGroupOpen(name, value);
			}
			public event PropertyChangedEventHandler PropertyChanged;
			public void Update() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
		}

		sealed class GroupConverter(SharedToolbox toolbox) : IValueConverter
		{
			public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is string name ? toolbox.GroupOf(name) : null;
			public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
		}

		/// <summary>Looks like the categories of the Properties pad.</summary>
		GroupStyle CreateGroupStyle()
		{
			var strip = new FrameworkElementFactory(typeof(Border));
			strip.SetResourceReference(Border.BackgroundProperty, "Border");
			strip.SetValue(UIElement.OpacityProperty, 0.45);

			var header = new FrameworkElementFactory(typeof(ToggleButton), "Header");
			header.SetBinding(FrameworkElement.DataContextProperty, new Binding("Name") { Converter = new GroupConverter(this) });
			header.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(ToolboxGroup.IsOpen)) { Mode = BindingMode.TwoWay });
			header.SetBinding(ContentControl.ContentProperty, new Binding(nameof(ToolboxGroup.Name)));
			header.SetValue(FrameworkElement.OverridesDefaultStyleProperty, true);
			header.SetValue(Control.TemplateProperty, CreateHeaderTemplate());
			// The arrow keys go from row to row.
			header.SetValue(UIElement.FocusableProperty, false);

			var top = new FrameworkElementFactory(typeof(Grid));
			top.SetValue(FrameworkElement.HeightProperty, 24d);
			top.AppendChild(strip);
			top.AppendChild(header);

			var panel = new FrameworkElementFactory(typeof(StackPanel));
			panel.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 0, 1));
			panel.AppendChild(top);
			panel.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter), "Rows"));

			var template = new ControlTemplate(typeof(GroupItem)) { VisualTree = panel };
			var folded = new Trigger { SourceName = "Header", Property = ToggleButton.IsCheckedProperty, Value = false };
			folded.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "Rows"));
			template.Triggers.Add(folded);
			var style = new Style(typeof(GroupItem));
			style.Setters.Add(new Setter(Control.TemplateProperty, template));
			return new GroupStyle { ContainerStyle = style };
		}

		static ControlTemplate CreateHeaderTemplate()
		{
			static FrameworkElementFactory Arrow(string name, string data)
			{
				var arrow = new FrameworkElementFactory(typeof(Path), name);
				arrow.SetValue(Path.DataProperty, Geometry.Parse(data));
				arrow.SetResourceReference(Shape.FillProperty, "Foreground");
				arrow.SetValue(FrameworkElement.WidthProperty, 14d);
				arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
				arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
				return arrow;
			}

			var text = new FrameworkElementFactory(typeof(TextBlock));
			text.SetBinding(TextBlock.TextProperty, new Binding(nameof(ToolboxGroup.Name)));
			text.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
			text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
			text.SetValue(FrameworkElement.MarginProperty, new Thickness(16, 0, 4, 0));
			text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

			// The whole width takes the mouse.
			var face = new FrameworkElementFactory(typeof(Grid));
			face.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
			face.AppendChild(Arrow("Closed", "M 5 0 L 9 4 L 5 8 Z"));
			face.AppendChild(Arrow("Open", "M 3 0 L 11 0 L 7 4 Z"));
			face.AppendChild(text);

			var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = face };
			foreach (var (isOpen, hidden) in new[] { (true, "Closed"), (false, "Open") }) {
				var trigger = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = isOpen };
				trigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, hidden));
				template.Triggers.Add(trigger);
			}
			return template;
		}

		static bool IsInGroupHeader(object source)
		{
			for (var node = source as DependencyObject; node is Visual; node = VisualTreeHelper.GetParent(node))
				if (node is ToggleButton) return true;
			return false;
		}
	}
}
