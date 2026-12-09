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
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Internal.ExternalTool;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands
{
	public class NavigationHistoryMenuBuilder : IMenuItemBuilder
	{
		// TODO: refactor BuildSubmenu to add a choice between flat and perfile, eventually per class/method sorting of the list
		
		/*ToolStripItem[] BuildMenuFlat(ICollection<INavigationPoint> points, int additionalItems)
		{
			ToolStripItem[] items = new ToolStripItem[points.Count+additionalItems];
			MenuCommand cmd = null;
			INavigationPoint p = null;
			List<INavigationPoint> list = new List<INavigationPoint>(points);
			
			int n = points.Count-1; // the last point
			int i = 0;
			while (i<points.Count) {
				p = list[n-i];
				cmd = new MenuCommand(p.Description, new EventHandler(NavigateTo));
				cmd.Tag = p;
//					if (p == NavigationService.CurrentPosition) {
//						cmd.Text = "*** "+cmd.Text;
//					}
				items[i++] = cmd;
			}
			return items;
		}*/
		List<FrameworkElement> BuildMenuByFile(ICollection<INavigationPoint> points)
		{
			List<FrameworkElement> items = new List<FrameworkElement>();
			Dictionary<string, List<INavigationPoint>> files =
				new Dictionary<string, List<INavigationPoint>>();
			List<string> fileNames = new List<string>();
			
			foreach (INavigationPoint p in points) {
				if (p.FileName==null) {
					throw new ApplicationException("should not get here!");
				}
				if (!fileNames.Contains(p.FileName)) {
					fileNames.Add(p.FileName);
					files.Add(p.FileName, new List<INavigationPoint>());
				}
				if (!files[p.FileName].Contains(p)) {
					files[p.FileName].Add(p);
				}
			}
			
			fileNames.Sort();
			
			MenuItem containerItem = null;
			MenuItem cmd = null;
			
			foreach (string fname in fileNames) {
				
				// create a menu bucket
				containerItem = new MenuItem();
				containerItem.Header = System.IO.Path.GetFileName(fname);
				containerItem.ToolTip = fname;
				
				// sort and populate the bucket's contents
//				files[fname].Sort();
				foreach(INavigationPoint p in files[fname]) {
					cmd = new MenuItem();
					cmd.Header = p.Description;
					cmd.Click += NavigateTo;
					cmd.Tag = p;
					containerItem.Items.Add(cmd);
				}
				
				// if there's only one nested item, add it
				// to the result directly, ignoring the bucket
//				if (containerItem.DropDownItems.Count==1) {
//					items[i] = containerItem.DropDownItems[0];
//					items[i].Text = ((INavigationPoint)items[i].Tag).FullDescription;
//					i++;
//				} else {
//					// add the bucket to the result
//					items[i++] = containerItem;
//				}
				// add the bucket to the result
				items.Add(containerItem);
			}
			
			return items;
		}

		public IEnumerable<object> BuildItems(Codon codon, object owner)
		{
			if (NavigationService.CanNavigateBack || NavigationService.CanNavigateForwards) {
				ICollection<INavigationPoint> points = NavigationService.Points;

				//ToolStripItem[] items = BuildMenuFlat(points, numberOfAdditionalItems);
				var result = BuildMenuByFile(points);
				
				// additional item 1
				result.Add(new Separator());
				
				// additional item 2
				MenuItem clearHistory = new MenuItem();
				clearHistory.Header = StringParser.Parse("${res:XML.MainMenu.Navigation.ClearHistory}");
				clearHistory.Click += delegate { NavigationService.ClearHistory(); };
				result.Add(clearHistory);
				
				return result;
			}
			
			// default is to disable the dropdown feature...
			return null;
		}
		
		public void NavigateTo(object sender, EventArgs e)
		{
			MenuItem item = (MenuItem)sender;
			NavigationService.Go((INavigationPoint)item.Tag);
		}
	}
	
	/// <summary>The recently opened files, or a disabled line when there are none.</summary>
	[Contribution]
	public sealed class RecentFilesMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Recent files") {
			Placements = [ShellPlacements.FileRecentFiles.WithInsertPosition(insertBefore: "RecentFilesSeparator")],
			Order = 10,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> Items(SD.FileService.RecentOpen.RecentFiles, "${res:Dialog.Componnents.RichMenuItem.NoRecentFilesString}",
				file => { FileService.OpenFile(file); return Task.CompletedTask; });

		/// <summary>An item per file, the first ten with a digit as their access key.</summary>
		internal static IReadOnlyList<DynamicMenuItem> Items(IReadOnlyList<FileName> files, string noFiles, Func<FileName, Task> open)
		{
			if (files.Count == 0)
				return [new DynamicMenuCommand(noFiles, (_, _) => Task.CompletedTask) { IsEnabled = false }];
			return files.Select((file, i) => new DynamicMenuCommand((i < 10 ? "&" + ((i + 1) % 10) + " " : "") + file.ToString().Replace("&", "&&"),
				(_, _) => SD.MainThread.InvokeAsync(() => open(file)).Unwrap())).ToArray();
		}
	}
	
	/// <summary>The recently opened solutions and projects, or a disabled line when there are none.</summary>
	[Contribution]
	public sealed class RecentProjectsMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Recent projects") {
			Placements = [ShellPlacements.FileRecentProjects.WithInsertPosition(insertBefore: "RecentProjectsSeparator")],
			Order = 10,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> RecentFilesMenuAnchor.Items(SD.FileService.RecentOpen.RecentProjects, "${res:Dialog.Componnents.RichMenuItem.NoRecentProjectsString}",
				project => SD.ProjectService.OpenSolutionOrProjectAsync(project));
	}
	
	[Contribution]
	public sealed class ExternalToolsMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("External tools") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu.WithInsertPosition(insertBefore: "Separator1").WithPriority(10)],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> ToolLoader.Tool.Where(tool => tool.IsCurrentPlatform)
				.Select(tool => new DynamicMenuCommand(tool.ToString(), (_, _) => SD.MainThread.InvokeAsync(() => RunTool(tool)))).ToArray();

		static void RunTool(ExternalTool tool)
		{
			// Set these to somewhat useful values in case StingParser.Parse() passes when being called on one of them.
			string command = tool.Command;
			string args = tool.Arguments;

			// This needs it's own try/catch because if parsing these messages fail, the catch block after
			// the second try would also throw because MessageService.ShowError() calls StringParser.Parse()
			try {
				command = StringParser.Parse(tool.Command);
				args    = StringParser.Parse(tool.Arguments);
			} catch (Exception ex) {
				MessageService.ShowError("${res:XML.MainMenu.ToolMenu.ExternalTools.ExecutionFailed} '" + ex.Message);
				return;
			}
			
			// Replace Notepad with the platform's default text editor.
			if (string.Equals(command, "Notepad", StringComparison.OrdinalIgnoreCase))
			{
				command = ExternalTool.GetPlatformTextEditor();
				args    = ExternalTool.GetPlatformTextEditorArgs(args.Trim('"'));
			}
			
			if (tool.PromptForArguments) {
				args = MessageService.ShowInputBox(tool.MenuCommand, "${res:XML.MainMenu.ToolMenu.ExternalTools.EnterArguments}", args);
				if (args == null)
					return;
			}
			
			if (string.IsNullOrEmpty(args) || args.Trim('"', ' ').Length == 0) {
				args = "";
			}
			
			try {
				ProcessRunner processRunner = new ProcessRunner();
				processRunner.WorkingDirectory = DirectoryName.Create(StringParser.Parse(tool.InitialDirectory));
				if (tool.UseOutputPad) {
					processRunner.RunInOutputPadAsync(TaskService.BuildMessageViewCategory, command, ProcessRunner.CommandLineToArgumentArray(args)).FireAndForget();
				} else {
					processRunner.CreationFlags = ProcessCreationFlags.CreateNewConsole;
					processRunner.Start(command, ProcessRunner.CommandLineToArgumentArray(args));
				}
			} catch (Exception ex) {
				MessageService.ShowError("${res:XML.MainMenu.ToolMenu.ExternalTools.ExecutionFailed} '" + command + " " + args + "'\n" + ex.Message);
			}
		}
	}
	
	/// <summary>The open documents, the active one checked, under a separator.</summary>
	[Contribution]
	public sealed class OpenDocumentsMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Open documents") {
			Placements = [ShellPlacements.Window],
			Order = 100,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			var windows = SD.Workbench.WorkbenchWindowCollection;
			if (windows.Count == 0)
				return [];
			return [DynamicMenuItem.Separator, .. windows.Select(window => new DynamicMenuCommand(window.Title.Replace("&", "&&"),
				(_, _) => SD.MainThread.InvokeAsync(window.SelectWindow)) { IsChecked = SD.Workbench.ActiveWorkbenchWindow == window })];
		}
	}
	
	public class ToolsViewMenuBuilder : ViewMenuBuilder
	{
		protected override string Category {
			get {
				return "Tools";
			}
		}
	}
	
	public class MainViewMenuBuilder : ViewMenuBuilder
	{
		protected override string Category {
			get {
				return "Main";
			}
		}
	}
	
	public class DebugViewMenuBuilder : ViewMenuBuilder
	{
		protected override string Category {
			get {
				return "Debugger";
			}
		}
	}
	
	public abstract class ViewMenuBuilder : IMenuItemBuilder
	{
		class BringPadToFrontCommand : System.Windows.Input.ICommand
		{
			PadDescriptor padDescriptor;
			
			public BringPadToFrontCommand(PadDescriptor padDescriptor)
			{
				this.padDescriptor = padDescriptor;
			}
			
			public event EventHandler CanExecuteChanged { add {} remove {} }
			
			public void Execute(object parameter)
			{
				padDescriptor.BringPadToFront();
			}
			
			public bool CanExecute(object parameter)
			{
				return true;
			}
		}
		
		protected abstract string Category {
			get;
		}
		
		public IEnumerable<object> BuildItems(Codon codon, object owner)
		{
			List<object> list = new List<object>();
			foreach (PadDescriptor padContent in SD.Workbench.PadContentCollection) {
				if (padContent.Category == Category) {
					var item = new System.Windows.Controls.MenuItem();
					item.Header = ICSharpCode.Core.Presentation.MenuService.ConvertLabel(StringParser.Parse(padContent.Title));
					if (!string.IsNullOrEmpty(padContent.Icon)) {
						item.Icon = SD.ResourceService.GetImage(padContent.Icon).CreateImage();
					}
					item.Command = new BringPadToFrontCommand(padContent);
					// Registered with or without a shortcut: an override can give the pad one
					item.InputGestureText = Core.Presentation.KeyBindingService.Default.Register(
						SD.Workbench.MainWindow, Core.Presentation.CommandKey.ForPad(padContent.Id, padContent.Class), padContent,
						padContent.Shortcut, item.Command, null, text => item.InputGestureText = text);
					
					list.Add(item);
				}
			}
			return list;
		}
	}
}
