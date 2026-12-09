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
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands
{
	[Contribution]
	public class SelectNextWindow : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.NxtWindow}") {
			Placements = [ShellPlacements.Window.WithPriority(10)],
			ItemId = "NextWindow",
			Icon = "Icons.16x16.NextWindowIcon",
			EnabledWhen = ShellExtension.DocumentActive,
			Shortcut = new CommandShortcut(ModifierKey.Control, "Tab"),
		};

		protected override void Run(IClientContext context)
		{
			if (SD.Workbench.ActiveWorkbenchWindow == null ||
			   		SD.Workbench.WorkbenchWindowCollection.Count == 0) {
				return;
			}
			int index = SD.Workbench.WorkbenchWindowCollection.IndexOf(SD.Workbench.ActiveWorkbenchWindow);
			SD.Workbench.WorkbenchWindowCollection [(index + 1) % SD.Workbench.WorkbenchWindowCollection.Count].SelectWindow();
		}
	}
	
	/// <summary>
	/// Keeps the active document open when it is only being previewed: its tab stops being the preview tab,
	/// so the next previewed file no longer replaces it.
	/// </summary>
	[Contribution]
	public class KeepTabOpen : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.KeepTabOpen}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "NxtPrvSeparator").WithPriority(40)],
			ItemId = "KeepTabOpen",
			EnabledWhen = ShellExtension.DocumentActive,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Alt, "Home"),
		};

		protected override void Run(IClientContext context)
		{
			var window = SD.Workbench.ActiveWorkbenchWindow;
			if (window != null && window.IsPreview)
				window.IsPreview = false;
		}
	}

	[Contribution]
	public class SelectPrevWindow : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.WindowMenu.PrvWindow}") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertBefore: "NxtPrvSeparator").WithPriority(20)],
			ItemId = "PrevWindow",
			Icon = "Icons.16x16.PrevWindowIcon",
			EnabledWhen = ShellExtension.DocumentActive,
			Shortcut = new CommandShortcut(ModifierKey.Shift | ModifierKey.Control, "Tab"),
		};

		protected override void Run(IClientContext context)
		{
			if (SD.Workbench.ActiveWorkbenchWindow == null ||
					SD.Workbench.WorkbenchWindowCollection.Count == 0) {
				return;
			}
			int index = SD.Workbench.WorkbenchWindowCollection.IndexOf(SD.Workbench.ActiveWorkbenchWindow);
			SD.Workbench.WorkbenchWindowCollection [(index + SD.Workbench.WorkbenchWindowCollection.Count - 1) % SD.Workbench.WorkbenchWindowCollection.Count].SelectWindow();
		}
	}
	
	[Contribution]
	public class CloseAllWindows : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.CloseAll}") {
			Placements = [
				ShellPlacements.Window.WithPriority(50),
				CommandPlacement.KnownPlacements.DocumentTabContextMenu.WithInsertPosition(insertBefore: "CloseAllButThis", insertAfter: "Close").WithPriority(20),
			],
			ItemId = "CloseAll",
			Icon = "Icons.16x16.CloseAllDocuments",
			EnabledWhen = ShellExtension.DocumentActive,
		};

		protected override void Run(IClientContext context)
		{
			SD.Workbench.CloseAllViews();
		}
	}
	
}
