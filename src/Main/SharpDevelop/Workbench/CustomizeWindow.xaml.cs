using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Commands;

namespace ICSharpCode.SharpDevelop.Workbench;

/// <summary>
/// Tools > Customize, as in Visual Studio: which tool bars are shown, and what is in the menus and on the tool bars. There is no Cancel: every change
/// is made in the window and in the file at once (doc/technotes/main-menu.md).
/// </summary>
sealed partial class CustomizeWindow : Window
{
	sealed class ToolBarView(CustomizeWindow window, string id)
	{
		public string Id { get; } = id;
		public string Name { get; } = window.workbench.GetToolBarName(id);
		public string Header => Name.Replace("_", "__");
		public bool IsVisible {
			get => window.workbench.IsToolBarVisible(Id);
			set => window.workbench.SetToolBarVisible(Id, value);
		}
		public override string ToString() => Name;
	}

	sealed record Bar(string Path, string Name)
	{
		public override string ToString() => Name;
	}

	sealed class RowView(CommandBarCustomization.Row row, string text)
	{
		public CommandBarCustomization.Row Row { get; } = row;
		public string Text => Row.IsSeparator ? null : text;
		public string Arrow => Row.IsMenu ? "\u25B8" : null;
		public ImageSource Image { get; } = row.Icon == null ? null : PresentationResourceService.GetBitmapSource(row.Icon);
		public Visibility LineVisibility => Row.IsSeparator ? Visibility.Visible : Visibility.Collapsed;
		public double MinHeight => Row.IsSeparator ? 9 : 20;
		// For screen readers.
		public override string ToString() => Row.IsSeparator ? GetText("Separator") : text;
	}

	readonly WpfWorkbench workbench;
	bool isFilling;

	public CustomizeWindow(WpfWorkbench workbench)
	{
		this.workbench = workbench;
		InitializeComponent();
		FillToolBars(null);
		FillBars();
	}

	static string GetText(string name) => ResourceService.GetString("Dialog.Customize." + name);

	// The tab Toolbars

	string SelectedToolBar => (toolBarList.SelectedItem as ToolBarView)?.Id;

	void FillToolBars(string selected)
	{
		var views = workbench.GetToolBarIds().Select(id => new ToolBarView(this, id)).ToList();
		toolBarList.ItemsSource = views;
		toolBarList.SelectedItem = views.Find(v => v.Id == selected) ?? views.FirstOrDefault();
		if (toolBarList.SelectedItem is { } item)
			toolBarList.ScrollIntoView(item);
		UpdateToolBarButtons();
	}

	void ToolBarSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateToolBarButtons();

	void UpdateToolBarButtons()
	{
		string id = SelectedToolBar;
		bool isOwn = id?.StartsWith(CommandBarsFile.UserPrefix, StringComparison.Ordinal) == true;
		renameToolBarButton.IsEnabled = deleteToolBarButton.IsEnabled = isOwn;
		resetToolBarButton.IsEnabled = id != null && !isOwn && CommandBarCustomization.Current.IsChanged(PathOf(id));
	}

	static string PathOf(string toolBar) => CommandBarCustomization.ToolBarPath + "/" + toolBar;

	void ToolBarListKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key != Key.Space || toolBarList.SelectedItem is not ToolBarView view)
			return;
		view.IsVisible = !view.IsVisible;
		FillToolBars(view.Id);
		e.Handled = true;
	}

	/// <summary>Asks for a name no other tool bar has; null when the user cancels.</summary>
	string AskName(string title, string name, string id)
	{
		while (true) {
			name = SD.MessageService.ShowInputBox(GetText(title), GetText("ToolbarName"), name)?.Trim();
			if (string.IsNullOrEmpty(name))
				return null;
			string wanted = name;
			if (!workbench.GetToolBarIds().Any(other => other != id && string.Equals(workbench.GetToolBarName(other), wanted, StringComparison.CurrentCultureIgnoreCase)))
				return name;
			SD.MessageService.ShowMessage(string.Format(GetText("NameExists"), name));
		}
	}

	void NewToolBarClick(object sender, RoutedEventArgs e)
	{
		var names = workbench.GetToolBarIds().Select(workbench.GetToolBarName).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
		string proposed = Enumerable.Range(1, int.MaxValue).Select(n => string.Format(GetText("CustomName"), n)).First(n => !names.Contains(n));
		if (AskName("NewToolbar", proposed, null) is not { } name)
			return;
		FillToolBars(workbench.AddToolBar(name));
		FillBars();
	}

	void RenameToolBarClick(object sender, RoutedEventArgs e)
	{
		string id = SelectedToolBar;
		if (AskName("RenameToolbar", workbench.GetToolBarName(id), id) is not { } name)
			return;
		workbench.RenameToolBar(id, name);
		FillToolBars(id);
		FillBars();
	}

	void DeleteToolBarClick(object sender, RoutedEventArgs e)
	{
		string id = SelectedToolBar;
		if (!SD.MessageService.AskQuestion(string.Format(ResourceService.GetString("ProjectBrowser.Delete.One"), workbench.GetToolBarName(id))))
			return;
		workbench.DeleteToolBar(id);
		FillToolBars(null);
		FillBars();
	}

	void ResetToolBarClick(object sender, RoutedEventArgs e)
	{
		string id = SelectedToolBar;
		if (!SD.MessageService.AskQuestion(string.Format(GetText("ResetQuestion"), workbench.GetToolBarName(id))))
			return;
		CommandBarCustomization.Change(file => file.Reset(PathOf(id)));
		workbench.ShowCommandBarChanges(PathOf(id));
		UpdateToolBarButtons();
		FillRows(null);
	}

	// The tab Commands

	Bar SelectedBar => (toolBarOption.IsChecked == true ? toolBarBox : menuBox).SelectedItem as Bar;

	IEnumerable<Bar> GetMenus(string path, string prefix)
	{
		foreach (var row in CommandBarCustomization.GetRows(path, workbench).Where(r => r.IsMenu)) {
			string name = prefix + (row.Label ?? row.Item.Id);
			yield return new Bar(row.Path, name);
			foreach (var menu in GetMenus(row.Path, name + " | "))
				yield return menu;
		}
	}

	/// <summary>The menus and tool bars to choose from; the choice stays if it is still there.</summary>
	void FillBars()
	{
		isFilling = true;
		Fill(menuBox, GetMenus(CommandCatalog.MainMenuPath, "").Prepend(new Bar(CommandCatalog.MainMenuPath, GetText("MenuBar"))));
		Fill(toolBarBox, workbench.GetToolBarIds().Select(id => new Bar(PathOf(id), workbench.GetToolBarName(id))));
		isFilling = false;
		FillRows(SelectedRow?.Row.Item.Id);

		static void Fill(ComboBox box, IEnumerable<Bar> bars)
		{
			string selected = (box.SelectedItem as Bar)?.Path;
			var list = bars.ToList();
			box.ItemsSource = list;
			box.SelectedItem = list.Find(b => b.Path == selected) ?? list.FirstOrDefault();
		}
	}

	void BarChanged(object sender, RoutedEventArgs e)
	{
		if (isFilling || rowList == null)
			return;
		// Choosing a menu or a tool bar in its list switches to it.
		if (sender is ComboBox box)
			(box == toolBarBox ? toolBarOption : menuOption).IsChecked = true;
		FillRows(null);
	}

	RowView SelectedRow => rowList.SelectedItem as RowView;

	List<RowView> Rows => (List<RowView>)rowList.ItemsSource;

	void FillRows(string selected)
	{
		var bar = SelectedBar;
		if (bar == null) {
			rowList.ItemsSource = new List<RowView>();
		} else {
			// A control has no text in the AddIn tree; what it shows as its tool tip names it.
			string toolBar = bar.Path.StartsWith(CommandBarCustomization.ToolBarPath + "/", StringComparison.Ordinal) ? bar.Path.Substring(CommandBarCustomization.ToolBarPath.Length + 1) : null;
			rowList.ItemsSource = CommandBarCustomization.GetRows(bar.Path, workbench).Select(row => new RowView(row, row.Label ?? NameOf(row, toolBar))).ToList();
		}
		rowList.SelectedItem = Rows.Find(r => r.Row.Item.Id == selected) ?? Rows.FirstOrDefault();
		if (rowList.SelectedItem is { } item)
			rowList.ScrollIntoView(item);
		UpdateRowButtons();
	}

	string NameOf(CommandBarCustomization.Row row, string toolBar)
	{
		if (row.IsList)
			return GetText("List");
		if (row.Item.Id == "LaunchTarget")
			return GetText("DebugTarget");
		string type = row.Item.Id;
		return toolBar == null ? type : workbench.GetToolBarControls(toolBar).FirstOrDefault(c => c.GetType().FullName == type)?.ToolTip as string ?? type;
	}

	void RowSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateRowButtons();

	void UpdateRowButtons()
	{
		int index = rowList.SelectedIndex;
		deleteButton.IsEnabled = index >= 0;
		moveUpButton.IsEnabled = index > 0;
		moveDownButton.IsEnabled = index >= 0 && index < Rows.Count - 1;
		beginGroupBox.IsEnabled = index > 0 && !Rows[index].Row.IsSeparator;
		beginGroupBox.IsChecked = beginGroupBox.IsEnabled && Rows[index - 1].Row.IsSeparator;
	}

	/// <summary>Changes the items of the chosen bar and shows the result in the window and here.</summary>
	/// <param name="selected">The id of the item to select then.</param>
	void Change(Action<List<CommandBarItem>, string> edit, string selected)
	{
		string path = SelectedBar.Path;
		CommandBarCustomization.ChangeItems(path, workbench, edit);
		workbench.ShowCommandBarChanges(path);
		// A menu may have come or gone, so the lists to choose from too.
		FillBars();
		FillRows(selected);
		UpdateToolBarButtons();
	}

	void RowListKeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Delete && SelectedRow != null)
			DeleteClick(sender, e);
		else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey is Key.Up or Key.Down && SelectedRow != null)
			Move(e.SystemKey == Key.Up ? -1 : 1);
		else
			return;
		e.Handled = true;
	}

	void DeleteClick(object sender, RoutedEventArgs e)
	{
		int index = rowList.SelectedIndex;
		string id = SelectedRow.Row.Item.Id;
		string next = Rows.ElementAtOrDefault(index + 1)?.Row.Item.Id ?? Rows.ElementAtOrDefault(index - 1)?.Row.Item.Id;
		Change((items, _) => items.RemoveAll(i => i.Id == id), next);
	}

	void MoveUpClick(object sender, RoutedEventArgs e) => Move(-1);

	void MoveDownClick(object sender, RoutedEventArgs e) => Move(1);

	void Move(int offset)
	{
		string id = SelectedRow.Row.Item.Id;
		Change((items, _) => {
			int index = items.FindIndex(i => i.Id == id);
			if (index < 0 || index + offset < 0 || index + offset >= items.Count)
				return;
			(items[index], items[index + offset]) = (items[index + offset], items[index]);
		}, id);
	}

	void BeginGroupClick(object sender, RoutedEventArgs e)
	{
		string id = SelectedRow.Row.Item.Id;
		bool begins = beginGroupBox.IsChecked == true;
		string line = Rows[rowList.SelectedIndex - 1].Row.Item.Id;
		Change((items, newId) => {
			int index = items.FindIndex(i => i.Id == id);
			if (!begins)
				items.RemoveAll(i => i.Id == line);
			else if (index > 0)
				items.Insert(index, new CommandBarItem { Id = newId, IsSeparator = true });
		}, id);
	}

	void AddCommandClick(object sender, RoutedEventArgs e)
	{
		if (SelectedBar == null)
			return;
		var dialog = new AddCommandWindow { Owner = this };
		if (dialog.ShowDialog() != true || dialog.CommandKey is not { } command)
			return;
		string before = SelectedRow?.Row.Item.Id;
		string added = null;
		// As Visual Studio: in front of the selected one.
		Change((items, newId) => {
			added = newId;
			items.Insert(Math.Max(0, items.FindIndex(i => i.Id == before)), new CommandBarItem { Id = added, Command = command });
		}, null);
		FillRows(added);
	}

	void ResetAllClick(object sender, RoutedEventArgs e)
	{
		if (!SD.MessageService.AskQuestion(GetText("ResetAllQuestion")))
			return;
		workbench.ResetCommandBars();
		FillToolBars(SelectedToolBar);
		FillBars();
	}

	void KeyboardClick(object sender, RoutedEventArgs e) => OptionsCommand.ShowOptions("Keyboard");

	void CloseClick(object sender, RoutedEventArgs e) => Close();
}
