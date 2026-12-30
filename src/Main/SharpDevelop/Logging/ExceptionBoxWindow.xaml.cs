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

using System.Windows;

namespace ICSharpCode.SharpDevelop.Logging
{
	partial class ExceptionBoxWindow : Window
	{
		public bool ContinueRunning { get; private set; }

		/// <param name="title">Window title; defaults to the XAML's "Unhandled exception".</param>
		/// <param name="dismissOnly">
		/// Set for a reported error rather than a crash. The dialog is then purely informational,
		/// so the closing button says "Close" instead of "Exit" - the caller carries on either way
		/// and the "Exit" wording would wrongly suggest the app is about to terminate.
		/// </param>
		public ExceptionBoxWindow(string message, string details, bool allowContinue, string title = null, bool dismissOnly = false)
		{
			InitializeComponent();
			if (!string.IsNullOrEmpty(title))
				Title = title;
			copyButton.Content = GetText("ExceptionBox.Copy", "Copy");
			continueButton.Content = GetText("ExceptionBox.Continue", "Continue");
			exitButton.Content = GetText("ExceptionBox.Exit", "Exit");
			messageText.Text = message;
			detailsTextBox.Text = details;
			continueButton.Visibility = allowContinue ? Visibility.Visible : Visibility.Collapsed;
			// Escape and the title bar's button put the dialog away; only the button Exit ends the program.
			ContinueRunning = allowContinue;
			continueButton.IsCancel = allowContinue;
			exitButton.IsCancel = !allowContinue;
			if (dismissOnly) {
				// Sentences, and no stack whose lines must stay whole.
				detailsTextBox.TextWrapping = TextWrapping.Wrap;
				exitButton.Content = GetText("Global.Close", "Close");
				exitButton.IsDefault = true;
			}
		}

		/// <summary>The translated text, or the English one: an error must be shown even when the resources are what failed.</summary>
		internal static string GetText(string resource, string english)
		{
			try {
				return ICSharpCode.Core.StringParser.GetValue("res:" + resource) ?? english;
			} catch {
				return english;
			}
		}

		void CopyButton_Click(object sender, RoutedEventArgs e)
		{
			// Clipboard access can fail if another process holds the clipboard open; the user
			// still has the text selectable in the box either way, so don't let this crash the
			// crash dialog itself.
			try {
				Clipboard.SetText(detailsTextBox.Text);
			} catch { }
		}

		void ContinueButton_Click(object sender, RoutedEventArgs e)
		{
			ContinueRunning = true;
			Close();
		}

		void ExitButton_Click(object sender, RoutedEventArgs e)
		{
			ContinueRunning = false;
			Close();
		}
	}
}
