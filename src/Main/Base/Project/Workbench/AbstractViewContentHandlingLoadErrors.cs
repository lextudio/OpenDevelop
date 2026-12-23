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

using ICSharpCode.Core.Presentation;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ICSharpCode.SharpDevelop.Workbench
{
	/// <summary>
	/// This class handles errors in the Load method and prevents destroying invalid files.
	/// Scenario:
	/// open a .resx file both with the resource editor and the text editor. Add a string entry using the
	/// resource editor. Modify it using the text editor, and introduce invalid XML syntax (e.g. use a
	/// &lt; in the edited value. Close the text editor without saving the changes. The resource editor
	/// will show the load error. Close the resource editor, this time saving the changes.
	/// The resource editor is now expected to write the invalid file to disk.
	/// This class handles this scenario by displaying an error message for invalid files, and
	/// holding the invalid data that got copied from the text editor to the resource editor in memory.
	/// So saving during a load error works as expected.
	/// </summary>
	public abstract class AbstractViewContentHandlingLoadErrors : AbstractViewContent
	{
		readonly ContentPresenter contentControl = new ContentPresenter();
		object userContent;
		
		protected AbstractViewContentHandlingLoadErrors()
		{
		}
		
		protected AbstractViewContentHandlingLoadErrors(OpenedFile file) : base(file)
		{
		}
		
		public sealed override object Control {
			get { return contentControl; }
		}
		
		protected object UserContent {
			get { return userContent; }
			set {
				if (userContent != value) {
					userContent = value;
					if (errorList.Count == 0) {
						contentControl.Content = userContent;
					}
				}
			}
		}
		
		public bool HasLoadError {
			get {
				return errorList.Count > 0;
			}
		}

		/// <summary>
		/// Shows an immediate, themed placeholder while a delayed view (normally an out-of-process
		/// visual designer) is being initialized. A later <see cref="UserContent"/> assignment
		/// replaces it automatically. This deliberately does nothing after a real view or error has
		/// been supplied, so rebuilding split chrome never hides a live designer frame.
		/// </summary>
		public void ShowLoadingPlaceholder(string message)
		{
			if (userContent != null || errorList.Count != 0 || contentControl.Content != null)
				return;

			var panel = new Border {
				Padding = new Thickness(24),
				BorderThickness = new Thickness(1),
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center
			};
			panel.SetResourceReference(Border.BackgroundProperty, "ToolWindowBackground");
			panel.SetResourceReference(Border.BorderBrushProperty, "Border");

			var contents = new StackPanel { MinWidth = 180 };
			var label = new TextBlock {
				Text = message,
				HorizontalAlignment = HorizontalAlignment.Center,
				TextAlignment = TextAlignment.Center,
				Margin = new Thickness(0, 0, 0, 12)
			};
			label.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
			contents.Children.Add(label);
			contents.Children.Add(new ProgressBar {
				Height = 3,
				IsIndeterminate = true,
				Focusable = false
			});
			panel.Child = contents;

			var placeholder = new Grid { IsHitTestVisible = false };
			placeholder.Children.Add(panel);
			contentControl.Content = placeholder;
		}

		class LoadError
		{
			internal Exception exception;
			internal byte[] fileData;
			
			public LoadError(Exception exception, Stream stream)
			{
				this.exception = exception;
				stream.Position = 0;
				this.fileData = new byte[(int)stream.Length];
				int pos = 0;
				while (pos < fileData.Length) {
					int c = stream.Read(fileData, pos, fileData.Length - pos);
					if (c == 0) break;
					pos += c;
				}
			}
		}
		
		TextBox errorTextBox;
		
		void ShowError(Exception ex)
		{
			if (errorTextBox == null) {
				errorTextBox = new TextBox();
				errorTextBox.IsReadOnly = true;
				errorTextBox.Background = ThemeBrush.Get(SystemColors.WindowBrushKey);
			}
			errorTextBox.Text = String.Concat(this.LoadErrorHeaderText, ex.ToString());
			contentControl.Content = errorTextBox;
		}
		
		Dictionary<OpenedFile, LoadError> errorList = new Dictionary<OpenedFile, LoadError>();
		
		/// <summary>
		/// Gets a text to be shown above the exception when a load error occurs.
		/// The default is an empty string.
		/// </summary>
		protected virtual string LoadErrorHeaderText {
			get { return String.Empty; }
		}
		
		public override sealed void Load(OpenedFile file, Stream stream)
		{
			try {
				errorList.TryGetValue(file, out var earlier);
				LoadInternal(file, new UnclosableStream(stream));
				if (errorList.Count > 0) {
					// Not an error that this load has just reported itself (see ReportLoadError).
					if (errorList.TryGetValue(file, out var current) && ReferenceEquals(current, earlier))
						errorList.Remove(file);
					if (errorList.Count == 0) {
						contentControl.Content = userContent;
					} else {
						ShowError(errorList.Values.First().exception);
					}
				}
			} catch (Exception ex) {
				errorList[file] = new LoadError(ex, stream);
				ShowError(ex);
			}
		}
		
		/// <summary>For a view that goes on loading after <see cref="LoadInternal"/> has returned: shows the error as if that had
		/// thrown it, and keeps <paramref name="fileData"/>, the data it was given, for a save. The next load clears it.</summary>
		protected void ReportLoadError(OpenedFile file, Exception exception, byte[] fileData)
		{
			errorList[file] = new LoadError(exception, new MemoryStream(fileData));
			ShowError(exception);
		}

		public override sealed void Save(OpenedFile file, Stream stream)
		{
			if (errorList.ContainsKey(file)) {
				byte[] data = errorList[file].fileData;
				stream.Write(data, 0, data.Length);
			} else {
				SaveInternal(file, stream);
			}
		}
		
		protected abstract void LoadInternal(OpenedFile file, Stream stream);
		protected abstract void SaveInternal(OpenedFile file, Stream stream);
	}
}
