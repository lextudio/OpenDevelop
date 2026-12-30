using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>Asks which window opens the files of this start: one that is open, or a new one.</summary>
	sealed partial class ChooseWindowDialog : Window
	{
		internal ChooseWindowDialog(IReadOnlyList<string> files, IReadOnlyList<RunningWindows.Window> windows)
		{
			// The workbench has not put its theme into the application yet.
			IdeThemeService.AddMissingTheme(Resources);
			WindowsTitleBar.Connect();
			InitializeComponent();
			var names = string.Join(", ", files.Take(3).Select(Path.GetFileName)) + (files.Count > 3 ? ", …" : "");
			questionText.Text = string.Format(ResourceService.GetString("Dialog.ChooseWindow.Question"), names);

			// The last used window comes first and is chosen.
			foreach (var window in windows)
				windowList.Items.Add(new ListBoxItem { Content = new TextBlock { Text = window.Title, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = window });
			windowList.Items.Add(new ListBoxItem { Content = ResourceService.GetString("Dialog.ChooseWindow.NewWindow") });
			windowList.SelectedIndex = 0;
			Loaded += delegate { ((ListBoxItem)windowList.SelectedItem).Focus(); };
		}

		/// <summary>The open window that was chosen; null for a new one.</summary>
		internal RunningWindows.Window SelectedWindow => (windowList.SelectedItem as ListBoxItem)?.Tag as RunningWindows.Window;

		void OnDoubleClick(object sender, MouseButtonEventArgs e)
		{
			// Not a double click on the scroll bar or below the last row.
			if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(windowList, (DependencyObject)e.OriginalSource) != null)
				DialogResult = true;
		}

		void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
	}
}
