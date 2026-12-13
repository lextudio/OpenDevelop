using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using Microsoft.Win32;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	/// <summary>
	/// Tools &gt; Options &gt; Text Editor &gt; Custom Syntax Themes: import a .vssettings as a new named theme, rename or
	/// delete one. Each change is saved at once (CustomSyntaxThemes); Syntax Theme picks which one is used.
	/// </summary>
	public sealed class CustomSyntaxThemesPanel : UserControl
	{
		readonly ListBox list = new ListBox { MinHeight = 160 };
		readonly Button rename, delete;

		public CustomSyntaxThemesPanel()
		{
			var import = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Import}", (s, e) => ImportFile());
			rename = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Rename}", (s, e) => RenameSelected());
			delete = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Delete}", (s, e) => DeleteSelected());
			var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
			buttons.Children.Add(import);
			buttons.Children.Add(rename);
			buttons.Children.Add(delete);

			var panel = new StackPanel { Margin = new Thickness(4) };
			panel.Children.Add(new TextBlock { Text = StringParser.Parse("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Description}"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });
			panel.Children.Add(list);
			panel.Children.Add(buttons);
			Content = panel;

			list.SelectionChanged += (s, e) => UpdateButtons();
			Refresh(null);
		}

		static Button Button(string text, RoutedEventHandler click)
		{
			var button = new Button { Content = StringParser.Parse(text), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 2, 10, 2) };
			button.Click += click;
			return button;
		}

		sealed record Entry(CustomSyntaxTheme Theme)
		{
			public override string ToString()
				=> Theme.Name + "  (" + StringParser.Parse(Theme.Dark ? "${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.DarkTheme}" : "${res:Dialog.Options.IDEOptions.TextEditor.SyntaxTheme.LightTheme}").TrimEnd(':') + ")";
		}

		void Refresh(string selectId)
		{
			list.Items.Clear();
			foreach (var theme in CustomSyntaxThemes.All().OrderBy(t => t.Dark).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
				list.Items.Add(new Entry(theme));
			list.SelectedItem = list.Items.Cast<Entry>().FirstOrDefault(e => e.Theme.Id == selectId);
			UpdateButtons();
		}

		void UpdateButtons() => rename.IsEnabled = delete.IsEnabled = list.SelectedItem != null;

		void ImportFile()
		{
			var dialog = new OpenFileDialog {
				Filter = "Visual Studio settings (*.vssettings)|*.vssettings|All files (*.*)|*.*",
				CheckFileExists = true,
			};
			if (dialog.ShowDialog() != true)
				return;
			string name = SD.MessageService.ShowInputBox("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NamePrompt}",
				"${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Import}", Path.GetFileNameWithoutExtension(dialog.FileName));
			if (name == null)
				return;
			var theme = VSSettingsThemeImporter.Import(dialog.FileName, name, out string error);
			if (theme == null) {
				SD.MessageService.ShowError(error);
				return;
			}
			Refresh(theme.Id);
		}

		void RenameSelected()
		{
			if (list.SelectedItem is not Entry entry)
				return;
			string name = SD.MessageService.ShowInputBox("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NamePrompt}",
				"${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Rename}", entry.Theme.Name);
			if (string.IsNullOrWhiteSpace(name) || name == entry.Theme.Name)
				return;
			CustomSyntaxThemes.Rename(entry.Theme.Id, name.Trim());
			Refresh(entry.Theme.Id);
		}

		void DeleteSelected()
		{
			if (list.SelectedItem is not Entry entry)
				return;
			if (!SD.MessageService.AskQuestion(StringParser.Format("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.DeleteQuestion}", entry.Theme.Name)))
				return;
			CustomSyntaxThemes.Delete(entry.Theme.Id);
			Refresh(null);
		}
	}
}
