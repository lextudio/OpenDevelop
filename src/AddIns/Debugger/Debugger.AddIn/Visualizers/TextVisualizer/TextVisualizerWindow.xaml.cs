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
using System.IO;
using System.Windows;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.SharpDevelop;

namespace Debugger.AddIn.Visualizers.TextVisualizer
{
	/// <summary>
	/// Interaction logic for TextVisualizerWindow.xaml
	/// </summary>
	public partial class TextVisualizerWindow : Window
	{
		public TextVisualizerWindow(string title, string text, string highlighting = null, bool canOpenInBrowser = false)
		{
			InitializeComponent();
			
			Title = title;
			this.textEditor.Text = text;
			if (canOpenInBrowser)
				btnOpenInBrowser.Visibility = Visibility.Visible;
			if (highlighting != null && ICSharpCode.SharpDevelop.SD.EditorControlService.ApplySyntaxHighlighting(this.textEditor, highlighting))
				HighlightingName = highlighting.TrimStart('.');
		}
		
		/// <summary>
		/// The language the text is highlighted as (the grammar's file extension without its dot), or null when the
		/// text is plain. The editor's own SyntaxHighlighting stays null: the grammar is applied as a line transformer.
		/// </summary>
		public string HighlightingName { get; }

		void CheckBox_CheckedChanged(object sender, RoutedEventArgs e)
		{
			textEditor.WordWrap = chbWrap.IsChecked.GetValueOrDefault(false);
		}
		
		void BtnCopy_Click(object sender, RoutedEventArgs e)
		{
			SD.Clipboard.SetText(textEditor.Text);
		}
		
		void BtnOpenInBrowser_Click(object sender, RoutedEventArgs e)
		{
			try {
				// Not deleted: the browser reads it after this returns, and again when the page is reloaded
				string file = Path.Combine(Path.GetTempPath(), "od-visualizer-" + Guid.NewGuid().ToString("N") + ".html");
				// With the byte order mark: the page may not name its encoding
				File.WriteAllText(file, textEditor.Text, System.Text.Encoding.UTF8);
				ICSharpCode.SharpDevelop.Commands.LinkCommand.WebLauncher(new Uri(file).AbsoluteUri);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) {
				ICSharpCode.SharpDevelop.SD.MessageService.ShowError(ex.Message);
			}
		}

		void BtnClose_Click(object sender, RoutedEventArgs e)
		{
			Close();
		}
	}
}
