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
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Bookmarks
{
	[Contribution]
	public sealed class NextBookmarkPadCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.GotoNext.ToolTip}") {
			Placements = [
				CommandPlacement.KnownPlacements.BreakpointsPadToolBar.WithInsertPosition(insertBefore: "GotoInFolderSeparator").WithPriority(20),
				ShellPlacements.BookmarkPadToolbar.WithInsertPosition(insertBefore: "EnableDisableSeparator").WithPriority(30),
			],
			ItemId = "GotoNext",
			Icon = "Bookmarks.GotoNext",
		};

		protected override void Run(IClientContext context)
		{
			BookmarkPadViewModelBase pad = (BookmarkPadViewModelBase)SDExtensibilityHost.CallerOf(context);
			if (pad.ListView.Items.Count > 0) {
				pad.ListView.SelectedIndex = (pad.ListView.SelectedIndex + 1) % pad.ListView.Items.Count;
				SD.FileService.JumpToFilePosition(pad.SelectedItem.FileName, pad.SelectedItem.LineNumber, pad.SelectedItem.ColumnNumber);
			}
		}
	}
	
	[Contribution]
	public sealed class PrevBookmarkPadCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.GotoPrev.ToolTip}") {
			Placements = [
				CommandPlacement.KnownPlacements.BreakpointsPadToolBar.WithPriority(10),
				ShellPlacements.BookmarkPadToolbar.WithPriority(20),
			],
			ItemId = "GotoPrev",
			Icon = "Bookmarks.GotoPrev",
		};

		protected override void Run(IClientContext context)
		{
			BookmarkPadViewModelBase pad = (BookmarkPadViewModelBase)SDExtensibilityHost.CallerOf(context);
			if (pad.ListView.Items.Count > 0) {
				pad.ListView.SelectedIndex = (pad.ListView.SelectedIndex - 1 + pad.ListView.Items.Count) % pad.ListView.Items.Count;
				SD.FileService.JumpToFilePosition(pad.SelectedItem.FileName, pad.SelectedItem.LineNumber, pad.SelectedItem.ColumnNumber);
			}
		}
	}
	
	[Contribution]
	public class DeleteAllMarks : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.DeleteAllMarks.ToolTip}") {
			Placements = [ShellPlacements.BookmarkPadToolbar.WithInsertPosition(insertAfter: "EnableDisableSeparator").WithPriority(60)],
			ItemId = "DeleteAllMarks",
			Icon = "Bookmarks.DeleteAllMarks",
		};

		protected override void Run(IClientContext context)
		{
			BookmarkPadViewModelBase pad = (BookmarkPadViewModelBase)SDExtensibilityHost.CallerOf(context);
			foreach(SDBookmark bm in pad.Items.OfType<SDBookmark>().ToList()) {
				SD.BookmarkManager.RemoveMark(bm);
			}
		}
	}
	
	[Contribution]
	public class DeleteMark : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.DeleteMark.ToolTip}") {
			Placements = [ShellPlacements.BookmarkPadToolbar.WithInsertPosition(insertAfter: "EnableDisableSeparator").WithPriority(50)],
			ItemId = "DeleteMark",
			Icon = "Bookmarks.DeleteMark",
		};

		protected override void Run(IClientContext context)
		{
			BookmarkPadViewModelBase pad = (BookmarkPadViewModelBase)SDExtensibilityHost.CallerOf(context);
			var selectedItems = pad.SelectedItems.ToList();
			if (selectedItems.Any()) {
				foreach (var selectedItem in selectedItems) {
					SD.BookmarkManager.RemoveMark(selectedItem);
				}
			}
		}
	}
	
	/// <summary><see cref="DeleteMark"/> as the Breakpoints pad shows it.</summary>
	[Contribution]
	public sealed class DeleteSelectedBreakpoints : DeleteMark
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.DeleteMark.ToolTip}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar.WithInsertPosition(insertBefore: "DeleteMarkSeparator", insertAfter: "EnableDisableSeparator").WithPriority(60)],
			ItemId = "DeleteMark",
			Icon = "Icons.16x16.DeleteIcon",
		};
	}

	/// <summary><see cref="DeleteAllMarks"/> as the Breakpoints pad shows it.</summary>
	[Contribution]
	public sealed class DeleteAllBreakpoints : DeleteAllMarks
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.RemoveAllBreakpoints}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar.WithInsertPosition(insertAfter: "DeleteMarkSeparator").WithPriority(80)],
			ItemId = "DeleteAllBreakpoints",
			Icon = "Bookmarks.DeleteAllBreakpoints",
		};
	}

	[Contribution]
	public class EnableDisableAll : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:MainWindow.Windows.BookmarkPad.EnableDisableAll.ToolTip}") {
			Placements = [CommandPlacement.KnownPlacements.BreakpointsPadToolBar.WithInsertPosition(insertBefore: "EnableDisableSeparator", insertAfter: "GotoInFolderSeparator").WithPriority(40)],
			ItemId = "DisableAllBreakpoints",
			Icon = "Bookmarks.DisableAllBreakpoints",
		};

		protected override void Run(IClientContext context)
		{
			BookmarkPadViewModelBase pad = (BookmarkPadViewModelBase)SDExtensibilityHost.CallerOf(context);
			bool anyEnabled = pad.Items.OfType<IHaveStateEnabled>().Any(bp => bp.IsEnabled);
			foreach (var bp in pad.Items.OfType<IHaveStateEnabled>()) {
				bp.IsEnabled = !anyEnabled;
			}
		}
	}
}
