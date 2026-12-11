using System.Linq;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>Window > Manage Window Layouts: renames, deletes and orders the saved layouts; each change counts at once.</summary>
	partial class ManageWindowLayoutsDialog : Window
	{
		readonly WindowLayoutStore store = WindowLayouts.Store;

		public ManageWindowLayoutsDialog()
		{
			InitializeComponent();
			Refresh(null);
		}

		SavedWindowLayout Selected => layoutList.SelectedItem as SavedWindowLayout;

		void Refresh(string select)
		{
			var layouts = store.Layouts;
			layoutList.ItemsSource = layouts;
			layoutList.SelectedItem = layouts.FirstOrDefault(layout => layout.Name == select) ?? layouts.FirstOrDefault();
			emptyText.Visibility = layouts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
			UpdateButtons();
		}

		void UpdateButtons()
		{
			renameButton.IsEnabled = deleteButton.IsEnabled = Selected != null;
			moveUpButton.IsEnabled = layoutList.SelectedIndex > 0;
			moveDownButton.IsEnabled = layoutList.SelectedIndex >= 0 && layoutList.SelectedIndex < layoutList.Items.Count - 1;
		}

		void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

		void OnRename(object sender, RoutedEventArgs e)
		{
			string name = Selected.Name;
			string newName = SD.MessageService.ShowInputBox("${res:Dialog.WindowLayouts.RenameTitle}", "${res:Dialog.WindowLayouts.NameLabel}", name);
			if (string.IsNullOrWhiteSpace(newName))
				return;
			if (store.Rename(name, newName))
				Refresh(newName.Trim());
			else
				SD.MessageService.ShowError(StringParser.Format("${res:Dialog.WindowLayouts.NameExists}", newName.Trim()));
		}

		void OnDelete(object sender, RoutedEventArgs e)
		{
			string name = Selected.Name;
			if (!SD.MessageService.AskQuestion(StringParser.Format("${res:Dialog.WindowLayouts.DeleteQuestion}", name)))
				return;
			store.Delete(name);
			Refresh(null);
		}

		void OnMoveUp(object sender, RoutedEventArgs e) => Move(-1);

		void OnMoveDown(object sender, RoutedEventArgs e) => Move(1);

		void Move(int offset)
		{
			string name = Selected.Name;
			store.Move(name, offset);
			Refresh(name);
		}
	}
}
