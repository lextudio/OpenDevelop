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
using System.Diagnostics;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands.TabStrip
{
	[Contribution]
	public class CloseFileTab : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.ContextMenu.Close}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithPriority(10)],
			ItemId = "Close",
			Icon = "Icons.16x16.CloseFileIcon",
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			if (window != null) {
				window.CloseWindow(false);
			}
		}
	}
	
	[Contribution]
	public class CloseAllButThisFileTab : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.ContextMenu.CloseAllButThis}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithInsertPosition(insertBefore: "CloseSeparator").WithPriority(20)],
			ItemId = "CloseAllButThis",
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow thisWindow = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			foreach (IWorkbenchWindow window in SD.Workbench.WorkbenchWindowCollection.ToArray()) {
				if (window != thisWindow) {
					if (!window.CloseWindow(false))
						break;
				}
			}
		}
	}
	
	[Contribution]
	public class SaveFileTab : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.ContextMenu.Save}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithInsertPosition(insertAfter: "CloseSeparator").WithPriority(40)],
			ItemId = "Save",
			Icon = "Icons.16x16.SaveIcon",
			EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "FileDirty") & !ShellContextKey.Has(ShellContextKey.OwnerState, "FileUntitled"),
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			if (window != null) {
				SaveFile.Save(window);
			}
		}
	}
	
	[Contribution]
	public class SaveFileAsTab : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.ContextMenu.SaveAs}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithInsertPosition(insertBefore: "SaveSeparator").WithPriority(50)],
			ItemId = "SaveAs",
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			
			if (window != null) {
				SaveFileAs.Save(window);
			}
		}
	}
	
	/// <summary>
	/// Copies the path to the clipboard.
	/// </summary>
	[Contribution]
	public class CopyPathName : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.CopyPathName}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithInsertPosition(insertAfter: "SaveSeparator").WithPriority(70)],
			ItemId = "CopyPathName",
			Icon = "Icons.16x16.Copy",
			EnabledWhen = !ShellContextKey.Has(ShellContextKey.OwnerState, "(FileUntitled|ViewContentWithoutFile)"),
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			SD.Clipboard.SetText(window.ActiveViewContent.PrimaryFileName ?? "");
		}
	}
	
	/// <summary>
	/// Opens the folder containing this file in the windows explorer.
	/// </summary>
	[Contribution]
	public class OpenFolderContainingFile : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.FileContainingFolderInExplorer}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithPriority(80)],
			ItemId = "OpenFolderContainingFileFromTab",
			Icon = "Icons.16x16.FolderOpen",
			EnabledWhen = !ShellContextKey.Has(ShellContextKey.OwnerState, "(FileUntitled|ViewContentWithoutFile)"),
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			string fileName = window.ActiveViewContent.PrimaryFileName;
			if (fileName != null && File.Exists(fileName)) {
				Process.Start("explorer", "/select,\"" + fileName + "\"");
			}
		}
	}

	/// <summary>
	/// Opens a command prompt at the file's location.
	/// </summary>
	[Contribution]
	public class OpenCommandPromptHere : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:OpenFileTabEventHandler.OpenCommandPromptHere}") {
			Placements = [CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithPriority(90)],
			ItemId = "OpenCommandPromptHereFromTab",
			EnabledWhen = !ShellContextKey.Has(ShellContextKey.OwnerState, "(FileUntitled|ViewContentWithoutFile)"),
		};

		protected override void Run(IClientContext context)
		{
			IWorkbenchWindow window = SDExtensibilityHost.CallerOf(context) as IWorkbenchWindow;
			string fileName = window.ActiveViewContent.PrimaryFileName;
			if (fileName == null)
				return;
			if (File.Exists(fileName))
				fileName = Path.GetDirectoryName(fileName);
			else if (!Directory.Exists(fileName))
				return;
			Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = fileName });
		}
	}
}
