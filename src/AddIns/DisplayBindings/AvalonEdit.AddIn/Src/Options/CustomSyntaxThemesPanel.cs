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
	/// Tools &gt; Options &gt; Text Editor &gt; Custom Syntax Themes: import a .vssettings, a .vstheme or a VS Code theme .json as a new named theme, rename or
	/// delete one. Each change is saved at once (CustomSyntaxThemes); Syntax Theme picks which one is used.
	/// </summary>
	public sealed class CustomSyntaxThemesPanel : UserControl
	{
		readonly ListBox list = new ListBox { MinHeight = 160 };
		readonly Button rename, delete, edit;

		public CustomSyntaxThemesPanel()
		{
			var import = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Import}", (s, e) => ImportFile());
			var copy = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NewFromCurrent}", (s, e) => CopyCurrent());
			edit = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.EditColours}", (s, e) => EditSelected());
			rename = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Rename}", (s, e) => RenameSelected());
			delete = Button("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Delete}", (s, e) => DeleteSelected());
			var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) }; // a second row in languages with long names
			buttons.Children.Add(import);
			buttons.Children.Add(copy);
			buttons.Children.Add(edit);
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
			var button = new Button { Content = StringParser.Parse(text), Margin = new Thickness(0, 0, 6, 4), Padding = new Thickness(10, 2, 10, 2) };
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

		void UpdateButtons() => edit.IsEnabled = rename.IsEnabled = delete.IsEnabled = list.SelectedItem != null;

		// A new custom theme that starts as the syntax theme in use for the current IDE appearance, to recolour from there.
		void CopyCurrent()
		{
			var selection = TextMateThemes.Current;
			var source = CustomSyntaxThemes.CopySource(selection.Key, selection.BaseTheme.ToString(), selection.Dark);
			string name = SD.MessageService.ShowInputBox("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NamePrompt}",
				"${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NewFromCurrent}", source.Name + " (copy)");
			if (string.IsNullOrWhiteSpace(name))
				return;
			var theme = CustomSyntaxThemes.Create(name.Trim(), source.BaseTheme, source.Dark, source.TokenColors, source.Colors, source.SemanticTokenColors, source.Overrides);
			Refresh(theme.Id);
		}

		void EditSelected()
		{
			if (list.SelectedItem is not Entry entry)
				return;
			var theme = CustomSyntaxThemes.Find(entry.Theme.Id);
			if (theme != null && new SyntaxThemeColoursDialog(theme).ShowDialog() == true)
				Refresh(theme.Id);
		}

		void ImportFile()
		{
			var dialog = new OpenFileDialog {
				Filter = SyntaxThemeImport.FileFilter,
				CheckFileExists = true,
			};
			if (dialog.ShowDialog() != true)
				return;
			string name = SD.MessageService.ShowInputBox("${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.NamePrompt}",
				"${res:Dialog.Options.IDEOptions.TextEditor.CustomSyntaxThemes.Import}", SyntaxThemeImport.DefaultName(dialog.FileName));
			if (name == null)
				return;
			var theme = SyntaxThemeImport.Import(dialog.FileName, name, out string error);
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
			CodeEditorOptions.Instance.ForgetSyntaxTheme(entry.Theme.OptionValue);
			Refresh(null);
		}
	}
}
