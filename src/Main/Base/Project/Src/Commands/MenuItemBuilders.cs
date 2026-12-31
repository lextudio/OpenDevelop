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
	/// <summary>The navigation history by file, in the menu of the Navigate Back split button.</summary>
	[Contribution]
	public sealed class NavigationHistoryMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Navigation history") {
			Placements = [ShellPlacements.NavigateBack],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			if (!NavigationService.CanNavigateBack && !NavigationService.CanNavigateForwards)
				return [];
			var files = NavigationService.Points.GroupBy(point => (string)point.FileName).OrderBy(file => file.Key)
				.Select(file => new DynamicSubmenu(Path.GetFileName(file.Key).Replace("&", "&&"), file.Distinct().Select(point =>
					new DynamicMenuCommand(point.Description.Replace("&", "&&"), (_, _) => SD.MainThread.InvokeAsync(() => NavigationService.Go(point))))) {
					TooltipText = file.Key,
				});
			return [.. files, DynamicMenuItem.Separator,
				new DynamicMenuCommand("${res:XML.MainMenu.Navigation.ClearHistory}", (_, _) => SD.MainThread.InvokeAsync(NavigationService.ClearHistory))];
		}
	}
	
	[Contribution]
	public sealed class RecentFilesMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Recent files") {
			Placements = [ShellPlacements.FileRecentFiles.WithInsertPosition(insertBefore: "RecentFilesSeparator")],
			Order = 10,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> Items(SD.FileService.RecentOpen.RecentFiles, "${res:Dialog.Componnents.RichMenuItem.NoRecentFilesString}",
				file => { SD.FileService.OpenFile(FileName.Create(file)); return Task.CompletedTask; });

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
				SD.MessageService.ShowError("${res:XML.MainMenu.ToolMenu.ExternalTools.ExecutionFailed} '" + ex.Message);
				return;
			}
			
			// Not found in a Windows SDK: the system may find the tool by its name, and else the message has the name.
			const string SdkTool = "${SdkToolPath:";
			if (command.StartsWith(SdkTool, StringComparison.OrdinalIgnoreCase) && command.EndsWith('}'))
				command = command[SdkTool.Length..^1];

			// Replace Notepad with the platform's default text editor.
			if (string.Equals(command, "Notepad", StringComparison.OrdinalIgnoreCase))
			{
				command = ExternalTool.GetPlatformTextEditor();
				args    = ExternalTool.GetPlatformTextEditorArgs(args.Trim('"'));
			}
			
			if (tool.PromptForArguments) {
				args = SD.MessageService.ShowInputBox(tool.MenuCommand, "${res:XML.MainMenu.ToolMenu.ExternalTools.EnterArguments}", args);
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
				SD.MessageService.ShowError("${res:XML.MainMenu.ToolMenu.ExternalTools.ExecutionFailed} '" + command + " " + args + "'\n" + ex.Message);
			}
		}
	}
	
	/// <summary>The open documents, the active one checked, under a separator.</summary>
	[Contribution]
	public sealed class OpenDocumentsMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Open documents") {
			Placements = [ShellPlacements.Window.WithInsertPosition(insertAfter: "ResetWindowLayout")],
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
	
	[Contribution]
	public sealed class MainPadsMenuAnchor : PadsMenuAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Main pads") {
			Placements = [CommandPlacement.KnownPlacements.ViewMenu.WithInsertPosition(insertBefore: "Tools")],
		};

		protected override string Category => "Main";
	}

	[Contribution]
	public sealed class ToolPadsMenuAnchor : PadsMenuAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Tools pads") {
			Placements = [ShellPlacements.ViewTools],
		};

		protected override string Category => "Tools";
	}

	[Contribution]
	public sealed class DebuggerPadsMenuAnchor : PadsMenuAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Debugger pads") {
			Placements = [ShellPlacements.ViewDebugger],
		};

		protected override string Category => "Debugger";
	}

	/// <summary>Shows the pad of a <see cref="CommandKey"/>, for a menu item or button the user made of it.</summary>
	public sealed class ShowPadCommand(string commandKey) : System.Windows.Input.ICommand
	{
		public event EventHandler CanExecuteChanged { add {} remove {} }
		public bool CanExecute(object parameter) => true;
		public void Execute(object parameter)
			=> SD.Workbench.PadContentCollection.FirstOrDefault(pad => CommandKey.ForPad(pad.Id, pad.Class) == commandKey)?.BringPadToFront();
	}

	/// <summary>The pads of one category. Creating the items also binds the pads' shortcuts, so the main menu does it at startup.</summary>
	public abstract class PadsMenuAnchor : DynamicCommandAnchor
	{
		sealed class BringPadToFrontCommand(PadDescriptor pad) : System.Windows.Input.ICommand
		{
			public event EventHandler CanExecuteChanged { add {} remove {} }
			public void Execute(object parameter) => pad.BringPadToFront();
			public bool CanExecute(object parameter) => true;
		}

		protected abstract string Category { get; }

		// The tree of a Keystone Shell product shows folders or assemblies, and no solution.
		static string TitleOf(PadDescriptor pad)
			=> !ShellProduct.SupportsProjects && pad.Id == "ProjectBrowser" ? StringParser.Parse(ShellProduct.SupportsFolders ? "${res:ProjectBrowser.FolderView}" : "${res:ProjectBrowser.Assemblies}") : pad.Title;

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> SD.Workbench.PadContentCollection.Where(pad => pad.Category == Category)
				.Select(pad => new DynamicMenuCommand(TitleOf(pad), (_, _) => SD.MainThread.InvokeAsync(pad.BringPadToFront)) {
					Icon = pad.Icon,
					// Registered with or without a shortcut: an override can give the pad one.
					ShortcutText = KeyBindingService.Default.Register(SD.Workbench.MainWindow, CommandKey.ForPad(pad.Id, pad.Class), pad,
						pad.Shortcut, new BringPadToFrontCommand(pad), null, _ => { }),
				}).ToArray();
	}
}
