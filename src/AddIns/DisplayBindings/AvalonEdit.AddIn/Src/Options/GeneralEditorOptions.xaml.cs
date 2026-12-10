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

using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.AvalonEdit.AddIn.Options
{
	/// <summary>
	/// Interaction logic for GeneralEditorOptions.xaml
	/// </summary>
	public partial class GeneralEditorOptions : UserControl
	{
		readonly (CheckBox Box, Func<CodeEditorOptions, bool> Get, Action<CodeEditorOptions, bool> Set)[] checks;

		public GeneralEditorOptions()
		{
			InitializeComponent();
			checks = new (CheckBox, Func<CodeEditorOptions, bool>, Action<CodeEditorOptions, bool>)[] {
				(checkWordWrap, o => o.WordWrap, (o, value) => o.WordWrap = value),
				(checkEnableFolding, o => o.EnableFolding, (o, value) => o.EnableFolding = value),
				(checkEnableFontLigatures, o => o.EnableFontLigatures, (o, value) => o.EnableFontLigatures = value),
				(checkEnableChangeMarkerMargin, o => o.EnableChangeMarkerMargin, (o, value) => o.EnableChangeMarkerMargin = value),
				(checkEnableQuickClassBrowser, o => o.EnableQuickClassBrowser, (o, value) => o.EnableQuickClassBrowser = value),
				(checkShowLineNumbers, o => o.ShowLineNumbers, (o, value) => o.ShowLineNumbers = value),
				(checkShowMinimap, o => o.ShowMinimap, (o, value) => o.ShowMinimap = value),
				(checkShowHiddenDefinitions, o => o.ShowHiddenDefinitions, (o, value) => o.ShowHiddenDefinitions = value),
				(checkEnableOpenLens, o => o.EnableOpenLens, (o, value) => o.EnableOpenLens = value),
			};
		}

		public void LoadOptions()
		{
			CodeEditorOptions options = CodeEditorOptions.Instance;
			fontSelectionPanel.SelectedFontName = options.FontFamily;
			fontSelectionPanel.SelectedFontSize = SDFontSizeConverter.FromPoints(options.FontSize);
			foreach (var check in checks)
				check.Box.IsChecked = check.Get(options);
		}

		public void SaveOptions()
		{
			CodeEditorOptions options = CodeEditorOptions.Instance;
			options.FontFamily = fontSelectionPanel.SelectedFontName;
			options.FontSize = SDFontSizeConverter.ToPoints(fontSelectionPanel.SelectedFontSize);
			foreach (var check in checks)
				check.Set(options, check.Box.IsChecked == true);
		}
	}
}
