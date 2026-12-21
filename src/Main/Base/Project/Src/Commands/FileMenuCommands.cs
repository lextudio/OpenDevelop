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
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	[Contribution]
	public class CreateNewSolution : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.New.Solution}") {
			Placements = [ShellPlacements.FileNew.WithInsertPosition(insertAfter: "Project").WithPriority(30)],
			ItemId = "Solution",
			Icon = "Icons.16x16.SolutionIcon",
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "N"),
		};

		protected override void Run(IClientContext context)
		{
			SD.UIService.ShowNewProjectDialog(null);
		}
	}
	
	[Contribution]
	public class LoadSolution : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Open.Project}") {
			Placements = [
				CommandPlacement.KnownPlacements.FileOpenMenu.WithPriority(30),
				CommandPlacement.KnownPlacements.StandardToolBar.WithPriority(30),
			],
			ItemId = "Project",
			Icon = "Icons.16x16.OpenProjectIcon",
			TooltipText = "${res:XML.MainMenu.FileMenu.Open.Project.Description}",
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "O"),
		};

		protected override async void Run(IClientContext context)
		{
			var fdiag = new Microsoft.Win32.OpenFileDialog {
				AddExtension = true,
#pragma warning disable OD0001 // The file dialogs' filters have no counterpart for extensions.
				Filter = ProjectService.GetAllProjectsFilter(this, true),
#pragma warning restore OD0001
				Multiselect = false,
				CheckFileExists = true
			};
			if (fdiag.ShowDialog() == true) {
				await SD.ProjectService.OpenSolutionOrProjectAsync(FileName.Create(fdiag.FileName));
			}
		}
	}
	
	[Contribution]
	public class OpenFolderWorkspace : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:FolderWorkspace.Open}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu.WithPriority(40)],
			ItemId = "FolderWorkspace",
		};

		protected override void Run(IClientContext context) => ChooseAndOpen();

		/// <summary>Asks for a folder and opens it.</summary>
		public static void ChooseAndOpen()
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
			if (!FolderWorkspace.CanOpen(folder)) {
				SD.MessageService.ShowError(ResourceService.GetString("FolderWorkspace.NotRecognized"));
				return;
			}
			FolderWorkspace.Open(folder);
		}
	}

	[Contribution]
	public class CloseFolderWorkspace : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:FolderWorkspace.Close}") {
			Placements = [ShellPlacements.FileClose.WithPriority(10)],
			ItemId = "FolderWorkspace",
		};

		protected override void Run(IClientContext context) => FolderWorkspace.Close();
	}

	[Contribution]
	public class CloseSolution : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Close.Project}") {
			Placements = [ShellPlacements.FileClose.WithPriority(30)],
			ItemId = "CloseCombine",
			EnabledWhen = ShellExtension.SolutionOpen,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "F4"),
		};

		protected override void Run(IClientContext context)
		{
			SD.ProjectService.CloseSolution();
		}
	}
}
