// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// Dialog to choose the display binding to use to open a file.
	/// </summary>
	sealed partial class OpenWithDialog : Window
	{
		sealed class ListEntry
		{
			internal readonly DisplayBindingDescriptor desc;
			internal readonly bool IsDefault;

			public ListEntry(DisplayBindingDescriptor desc, bool isDefault)
			{
				this.desc = desc;
				this.IsDefault = isDefault;
			}

			public override string ToString()
			{
				if (IsDefault)
					return StringParser.Parse(desc.Title + " (${res:Gui.ProjectBrowser.OpenWith.Default})");
				else
					return StringParser.Parse(desc.Title);
			}
		}

		readonly string fileExtension;

		public OpenWithDialog(IList<DisplayBindingDescriptor> displayBindings, int defaultBindingIndex, string fileExtension)
		{
			if (displayBindings == null)
				throw new ArgumentNullException(nameof(displayBindings));

			InitializeComponent();
			// The ellipsis says that a window follows; the text itself is shared with other lists.
			addButton.Content = ICSharpCode.Core.Presentation.MenuService.ConvertLabel(StringParser.Parse("${res:Global.AddButtonText}..."));

			this.fileExtension = fileExtension;
			// A default is remembered for an extension, and so is a program.
			addButton.IsEnabled = !string.IsNullOrEmpty(fileExtension);

			for (int i = 0; i < displayBindings.Count; i++) {
				programListBox.Items.Add(new ListEntry(displayBindings[i], i == defaultBindingIndex));
			}
			if (defaultBindingIndex < programListBox.Items.Count) {
				programListBox.SelectedIndex = defaultBindingIndex;
			}
			Loaded += delegate {
				(programListBox.ItemContainerGenerator.ContainerFromIndex(programListBox.SelectedIndex) as UIElement ?? programListBox).Focus();
			};
		}

		/// <summary>
		/// Gets the binding that is selected in the list box.
		/// </summary>
		public DisplayBindingDescriptor SelectedBinding {
			get { return (programListBox.SelectedItem as ListEntry)?.desc; }
		}

		void AddButtonClick(object sender, RoutedEventArgs e)
		{
			var dlg = new AddOpenWithEntryDialog { Owner = this };
			if (dlg.ShowDialog() == true) {
				ExternalProcessDisplayBinding binding = new ExternalProcessDisplayBinding {
					FileExtension = fileExtension,
					CommandLine = dlg.ProgramName,
					Title = dlg.DisplayName,
					Id = Guid.NewGuid().ToString()
				};
				programListBox.Items.Add(new ListEntry(SD.DisplayBindingService.AddExternalProcessDisplayBinding(binding), false));
			}
		}

		void ProgramListBoxSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
		{
			DisplayBindingDescriptor binding = SelectedBinding;
			okButton.IsEnabled = binding != null;
			setAsDefaultButton.IsEnabled = binding != null && !string.IsNullOrEmpty(fileExtension);
			removeButton.IsEnabled = binding != null && binding.GetLoadedBinding() is ExternalProcessDisplayBinding;
		}

		void ProgramListBoxDoubleClick(object sender, MouseButtonEventArgs e)
		{
			// Not a double click on the scroll bar or below the last row.
			if (e.ChangedButton == MouseButton.Left && SelectedBinding != null
			    && System.Windows.Controls.ItemsControl.ContainerFromElement(programListBox, (DependencyObject)e.OriginalSource) != null)
				DialogResult = true;
		}

		void OkButtonClick(object sender, RoutedEventArgs e)
		{
			DialogResult = true;
		}

		void RemoveButtonClick(object sender, RoutedEventArgs e)
		{
			SD.DisplayBindingService.RemoveExternalProcessDisplayBinding((ExternalProcessDisplayBinding)SelectedBinding.GetLoadedBinding());
			programListBox.Items.RemoveAt(programListBox.SelectedIndex);
		}

		void SetAsDefaultButtonClick(object sender, RoutedEventArgs e)
		{
			DisplayBindingDescriptor chosen = SelectedBinding;
			int index = programListBox.SelectedIndex;
			for (int i = 0; i < programListBox.Items.Count; i++) {
				ListEntry entry = (ListEntry)programListBox.Items[i];
				if (entry.IsDefault != (i == index))
					programListBox.Items[i] = new ListEntry(entry.desc, i == index);
			}
			programListBox.SelectedIndex = index;
			SD.DisplayBindingService.SetDefaultCodon(fileExtension, chosen);
		}
	}
}
