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
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands
{
	[Contribution]
	public class OptionsCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.ToolMenu.Options}") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu.WithInsertPosition(insertAfter: "LastSeparator").WithPriority(80)],
			ItemId = "Options",
			Icon = "Icons.16x16.Options",
		};

		public static bool? ShowTabbedOptions(string dialogTitle, AddInTreeNode node)
		{
			TabbedOptionsDialog o = new TabbedOptionsDialog(node.BuildChildItems<IOptionPanelDescriptor>(null));
			o.Title = dialogTitle;
			o.Owner = SD.Workbench.MainWindow;
			return o.ShowDialog();
		}
		
		public static bool? ShowTreeOptions(string dialogTitle, AddInTreeNode node)
		{
			return ShowTreeOptions(TreeViewOptionsDialog.DefaultDialogName, dialogTitle, node);
		}
		
		public static bool? ShowTreeOptions(string dialogName, string dialogTitle, AddInTreeNode node)
		{
			var stopwatch = Stopwatch.StartNew();
			var descriptors = node.BuildChildItems<IOptionPanelDescriptor>(null);
			LoggingService.Debug($"Options descriptors built in {stopwatch.ElapsedMilliseconds} ms.");
			TreeViewOptionsDialog o = new TreeViewOptionsDialog(descriptors, dialogName);
			LoggingService.Debug($"Options dialog shell created in {stopwatch.ElapsedMilliseconds} ms total.");
			o.Title = dialogTitle;
			o.Owner = SD.Workbench.MainWindow;
			return o.ShowDialog();
		}
		
		protected override void Run(IClientContext context) => ShowOptions();

		/// <summary>Tools &gt; Options; saves the properties when the dialog is accepted.</summary>
		public static void ShowOptions() => ShowOptions(null);

		/// <summary>The same, open at the page with the id <paramref name="pageId"/>.</summary>
		internal static void ShowOptions(string pageId)
		{
			var node = AddInTree.GetTreeNode("/SharpDevelop/Dialogs/OptionsDialog");
			var dialog = new TreeViewOptionsDialog(node.BuildChildItems<IOptionPanelDescriptor>(null), TreeViewOptionsDialog.DefaultDialogName) {
				Title = ResourceService.GetString("Dialog.Options.TreeViewOptions.DialogName"),
				Owner = SD.Workbench.MainWindow,
				InitialPageId = pageId
			};
			if (dialog.ShowDialog() == true) {
				// save properties after changing options
				SD.PropertyService.Save();
			}
		}
	}
	
	[Contribution]
	public class ToggleFullscreenCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.ViewMenu.FullScreen}") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu.WithInsertPosition(insertAfter: "ViewItemsSeparator").WithPriority(40)],
			ItemId = "FullScreen",
			Icon = "Icons.16x16.FullScreen",
		};

		protected override void Run(IClientContext context)
		{
			SD.Workbench.FullScreen = !SD.Workbench.FullScreen;
		}
	}
}
