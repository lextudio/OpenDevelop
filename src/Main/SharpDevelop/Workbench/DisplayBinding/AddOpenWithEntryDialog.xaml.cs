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

using System.IO;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using Microsoft.Win32;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// This dialog is used to add a new program to the open with dialog.
	/// </summary>
	sealed partial class AddOpenWithEntryDialog : Window
	{
		bool userEditedDisplayName;
		bool proposesDisplayName;

		public AddOpenWithEntryDialog()
		{
			InitializeComponent();
			Loaded += delegate { programNameTextBox.Focus(); };
		}

		public string ProgramName {
			get { return programNameTextBox.Text; }
		}

		public string DisplayName {
			get { return displayNameTextBox.Text; }
		}

		void BrowseForProgramButtonClick(object sender, RoutedEventArgs e)
		{
			var dlg = new OpenFileDialog { CheckFileExists = true };
			// Only the programs of Windows have an extension.
			if (System.OperatingSystem.IsWindows())
				dlg.Filter = StringParser.Parse(ICSharpCode.SharpDevelop.Gui.OptionPanels.ExternalToolPanel.ExecutableFilesFilter);
			if (dlg.ShowDialog(this) == true) {
				programNameTextBox.Text = "\"" + dlg.FileName + "\"";
				if (!userEditedDisplayName) {
					proposesDisplayName = true;
					displayNameTextBox.Text = Path.GetFileName(dlg.FileName);
					proposesDisplayName = false;
				}
			}
		}

		void ProgramNameTextBoxTextChanged(object sender, TextChangedEventArgs e)
		{
			SetOkButtonEnabled();
		}

		void DisplayNameTextBoxTextChanged(object sender, TextChangedEventArgs e)
		{
			if (!proposesDisplayName)
				userEditedDisplayName = true;
			SetOkButtonEnabled();
		}

		void SetOkButtonEnabled()
		{
			okButton.IsEnabled = !string.IsNullOrWhiteSpace(programNameTextBox.Text)
				&& !string.IsNullOrWhiteSpace(displayNameTextBox.Text);
		}

		void OkButtonClick(object sender, RoutedEventArgs e)
		{
			DialogResult = true;
		}
	}
}
