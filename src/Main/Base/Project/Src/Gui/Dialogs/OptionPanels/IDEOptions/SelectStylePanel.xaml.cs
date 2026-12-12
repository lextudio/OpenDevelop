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
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>
	/// Interaction logic for SelectStylePanelXaml.xaml
	/// </summary>
	public partial class SelectStylePanel :OptionPanel
	{
		public SelectStylePanel()
		{
			InitializeComponent();
			if (MacWindowIntegration.IsSupported)
				macWindowSection.Visibility = System.Windows.Visibility.Visible;
		}
		
		public override void LoadOptions()
		{
			base.LoadOptions();
			if (MacWindowIntegration.IsSupported)
				macWindowSection.LoadOptions();
			
			this.showExtensionsCheckBox.IsChecked =  SD.PropertyService.Get("ICSharpCode.SharpDevelop.Gui.ProjectBrowser.ShowExtensions", true);
			
			this.showStatusBarCheckBox.IsChecked = SD.PropertyService.Get("ICSharpCode.SharpDevelop.Gui.StatusBarVisible", true);
			this.showToolBarCheckBox.IsChecked   = SD.PropertyService.Get("ICSharpCode.SharpDevelop.Gui.ToolBarVisible", true);
			this.useProfessionalStyleCheckBox.IsChecked = SD.PropertyService.Get("ICSharpCode.SharpDevelop.Gui.UseProfessionalRenderer", true);

			string placement = DocumentTabOptions.Placement.ToString();
			foreach (ComboBoxItem item in this.documentTabsPlacementComboBox.Items) {
				if ((string)item.Tag == placement)
					this.documentTabsPlacementComboBox.SelectedItem = item;
			}
			this.pinnedTabsInSeparateRowCheckBox.IsChecked = DocumentTabOptions.PinnedTabsInSeparateRow;
			this.showPinButtonOnUnpinnedTabsCheckBox.IsChecked = DocumentTabOptions.ShowPinButtonOnUnpinnedTabs;
			this.wrapDocumentTabsCheckBox.IsChecked = DocumentTabOptions.WrapTabs;
			this.previewSelectedFilesCheckBox.IsChecked = DocumentTabOptions.PreviewSelectedFiles;
			this.previewNavigatedFilesCheckBox.IsChecked = DocumentTabOptions.PreviewNavigatedFiles;
			this.showTabCloseButtonCheckBox.IsChecked = DocumentTabOptions.ShowCloseButton;
			this.boldSelectedTabCheckBox.IsChecked = DocumentTabOptions.BoldSelectedTab;
			string coloring = DocumentTabOptions.Coloring.ToString();
			foreach (ComboBoxItem item in this.documentTabColoringComboBox.Items) {
				if ((string)item.Tag == coloring)
					this.documentTabColoringComboBox.SelectedItem = item;
			}
			this.minTabWidthTextBox.Text = DocumentTabOptions.MinTabWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
			this.maxTabWidthTextBox.Text = DocumentTabOptions.MaxTabWidth.ToString(System.Globalization.CultureInfo.CurrentCulture);
			this.sortTabListByNameCheckBox.IsChecked = DocumentTabOptions.SortTabListByName;
			this.groupTabListByProjectCheckBox.IsChecked = DocumentTabOptions.GroupTabListByProject;
		}
		
		
		public override bool SaveOptions()
		{
			SD.PropertyService.Set("ICSharpCode.SharpDevelop.Gui.ProjectBrowser.ShowExtensions",this.showExtensionsCheckBox.IsChecked);
			SD.PropertyService.Set("ICSharpCode.SharpDevelop.Gui.StatusBarVisible", this.showStatusBarCheckBox.IsChecked);
			SD.PropertyService.Set("ICSharpCode.SharpDevelop.Gui.ToolBarVisible", this.showToolBarCheckBox.IsChecked);
			SD.PropertyService.Set("ICSharpCode.SharpDevelop.Gui.UseProfessionalRenderer", this.useProfessionalStyleCheckBox.IsChecked);

			if (this.documentTabsPlacementComboBox.SelectedItem is ComboBoxItem selectedPlacement
			    && Enum.TryParse((string)selectedPlacement.Tag, out Dock placement))
				DocumentTabOptions.Placement = placement;
			DocumentTabOptions.PinnedTabsInSeparateRow = this.pinnedTabsInSeparateRowCheckBox.IsChecked == true;
			DocumentTabOptions.ShowPinButtonOnUnpinnedTabs = this.showPinButtonOnUnpinnedTabsCheckBox.IsChecked == true;
			DocumentTabOptions.WrapTabs = this.wrapDocumentTabsCheckBox.IsChecked == true;
			DocumentTabOptions.PreviewSelectedFiles = this.previewSelectedFilesCheckBox.IsChecked == true;
			DocumentTabOptions.PreviewNavigatedFiles = this.previewNavigatedFilesCheckBox.IsChecked == true;
			DocumentTabOptions.ShowCloseButton = this.showTabCloseButtonCheckBox.IsChecked == true;
			DocumentTabOptions.BoldSelectedTab = this.boldSelectedTabCheckBox.IsChecked == true;
			if (this.documentTabColoringComboBox.SelectedItem is ComboBoxItem selectedColoring
			    && Enum.TryParse((string)selectedColoring.Tag, out DocumentTabColoring coloring))
				DocumentTabOptions.Coloring = coloring;
			// A width that is not a number leaves the stored one as it is.
			if (int.TryParse(this.minTabWidthTextBox.Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out int minTabWidth))
				DocumentTabOptions.MinTabWidth = minTabWidth;
			if (int.TryParse(this.maxTabWidthTextBox.Text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out int maxTabWidth))
				DocumentTabOptions.MaxTabWidth = maxTabWidth;
			DocumentTabOptions.SortTabListByName = this.sortTabListByNameCheckBox.IsChecked == true;
			DocumentTabOptions.GroupTabListByProject = this.groupTabListByProjectCheckBox.IsChecked == true;
			if (MacWindowIntegration.IsSupported)
				macWindowSection.SaveOptions();
			return true;
		}
	}
}
