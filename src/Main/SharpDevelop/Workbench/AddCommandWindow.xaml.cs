using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.OptionPanels;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>Chooses a command for a menu or tool bar: by category, or by a word of its name in all categories.</summary>
sealed partial class AddCommandWindow : Window
{
	/// <param name="place">Shown behind the name when another command has the same name; null for none.</param>
	sealed class CommandView(ShortcutRow row, string icon, string place)
	{
		public string Key => row.Key;
		public string Name { get; } = place == null ? row.Name : row.Name + " (" + place + ")";
		public string Category { get; } = KeyboardShortcutsOptions.GetGroupName(row);
		public ImageSource Image => icon == null ? null : PresentationResourceService.GetBitmapSource(StringParser.Parse(icon));
		public override string ToString() => Name;
	}

	readonly List<CommandView> commands;

	public AddCommandWindow(WpfWorkbench workbench, string path)
	{
		InitializeComponent();
		var addIns = SD.AddInTree.AddIns;
		var entries = CommandBarCustomization.GetAddableCommands(addIns, path);
		var icons = entries.ToDictionary(e => e.Key, e => e.Items.Select(c => c.Properties["icon"]).FirstOrDefault(i => !string.IsNullOrEmpty(i)));
		var model = new KeyboardShortcutsModel(entries, new Dictionary<string, string>(), KeyboardShortcutsOptions.GetGroupLabels(addIns));
		var places = entries.ToDictionary(e => e.Key, e => e.ItemPaths);
		// The texts of some add-ins write the ellipsis as three dots.
		commands = model.Rows.GroupBy(row => row.Name.Replace("...", "\u2026"), StringComparer.CurrentCultureIgnoreCase)
			.SelectMany(same => same.Select(row => new CommandView(row, icons[row.Key], same.Count() == 1 ? null : GetPlace(row, places[row.Key]))))
			.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
		categoryList.ItemsSource = commands.Select(c => c.Category).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
		categoryList.SelectedIndex = 0;
		ShowCommands();
		Loaded += delegate { searchBox.Focus(); };

		// The menu, or the tool bar for a command that is only on one.
		string GetPlace(ShortcutRow row, IReadOnlyList<string> paths)
		{
			const string toolBars = CommandBarCustomization.ToolBarPath + "/";
			return row.Group == "Toolbars" && paths.FirstOrDefault(p => p.StartsWith(toolBars, StringComparison.Ordinal)) is { } path
				? workbench.GetToolBarName(path[toolBars.Length..].Split('/')[0]) : KeyboardShortcutsOptions.GetGroupName(row);
		}
	}

	/// <summary>The <see cref="ICSharpCode.Core.Presentation.CommandKey"/> of the chosen command.</summary>
	public string CommandKey => (commandList.SelectedItem as CommandView)?.Key;

	void ShowCommands()
	{
		string query = searchBox.Text.Trim();
		categoryList.IsEnabled = query.Length == 0;
		commandList.ItemsSource = commands.Where(c => query.Length == 0 ? c.Category == categoryList.SelectedItem as string : c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
		commandList.SelectedIndex = commandList.Items.Count > 0 ? 0 : -1;
		okButton.IsEnabled = commandList.SelectedItem != null;
	}

	void SearchChanged(object sender, TextChangedEventArgs e) => ShowCommands();

	void CategoryChanged(object sender, SelectionChangedEventArgs e) => ShowCommands();

	void CommandChanged(object sender, SelectionChangedEventArgs e) => okButton.IsEnabled = commandList.SelectedItem != null;

	/// <summary>Up and Down go through the commands found while the text stays in the box.</summary>
	void SearchKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key is not (Key.Up or Key.Down) || commandList.Items.Count == 0)
			return;
		commandList.SelectedIndex = Math.Clamp(commandList.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, commandList.Items.Count - 1);
		commandList.ScrollIntoView(commandList.SelectedItem);
		e.Handled = true;
	}

	void CommandDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(commandList, source) != null && commandList.SelectedItem != null)
			DialogResult = true;
	}

	void OkClick(object sender, RoutedEventArgs e) => DialogResult = true;
}
