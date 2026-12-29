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
using System.Diagnostics;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;

using Microsoft.Win32;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands
{
	[Contribution]
	public class CreateNewFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.New.File}") {
			Placements = [
				ShellPlacements.FileNew.WithInsertPosition(insertBefore: "Project").WithPriority(10),
				CommandPlacement.KnownPlacements.StandardToolBar.WithPriority(10),
			],
			ItemId = "NewFile",
			Icon = "Icons.16x16.NewDocumentIcon",
			TooltipText = "${res:XML.MainMenu.FileMenu.New.File.Description}",
			Shortcut = new CommandShortcut(ModifierKey.Control, "N"),
		};

		protected override void Run(IClientContext context)
		{
			IProject project = SD.ProjectService.CurrentProject;
			if (project != null) {
				if (project.IsReadOnly)
				{
					SD.MessageService.ShowWarningFormatted("${res:Dialog.NewFile.ReadOnlyProjectWarning}", project.FileName);
				}
				else
				{
					int result = SD.MessageService.ShowCustomDialog("${res:Dialog.NewFile.AddToProjectQuestionTitle}",
					                                             "${res:Dialog.NewFile.AddToProjectQuestion}", 0, 2,
					                                             "${res:Dialog.NewFile.AddToProjectQuestionProject}",
					                                             "${res:Dialog.NewFile.AddToProjectQuestionStandalone}",
					                                             "${res:Global.CancelButtonText}");
					if (result == 0) {
						SD.UIService.ShowNewFileDialog(project, project.Directory);
						return;
					} else if (result != 1) {
						return;
					}
				}
				
			}
			SD.UIService.ShowNewFileDialog(null, null);
		}
	}
	
	[Contribution]
	public class CloseFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Close.File}") {
			Placements = [ShellPlacements.FileClose.WithPriority(20)],
			ItemId = "CloseFile",
			Icon = "Icons.16x16.CloseFileIcon",
			EnabledWhen = ShellExtension.DocumentActive,
			Shortcut = new CommandShortcut(ModifierKey.Control, "F4"),
		};

		protected override void Run(IClientContext context)
		{
			if (SD.Workbench.ActiveWorkbenchWindow != null) {
				SD.Workbench.ActiveWorkbenchWindow.CloseWindow(false);
			}
		}
	}

	[Contribution]
	public class SaveFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Save}") {
			Placements = [
				CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "PrintSeparator", insertAfter: "SaveSeparator").WithPriority(70),
				CommandPlacement.KnownPlacements.StandardToolBar.WithPriority(40),
			],
			ItemId = "Save",
			Icon = "Icons.16x16.SaveIcon",
			TooltipText = "${res:XML.MainMenu.FileMenu.Save.Description}",
			EnabledWhen = ShellExtension.DocumentNeedsSaving,
			Shortcut = new CommandShortcut(ModifierKey.Control, "S"),
		};

		protected override void Run(IClientContext context)
		{
			var window = SD.Workbench.ActiveWorkbenchWindow;
			Editor.Commands.DocumentFormatter.RunSave([window.ActiveViewContent], () => {
				if (SD.Workbench.WorkbenchWindowCollection.Contains(window)) // not closed meanwhile
					Save(window);
			});
		}
		
		internal static void Save(IWorkbenchWindow window)
		{
			PendingEdits.FinishBeforeSave(window.ViewContents);
			foreach (var vc in window.ViewContents)
				Save(vc);
		}
		
		internal static void Save(IViewContent content)
		{
			if (content != null)
				PendingEdits.FinishBeforeSave([content]);
			if (content != null && content.IsDirty) {
				var customizedCommands = content.GetService<ICustomizedCommands>();
				if (customizedCommands != null && customizedCommands.SaveCommand()) {
					return;
				}
				if (content.IsViewOnly) {
					return;
				}
				
				foreach (OpenedFile file in content.Files.ToArray()) {
					if (file.IsDirty)
						Save(file);
				}
			}
		}
		
		public static void Save(OpenedFile file)
		{
			PendingEdits.FinishBeforeSave(file);
			if (file.IsUntitled) {
				SaveFileAs.Save(file);
			} else {
				FileAttributes attr = FileAttributes.ReadOnly | FileAttributes.Directory | FileAttributes.Offline | FileAttributes.System;
				if (File.Exists(file.FileName) && (File.GetAttributes(file.FileName) & attr) != 0) {
					SaveFileAs.Save(file);
				} else {
					FileUtility.ObservedSave(new NamedFileOperationDelegate(file.SaveToDisk), file.FileName, FileErrorPolicy.ProvideAlternative);
				}
			}
		}
	}
	
	[Contribution]
	public class ReloadFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Reload}") {
			Placements = [CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "SaveSeparator", insertAfter: "ReloadSeparator").WithPriority(50)],
			ItemId = "Reloadfile",
			EnabledWhen = ShellExtension.DocumentActive,
			Shortcut = new CommandShortcut(ModifierKey.Shift | ModifierKey.Control, "U"),
		};

		protected override void Run(IClientContext context)
		{
			IViewContent content = SD.Workbench.ActiveViewContent;
			if (content == null)
				return;
			OpenedFile file = content.PrimaryFile;
			if (file == null || file.IsUntitled)
				return;
			if (file.IsDirty == false
			    || SD.MessageService.AskQuestion("${res:ICSharpCode.SharpDevelop.Commands.ReloadFile.ReloadFileQuestion}"))
			{
				try
				{
					file.ReloadFromDisk();
				}
				catch(FileNotFoundException)
				{
					SD.MessageService.ShowWarning("${res:ICSharpCode.SharpDevelop.Commands.ReloadFile.FileDeletedMessage}");
					return;
				}
			}
		}
	}
	
	[Contribution]
	public class SaveFileAs : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.SaveAs}") {
			Placements = [CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "PrintSeparator", insertAfter: "Save").WithPriority(80)],
			ItemId = "SaveAs",
			EnabledWhen = ShellExtension.DocumentActive & !ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "viewonly"),
		};

		protected override void Run(IClientContext context)
		{
			Save(SD.Workbench.ActiveWorkbenchWindow);
		}
		
		internal static void Save(IWorkbenchWindow window)
		{
			PendingEdits.FinishBeforeSave(window.ViewContents);
			List<IViewContent> remainingViewContents = new List<IViewContent>();
			
			foreach (IViewContent content in window.ViewContents) {
				// try to run customized Save As Command, exclude ViewContent if successful
				var customizedCommands = content.GetService<ICustomizedCommands>();
				if (customizedCommands != null && customizedCommands.SaveAsCommand())
					continue;
				// exclude view only ViewContents
				if (content.IsViewOnly)
					continue;
				
				remainingViewContents.Add(content);
			}
			
			// save remaining files once (display Save As dialog)
			var files = remainingViewContents.SelectMany(content => content.Files).Distinct();
			
			foreach (var file in files)
				Save(file);
		}
		
		internal static void Save(OpenedFile file)
		{
			Debug.Assert(file != null);
			
			var fdiag = new SaveFileDialog {
				OverwritePrompt = true,
				AddExtension    = true,
				FileName        = Path.GetFileName(file.FileName)
			};
			// Without it the dialog opens in the folder of whatever was saved last, such as an exported PDF file.
			if (!file.IsUntitled)
				fdiag.InitialDirectory = Path.GetDirectoryName(file.FileName);
			
#pragma warning disable OD0001 // The file dialogs' filters have no counterpart for extensions.
			var fileFilters = ProjectService.GetFileFilters();
#pragma warning restore OD0001
			fdiag.Filter = String.Join("|", fileFilters);
			for (int i = 0; i < fileFilters.Count; ++i) {
				// All files for an extension that no other filter has, not the first of the list.
				if (fileFilters[i].Extensions == "*.*")
					fdiag.FilterIndex = i + 1;
				if (fileFilters[i].ContainsExtension(Path.GetExtension(file.FileName))) {
					fdiag.FilterIndex = i + 1;
					break;
				}
			}
			
			if (fdiag.ShowDialog(SD.Workbench.MainWindow) == true) {
				FileName fileName = FileName.Create(fdiag.FileName);
				if (!SD.FileService.CheckFileName(fileName)) {
					return;
				}
				if (FileUtility.ObservedSave(new NamedFileOperationDelegate(file.SaveToDisk), fileName) == FileOperationResult.OK) {
					SD.FileService.RecentOpen.AddRecentFile(fileName);
					SD.MessageService.ShowMessage(fileName, "${res:ICSharpCode.SharpDevelop.Commands.SaveFile.FileSaved}");
				}
			}
		}
	}
	
	[Contribution]
	public class OpenFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Open.File}") {
			Placements = [
				CommandPlacement.KnownPlacements.FileOpenMenu.WithPriority(10),
				CommandPlacement.KnownPlacements.StandardToolBar.WithPriority(20),
			],
			ItemId = "OpenFile",
			Icon = "Icons.16x16.OpenFileIcon",
			TooltipText = "${res:XML.MainMenu.FileMenu.Open.File.Description}",
			Shortcut = new CommandShortcut(ModifierKey.Control, "O"),
		};

		protected override void Run(IClientContext context)
		{
			var fdiag = new OpenFileDialog {
				AddExtension    = true,
#pragma warning disable OD0001 // The file dialogs' filters have no counterpart for extensions.
				Filter          = ProjectService.GetAllFilesFilter(),
#pragma warning restore OD0001
				FilterIndex     = 0,
				Multiselect     = true,
				CheckFileExists = true
			};
			
			if (fdiag.ShowDialog(SD.Workbench.MainWindow) == true) {
				OpenFiles(Array.ConvertAll(fdiag.FileNames, FileName.Create));
			}
		}
		
		protected virtual void OpenFiles(FileName[] fileNames)
		{
			foreach (var name in fileNames) {
				SD.FileService.OpenFile(name);
			}
		}
	}
	
	[Contribution]
	public class OpenFileWith : OpenFile
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Gui.ProjectBrowser.OpenWith}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu.WithPriority(20)],
			ItemId = "OpenWith",
		};

		protected override void OpenFiles(FileName[] fileNames)
		{
			SD.FileService.ShowOpenWithDialog(fileNames);
		}
	}

	[Contribution]
	public class ExitWorkbenchCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Exit}") {
			Placements = [CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertAfter: "ExitSeparator").WithPriority(170)],
			ItemId = "Exit",
			Icon = "Icons.16x16.CancelIcon",
		};

		protected override void Run(IClientContext context)
		{
			SD.Workbench.MainWindow.Close();
		}
	}

	[Contribution]
	public class ClearRecentFiles : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.ClearRecentFiles}") {
			Placements = [ShellPlacements.FileRecentFiles.WithInsertPosition(insertAfter: "RecentFilesSeparator").WithPriority(20)],
			ItemId = "ClearRecentFiles",
		};

		protected override void Run(IClientContext context)
		{
			SD.FileService.RecentOpen.ClearRecentFiles();
		}
	}

	[Contribution]
	public class ClearRecentProjects : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.ClearRecentProjects}") {
			Placements = [ShellPlacements.FileRecentProjects.WithInsertPosition(insertAfter: "RecentProjectsSeparator").WithPriority(20)],
			ItemId = "ClearRecentFiles",
		};

		protected override void Run(IClientContext context)
		{
			SD.FileService.RecentOpen.ClearRecentProjects();
		}
	}
}
