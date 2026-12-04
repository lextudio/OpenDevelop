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
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.Dialogs;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	public class CreateNewSolution : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.UIService.ShowNewProjectDialog(null);
		}
	}
	
	public class LoadSolution : AbstractMenuCommand
	{
		public override async void Run()
		{
			var fdiag = new Microsoft.Win32.OpenFileDialog {
				AddExtension = true,
				Filter = ProjectService.GetAllProjectsFilter(this, true),
				Multiselect = false,
				CheckFileExists = true
			};
			if (fdiag.ShowDialog() == true) {
				await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(fdiag.FileName));
			}
		}
	}
	
	public class OpenJavaScriptFolder : AbstractMenuCommand
	{
		public override void Run()
		{
			string folder;
			if (TestMode.IsActive) {
				folder = TestDialogAnswers.TryDequeue(TestDialogAnswers.Folder, out var answers) && answers.Length > 0 ? answers[0] : null;
			} else {
				var dialog = new Microsoft.Win32.OpenFolderDialog();
				folder = dialog.ShowDialog() == true ? dialog.FolderName : null;
			}
			if (string.IsNullOrEmpty(folder))
				return;
			if (JavaScriptFolderWorkspace.FindManifest(folder) == null) {
				MessageService.ShowError(ResourceService.GetString("JavaScriptWorkspace.MissingManifest"));
				return;
			}
			JavaScriptFolderWorkspace.Open(folder);
		}
	}

	public class CloseJavaScriptFolder : AbstractMenuCommand
	{
		public override void Run() => JavaScriptFolderWorkspace.Close();
	}

	public class CloseSolution : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.ProjectService.CloseSolution();
		}
	}
}
