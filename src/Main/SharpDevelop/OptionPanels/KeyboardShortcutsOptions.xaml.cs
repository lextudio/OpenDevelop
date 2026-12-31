using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.IO;
using System.Windows.Automation;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.OptionPanels
{
	/// <summary>
	/// The Keyboard page: a working copy of the shortcuts (<see cref="KeyboardShortcutsModel"/>) that is written through the
	/// <see cref="KeyBindingService"/> only when the dialog's OK is pressed. doc/technotes/keyboard-shortcuts.md.
	/// </summary>
	partial class KeyboardShortcutsOptions : OptionPanel, IFillsOptionPanelHeight
	{
		const string ResourcePrefix = "${res:Dialog.Options.IDEOptions.Keyboard.";

		/// <summary>One row of the list; the model row it shows is the truth, this only formats it.</summary>
		sealed class RowView : INotifyPropertyChanged
		{
			readonly KeyboardShortcutsModel model;
			public RowView(KeyboardShortcutsModel model, ShortcutRow row) { this.model = model; Row = row; }

			public ShortcutRow Row { get; private set; }
			public string Name { get { return Row.Name; } }
			public string Group { get { return Row.Group; } }
			public string GroupName { get { return GetGroupName(Row); } }
			public string Shortcut { get { return Row.Gesture ?? Text("None}"); } }
			public string Default { get { return Row.DefaultGesture ?? ""; } }
			public string ScopeName { get { return Row.IsRouted ? Text("BuiltIn}") : Row.Scope == KeyboardShortcutsModel.WorkbenchScope ? Text("Workbench}") : GroupName; } }
			public bool HasConflict { get { return model.ConflictsOf(Row).Count > 0; } }
			public string Mark { get { return HasConflict ? "!" : Row.IsCustomized ? "*" : ""; } }

			public event PropertyChangedEventHandler PropertyChanged;
			public void Refresh()
			{
				if (PropertyChanged != null)
					PropertyChanged(this, new PropertyChangedEventArgs(null));
			}
		}

		static string Text(string key)
		{
			return StringParser.Parse(ResourcePrefix + key);
		}

		/// <summary>The heading of a command in the user's language.</summary>
		internal static string GetGroupName(ShortcutRow row)
		{
			switch (row.Group) {
				case "Toolbars": return Text("Group.Toolbars}");
				case "Pads": return Text("Group.Pads}");
				case "Designer": return Text("Group.Designer}");
				case "OpenFileTab": return Text("Group.DocumentTabs}");
				case "Extensibility": return Text("Group.ContextMenus}"); // the menus that add-ins show themselves
				case "ModuleContextMenu": return ExternalCommand.Localize("MainWindow.Windows.Debug.Modules", row.GroupName);
				case "Terminal": return ExternalCommand.Localize("Terminal.Options.Title", row.GroupName); // a text of the add-in
				case EditorKeyBindings.Scope:
				case "TextEditor":
				case "AvalonEdit": return StringParser.Parse("${res:Dialog.Options.IDEOptions.TextEditorOptionsText}");
				default: return row.GroupName;
			}
		}

		/// <summary>The labels of the main menus and the titles of the pads, which are the headings of most commands.</summary>
		internal static IReadOnlyDictionary<string, string> GetGroupLabels(IReadOnlyList<AddIn> addIns)
		{
			return CommandCatalog.MainMenuLabels(addIns).Concat(CommandCatalog.PadTitles(addIns)).DistinctBy(label => label.Key).ToDictionary(label => label.Key, label => label.Value);
		}

		readonly KeySchemesModel schemes;
		/// <summary>The shortcuts of the scheme that is chosen now.</summary>
		KeyboardShortcutsModel model;
		List<RowView> views;
		ICollectionView collection;
		bool showingSchemes;

		public KeyboardShortcutsOptions()
		{
			InitializeComponent();
			var addIns = SD.AddInTree.AddIns;
			schemes = new KeySchemesModel(CommandCatalog.Build(addIns, ExternalCommands.All()), KeyBindingService.Default, GetGroupLabels(addIns));
			schemeLabel.Content = SchemeText("Scheme", "Scheme:");
			saveSchemeButton.Content = SchemeText("SaveScheme", "Save As...");
			AutomationProperties.SetName(schemeBox, SchemeText("Scheme", "Scheme:"));
			ShowSchemes();
		}

		static string SchemeText(string key, string fallback)
		{
			return ExternalCommand.Localize("Dialog.Options.IDEOptions.Keyboard." + key, fallback);
		}

		/// <summary>Shows the list of schemes and the shortcuts of the chosen one.</summary>
		void ShowSchemes()
		{
			showingSchemes = true;
			schemeBox.Items.Clear();
			foreach (KeyBindingScheme scheme in schemes.Schemes)
				schemeBox.Items.Add(new ComboBoxItem { Content = KeyBindingSchemes.DisplayName(scheme.Id), Tag = scheme.Id, IsSelected = scheme.Id == schemes.ActiveId });
			showingSchemes = false;
			ShowModel();
		}

		void ShowModel()
		{
			deleteSchemeButton.IsEnabled = schemes.CanDelete;
			model = schemes.Active;
			views = model.Rows.Select(r => new RowView(model, r)).ToList();
			collection = CollectionViewSource.GetDefaultView(views);
			collection.GroupDescriptions.Add(new PropertyGroupDescription("GroupName"));
			collection.SortDescriptions.Add(new SortDescription("GroupName", ListSortDirection.Ascending));
			collection.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
			collection.Filter = Accept;
			commandList.ItemsSource = collection;
			captureBox.Text = "";
			ShowDetails();
			ShowUnknown();
		}

		void SchemeChanged(object sender, SelectionChangedEventArgs e)
		{
			if (showingSchemes || (schemeBox.SelectedItem as ComboBoxItem)?.Tag is not string id)
				return;
			schemes.Select(id);
			ShowModel();
		}

		void SaveSchemeClick(object sender, RoutedEventArgs e)
		{
			string name = "";
			while (true) {
				name = SD.MessageService.ShowInputBox(SchemeText("SaveScheme.Title", "Save Keyboard Scheme"), "${res:Global.Name}:", name);
				if (string.IsNullOrWhiteSpace(name))
					return;
				if (schemes.IsFree(name))
					break;
				SD.MessageService.ShowError(string.Format(SchemeText("SchemeExists", "There is already a scheme named \"{0}\"."), name.Trim()));
			}
			schemes.SaveAs(name);
			ShowSchemes();
		}

		void DeleteSchemeClick(object sender, RoutedEventArgs e)
		{
			if (SD.MessageService.AskQuestion(string.Format(SchemeText("DeleteSchemeQuestion", "Delete the scheme \"{0}\"?"), schemes.ActiveId))) {
				schemes.Delete();
				ShowSchemes();
			}
		}

		void UnknownToggled(object sender, RoutedEventArgs e)
		{
			RaiseMinimumContentHeightChanged();
		}

		/// <summary>Overrides of commands that are not loaded: listed so they can be seen and removed (they would apply again if their AddIn came back).</summary>
		void ShowUnknown()
		{
			var unknown = model.UnknownOverrides;
			unknownExpander.Visibility = unknown.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
			RaiseMinimumContentHeightChanged();
			unknownHeader.Text = string.Format(Text("Unknown.Header}"), unknown.Count);
			unknownList.Items.Clear();
			foreach (UnknownOverride item in unknown) {
				string key = item.Key;
				var remove = new Button { Content = Text("Remove}"), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
				AutomationProperties.SetName(remove, Text("Remove}") + " " + key);
				remove.Click += delegate { model.RemoveUnknown(key); ShowUnknown(); };
				var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
				line.Children.Add(new TextBlock {
					Text = key + "  " + (string.IsNullOrEmpty(item.Gesture) ? Text("None}") : item.Gesture),
					VerticalAlignment = VerticalAlignment.Center
				});
				line.Children.Add(remove);
				unknownList.Items.Add(line);
			}
		}

		public override bool SaveOptions()
		{
			if (schemes.IsDirty)
				schemes.Commit(KeyBindingService.Default);
			return base.SaveOptions();
		}

		/// <summary>
		/// The height the page needs, measured at the default dialog size: the parts that do not shrink (description, scheme, search, details, buttons, margins) are about 180 px
		/// and the list gives way down to its MinHeight of 100 px. Some headroom is added for wrapped text (translated strings, narrow dialog). The section of overrides for
		/// commands that are not loaded adds its header (about 26 px) when it is shown and its list (up to 80 px) when it is open. Below this the dialog scrolls the whole page;
		/// the dialog's own MinHeight keeps that from happening in practice.
		/// </summary>
		public double MinimumContentHeight {
			get {
				double height = 340;
				if (unknownExpander.Visibility == Visibility.Visible) {
					height += 26;
					if (unknownExpander.IsExpanded)
						height += 80;
				}
				return height;
			}
		}

		public event EventHandler MinimumContentHeightChanged;

		void RaiseMinimumContentHeightChanged()
		{
			if (MinimumContentHeightChanged != null)
				MinimumContentHeightChanged(this, EventArgs.Empty);
		}

		RowView Selected { get { return commandList.SelectedItem as RowView; } }

		bool Accept(object item)
		{
			var view = (RowView)item;
			switch ((filterBox.SelectedItem as ComboBoxItem)?.Tag as string) {
				case "Customized": if (!view.Row.IsCustomized) return false; break;
				case "Unassigned": if (view.Row.Gesture != null) return false; break;
				case "Conflicts": if (!view.HasConflict) return false; break;
			}
			string query = searchBox.Text == null ? "" : searchBox.Text.Trim();
			if (query.Length == 0)
				return true;
			if (gestureSearchBox.IsChecked == true) {
				// the text is a chord: show the commands that use exactly it ("who owns Ctrl+B?")
				return KeyboardShortcutsModel.SameGesture(query, view.Row.Gesture);
			}
			return Contains(view.Name, query) || Contains(view.GroupName, query) || Contains(view.Row.Gesture, query) || Contains(view.Row.Key, query);
		}

		static bool Contains(string text, string query)
		{
			return text != null && text.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
		}

		void SearchChanged(object sender, TextChangedEventArgs e)
		{
			if (collection != null)
				collection.Refresh();
		}

		void GestureSearchChanged(object sender, RoutedEventArgs e)
		{
			searchBox.Text = "";
			searchHint.Text = Text(gestureSearchBox.IsChecked == true ? "Capture.Prompt}" : "Search}");
			if (collection != null)
				collection.Refresh();
		}

		/// <summary>In shortcut-search mode the next chord typed into the search box becomes the query (Tab alone still leaves the box).</summary>
		void SearchKeyDown(object sender, KeyEventArgs e)
		{
			if (gestureSearchBox.IsChecked != true)
				return;
			Key key = e.Key == Key.System ? e.SystemKey : e.Key;
			CaptureKeyAction action = KeyboardShortcutsModel.ClassifyCaptureKey(key, Keyboard.Modifiers);
			if (action == CaptureKeyAction.PassThrough)
				return;
			e.Handled = true;
			if (action == CaptureKeyAction.Clear)
				searchBox.Text = "";
			else {
				string chord = KeyboardShortcutsModel.FormatChord(key, Keyboard.Modifiers);
				if (chord != null)
					searchBox.Text = KeyboardShortcutsModel.AppendStroke(searchBox.Text, chord);
			}
		}

		/// <summary>The columns share the width of the list, so that a wider dialog shows more of each text.</summary>
		void ListSizeChanged(object sender, SizeChangedEventArgs e)
		{
			double width = commandList.ActualWidth - 20 - SystemParameters.VerticalScrollBarWidth - 14; // the marks, the scroll bar, the borders
			if (!e.WidthChanged || width < 200)
				return;
			nameColumn.Width = width * 0.31;
			shortcutColumn.Width = width * 0.26;
			defaultColumn.Width = width * 0.2;
			scopeColumn.Width = width * 0.23;
		}

		void FilterChanged(object sender, SelectionChangedEventArgs e)
		{
			if (collection != null)
				collection.Refresh();
		}

		void SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			captureBox.Text = "";
			ShowDetails();
		}

		void ShowDetails()
		{
			RowView view = Selected;
			bool editable = view != null && !view.Row.IsRouted;
			captureBox.IsEnabled = editable;
			selectedText.Text = view == null ? "" : string.Format(Text("Selected}"), view.Name);
			// paths of the add-in tree: for the authors of add-ins, not for everybody
			selectedText.ToolTip = view == null || view.Row.Locations.Count == 0 ? null : string.Format(Text("Locations}"), string.Join(", ", view.Row.Locations));
			resetButton.IsEnabled = editable && view.Row.IsCustomized;
			removeButton.IsEnabled = editable && view.Row.Gesture != null;
			Evaluate();
		}

		/// <summary>Checks the text in the capture box and shows what is wrong, who has the gesture, and what can be done.</summary>
		void Evaluate()
		{
			RowView view = Selected;
			assignButton.IsEnabled = false;
			addButton.IsEnabled = false;
			reassignButton.Visibility = Visibility.Collapsed;
			messageText.Visibility = Visibility.Collapsed;
			string text = captureBox.Text;
			if (view == null || view.Row.IsRouted || string.IsNullOrEmpty(text))
				return;
			AssignCheck check = model.Check(view.Row.Key, text);
			if (!check.IsValid) {
				Say(check.Error);
				return;
			}
			bool changed = !string.Equals(check.Gesture, view.Row.Gesture, StringComparison.OrdinalIgnoreCase);
			if (check.Conflicts.Count > 0) {
				Say(string.Format(Text("ConflictWith}"), check.Gesture, Describe(check.Conflicts)));
				reassignButton.Visibility = Visibility.Visible;
				return;
			}
			if (check.Shadows.Count > 0)
				Say(string.Format(Text("Shadows}"), check.Gesture, Describe(check.Shadows)), isProblem: false);
			assignButton.IsEnabled = changed;
			// a second shortcut beside those the command has (as Visual Studio allows)
			addButton.IsEnabled = view.Row.Gesture != null && !model.Has(view.Row.Key, check.Gesture);
		}

		/// <summary>"Name" (Group), up to three of them, then "and N more": who holds a gesture.</summary>
		string Describe(IReadOnlyList<ShortcutRow> owners)
		{
			const int shown = 3;
			string text = string.Join(", ", owners.Take(shown).Select(r => "\"" + r.Name + "\" (" + new RowView(model, r).GroupName + ")"));
			if (owners.Count > shown)
				text += " " + string.Format(Text("AndMore}"), owners.Count - shown);
			return text;
		}

		void Say(string message, bool isProblem = true)
		{
			messageText.Text = message;
			messageText.SetResourceReference(TextBlock.ForegroundProperty, isProblem ? "ErrorForeground" : "MutedForeground");
			messageText.Visibility = Visibility.Visible;
		}

		void CaptureKeyDown(object sender, KeyEventArgs e)
		{
			Key key = e.Key == Key.System ? e.SystemKey : e.Key;
			CaptureKeyAction action = KeyboardShortcutsModel.ClassifyCaptureKey(key, Keyboard.Modifiers);
			if (action == CaptureKeyAction.PassThrough)
				return;
			e.Handled = true;
			if (action == CaptureKeyAction.Clear) {
				captureBox.Text = "";
				return;
			}
			string chord = KeyboardShortcutsModel.FormatChord(key, Keyboard.Modifiers);
			if (chord == null)
				return;
			captureBox.Text = KeyboardShortcutsModel.AppendStroke(captureBox.Text, chord); // a second stroke makes a key sequence
			Evaluate();
		}

		// the text can also arrive without a key press (paste, automation): check it the same way
		void CaptureTextChanged(object sender, TextChangedEventArgs e)
		{
			if (collection != null)
				Evaluate();
		}

		void CaptureFocused(object sender, KeyboardFocusChangedEventArgs e)
		{
			if (string.IsNullOrEmpty(captureBox.Text))
				captureBox.ToolTip = Text("Capture.Prompt}");
		}

		void Apply(Action<RowView> change)
		{
			RowView view = Selected;
			if (view == null)
				return;
			change(view);
			captureBox.Text = "";
			RefreshAll();
		}

		/// <summary>Shows the working copy again: every row, the filter, the details of the selected row and the unknown overrides. Needs no selection.</summary>
		void RefreshAll()
		{
			foreach (RowView each in views)
				each.Refresh();
			collection.Refresh();
			ShowDetails();
			ShowUnknown();
		}

		void AssignClick(object sender, RoutedEventArgs e)
		{
			string text = captureBox.Text;
			Apply(v => model.Assign(v.Row.Key, text));
		}

		void AddClick(object sender, RoutedEventArgs e)
		{
			string text = captureBox.Text;
			AssignCheck result = null;
			Apply(v => result = model.Add(v.Row.Key, text));
			if (result != null && !result.IsValid)
				Say(result.Error);
		}

		void ReassignClick(object sender, RoutedEventArgs e)
		{
			string text = captureBox.Text;
			Apply(v => model.Assign(v.Row.Key, text, reassign: true));
		}

		void RemoveClick(object sender, RoutedEventArgs e)
		{
			Apply(v => model.Assign(v.Row.Key, ""));
		}

		void ResetClick(object sender, RoutedEventArgs e)
		{
			Apply(v => model.Reset(v.Row.Key));
		}

		void ResetAllClick(object sender, RoutedEventArgs e)
		{
			if (SD.MessageService.AskQuestion(ResourcePrefix + "ResetAllQuestion}")) {
				model.ResetAll();
				captureBox.Text = "";
				RefreshAll();
			}
		}

		const string FileFilter = "KeyBindings (*.xml)|*.xml|*.*|*.*";

		void ExportClick(object sender, RoutedEventArgs e)
		{
			var dialog = new SaveFileDialog { Filter = FileFilter, FileName = "KeyBindings.xml", DefaultExt = ".xml", OverwritePrompt = true };
			if (dialog.ShowDialog() != true)
				return;
			try {
				model.Export(dialog.FileName);
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				SD.MessageService.ShowError(string.Format(Text("Export.Failed}"), ex.Message));
			}
		}

		/// <summary>Reads a file, shows what it would change and the conflicts it would create, and merges it into the working copy when the user agrees.</summary>
		void ImportClick(object sender, RoutedEventArgs e)
		{
			var dialog = new OpenFileDialog { Filter = FileFilter, CheckFileExists = true };
			if (dialog.ShowDialog() != true)
				return;
			string problem = null;
			KeyBindingsFile file = KeyBindingsFile.Load(dialog.FileName, message => problem = problem ?? message);
			if (problem != null && file.Overrides.Count == 0) {
				SD.MessageService.ShowError(string.Format(Text("Import.Failed}"), problem));
				return;
			}
			ImportPreview preview = model.PreviewImport(file.Overrides);
			string summary = string.Format(Text("Import.Summary}"), preview.Changes.Count, preview.Skipped, preview.Invalid.Count, preview.Conflicts.Count);
			if (problem != null)
				summary += "\n" + problem; // e.g. a file of a newer version: part of it is not understood and is dropped
			if (preview.Changes.Count == 0) {
				SD.MessageService.ShowMessage(summary);
				return;
			}
			if (SD.MessageService.AskQuestion(summary + "\n\n" + Text("Import.Question}"))) {
				model.ApplyImport(preview);
				captureBox.Text = "";
				RefreshAll();
			}
		}
	}
}
