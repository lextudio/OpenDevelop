using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The Properties pad's selected object: a component of a form, for the editors that change its code.</summary>
	interface IFormsComponentRow
	{
		FormsDesignerViewContent View { get; }
		string Name { get; }
	}

	/// <summary>A property, the settings of its type, and the name of the one it reads (empty for none).</summary>
	sealed record SettingChoice(string Property, IReadOnlyList<ProjectSetting> Settings)
	{
		public string Chosen { get; set; } = "";
	}

	/// <summary>The row "(ApplicationSettings)": which properties read a setting, and a button for the dialog that chooses them.</summary>
	public sealed class SettingsBindingEditor : ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			var value = new TextBlock { Margin = new Thickness(5, 0, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
			var binding = new Binding("Value") { Source = propertyItem, Mode = BindingMode.OneWay };
			BindingOperations.SetBinding(value, TextBlock.TextProperty, binding);
			// Several bound properties are longer than the row.
			BindingOperations.SetBinding(value, FrameworkElement.ToolTipProperty, binding);
			return FormsRowEditor.Create(value, async owner => {
				if (propertyItem.Instance is not IFormsComponentRow row) return;
				var choices = row.View.SettingChoices(row.Name);
				var before = choices.Select(choice => choice.Chosen).ToList();
				if (!FormsRowEditor.Show(new SettingsBindingDialog(row.Name, choices), owner)) return;
				var changes = choices.Where((choice, index) => choice.Chosen != before[index])
					.Select(choice => (choice.Property, choice.Settings.FirstOrDefault(setting => setting.Name == choice.Chosen))).ToList();
				if (changes.Count > 0) await row.View.SetSettingsAsync(row.Name, changes);
			});
		}
	}

	/// <summary>One box for each property that a setting of the project fits.</summary>
	sealed class SettingsBindingDialog : Window
	{
		public SettingsBindingDialog(string componentName, IReadOnlyList<SettingChoice> choices)
		{
			Title = DesignerText.Get("Designer.Settings.Title", "Application Settings") + " - " + componentName;
			Width = 440;
			Height = 400;
			WindowStartupLocation = WindowStartupLocation.CenterOwner;
			ShowInTaskbar = false;
			ResizeMode = ResizeMode.CanResizeWithGrip;
			SetResourceReference(BackgroundProperty, "ToolWindowBackground");

			var none = DesignerText.Get("Designer.Properties.None", "(none)");
			var rows = new Grid();
			rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
			rows.ColumnDefinitions.Add(new ColumnDefinition());
			foreach (var choice in choices) {
				var label = new TextBlock { Text = choice.Property, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
				var box = new ComboBox { Margin = new Thickness(0, 2, 4, 2) };
				System.Windows.Automation.AutomationProperties.SetName(box, choice.Property);
				System.Windows.Automation.AutomationProperties.SetAutomationId(box, choice.Property);
				// The setting that the code names may be gone from the project, or have another type now.
				var names = new[] { "" }.Concat(choice.Settings.Select(setting => setting.Name).Append(choice.Chosen).Where(name => name.Length > 0)
					.Distinct().OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)).ToList();
				foreach (var name in names) box.Items.Add(name.Length == 0 ? none : name);
				box.SelectedIndex = names.IndexOf(choice.Chosen);
				box.SelectionChanged += (_, _) => choice.Chosen = names[box.SelectedIndex];
				Grid.SetRow(label, rows.RowDefinitions.Count);
				Grid.SetRow(box, rows.RowDefinitions.Count);
				Grid.SetColumn(box, 1);
				rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				rows.Children.Add(label);
				rows.Children.Add(box);
			}
			var body = new DockPanel { Margin = new Thickness(10) };
			var footer = FormsRowEditor.Footer(this, out _);
			DockPanel.SetDock(footer, Dock.Bottom);
			body.Children.Add(footer);
			body.Children.Add(choices.Count > 0 ? new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
				: new TextBlock { Text = DesignerText.Get("Designer.Settings.NoneFits", "No setting of the project has the type of a property of this component."), TextWrapping = TextWrapping.Wrap });
			Content = body;
		}
	}
}
