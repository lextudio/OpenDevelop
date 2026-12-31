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
using ICSharpCode.SharpDevelop.Editor.Bookmarks;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project.HotReload;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

#pragma warning disable OD0001 // The command classes are obsolete for add-ins; these are the IDE's own menu commands.
namespace ICSharpCode.SharpDevelop.Project.Commands
{
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().DebugAsync or RunAsync instead, or SD.Debugger in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class Execute : MainThreadCommand
	{
		/// <summary>There is something to run: a solution, a folder, or a file opened alone that runs by itself.</summary>
		internal static ActivationConstraint CanRun => ShellExtension.CanRunWorkspace | ShellExtension.RunnableFileActive;

		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.RunMenu.Run.Description}") {
			Placements = [CommandPlacement.ToolBar("Debug").WithInsertPosition(insertBefore: "LaunchTarget").WithPriority(10)],
			ItemId = "Run",
			Icon = "Icons.16x16.RunProgramIcon",
			EnabledWhen = Execute.CanRun & ShellExtension.NoDebugSession & ShellExtension.CanStart,
			VisibleWhen = ShellExtension.DebuggerSupports("Start") & ShellExtension.StartButtonsVisible,
		};

		/// <summary>
		/// For the window's own key handler: a key starts no program when the menu would not, because one is debugged already or a build runs
		/// that no designer started.
		/// </summary>
		internal static bool KeyMayStart => !SD.Debugger.IsDebugging && ExternalDebugSessions.Current == null
			&& (!SD.BuildService.IsBuilding || StartAfterDesignerBuild.Instance.IsBuilding);

		protected bool withDebugger = true;
		protected bool withHotReload;

		protected override void Run(IClientContext context)
		{
			// A folder workspace has no MSBuild solution: F5 debugs and Ctrl+F5 runs the file in the active editor when it
			// runs by itself, else the folder's Node start script or main file, else the folder's only such file.
			if (SD.ProjectService.CurrentSolution == null && FolderWorkspace.Root is { } folderRoot) {
				FolderWorkspace.Start(folderRoot, SD.Workbench.ActiveViewContent?.PrimaryFileName?.ToString(), withDebugger);
				return;
			}
			// A file opened alone, without a folder or solution.
			if (SD.ProjectService.CurrentSolution == null && ShellContextKey.ActiveRunnableFilePath() is { } file) {
				FileRunners.Start(file, withDebugger);
				return;
			}
			// The menu is disabled then, but F5 also comes from the window's own key handler.
			if (SD.ProjectService.CurrentSolution == null)
				return;
			if (StartAfterDesignerBuild.Instance.Keep(SD.ProjectService.CurrentSolution, () => Run(context)))
				return;
			Build build = new BuildBeforeExecute();
			build.BuildComplete += delegate {
				if (build.LastBuildResults.ErrorCount == 0) {
					var solution = SD.ProjectService.CurrentSolution;
					if (solution.HasMultipleStartupProjects) {
						StartMultiple(solution, withDebugger, withHotReload);
						return;
					}
					StartupRun.End();
					IProject startupProject = solution.StartupProject;
					if (startupProject != null) {
						StartProject(startupProject, withDebugger, withHotReload);
					} else {
						SD.MessageService.ShowError("${res:BackendBindings.ExecutionManager.CantExecuteDLLError}");
					}
				}
			};
			build.Run();
		}

		internal static void StartProject(IProject project, bool debug, bool withHotReload = false, bool mayUseHotReload = true)
		{
			LoggingService.Info("Debugger Command: Start (withDebugger=" + debug + ")");
			// An extension may have its own way to start this kind of project, such as an Aspire AppHost. Start Hot Reload is
			// an explicit choice of the IDE's own.
			if (withHotReload || !ExtensionProjectLauncher.TryLaunch(project, debug, () => StartProjectDirectly(project, debug, false, mayUseHotReload)))
				StartProjectDirectly(project, debug, withHotReload, mayUseHotReload);
		}

		static void StartProjectDirectly(IProject project, bool debug, bool withHotReload, bool mayUseHotReload)
		{
			// F5 is the normal Visual Studio XAML Hot Reload journey. Keep the
			// explicit command for users who want to opt in from the menu, but
			// automatically configure the supported Uno launch adapter here so
			// the actual F5 command, build-before-run and debugger lifecycle are
			// all part of the same session.
			bool useHotReload = withHotReload || (HotReloadService.IsEnabled && mayUseHotReload && HotReloadService.IsSupported(project, debug));
			if (useHotReload)
				project.StartWithHotReload(debug);
			else
				project.Start(debug);
		}

		// Multiple startup projects: each is debugged or runs without the debugger, as it is set. One of them gets Hot Reload.
		internal static void StartMultiple(ISolution solution, bool withDebugger, bool withHotReload = false)
		{
			var steps = StartupRun.Plan(solution.StartupEntries, forceWithoutDebugging: !withDebugger);
			if (steps.Count == 0) {
				SD.MessageService.ShowError("${res:Dialog.StartupProjects.NothingToStart}");
				return;
			}
			IProject hotReloadProject = HotReloadService.IsEnabled
				? StartupRun.ChooseHotReloadProject(steps, step => HotReloadService.IsSupported(step.Project, step.WithDebugging)) : null;
			if (withHotReload) // an explicit choice: without a project that supports it, the first one says why
				hotReloadProject ??= steps[0].Project;
			// Once, so that a project's failure to start is not wiped out by the start of the next one.
			BaseDebuggerService.ClearDebugMessages();
			using var run = StartupRun.Begin(hotReloadProject);
			foreach (var step in steps) {
				try {
					bool isHotReloadProject = ReferenceEquals(step.Project, hotReloadProject);
					StartProject(step.Project, step.WithDebugging, withHotReload && isHotReloadProject, isHotReloadProject);
				} catch (Exception ex) {
					// One failing project must not keep the others from starting.
					SD.Log.Warn("Unable to start " + step.Project.Name + ": " + ex.Message);
					SD.MessageService.ShowErrorFormatted("${res:FileBasedApp.RunError}", step.Project.Name, ex.Message);
				}
			}
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().DebugAsync or RunAsync instead, or SD.Debugger in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class ExecuteWithoutDebugger : Execute
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.RunWithoutDebug}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(20),
				CommandPlacement.ToolBar("Debug").WithInsertPosition(insertAfter: "LaunchTarget").WithPriority(30).WithVisibleWhen(ShellExtension.StartButtonsVisible),
			],
			ItemId = "RunWithoutDebugger",
			Icon = "Icons.16x16.Debug.StartWithoutDebugging",
			TooltipText = "${res:XML.MainMenu.DebugMenu.RunWithoutDebug.Description}",
			EnabledWhen = Execute.CanRun & ShellExtension.NoDebugSession & ShellExtension.CanStart,
			VisibleWhen = ShellExtension.DebuggerSupports("StartWithoutDebugging"),
			Shortcut = new CommandShortcut(ModifierKey.Control, "F5"),
		};

		protected override void Run(IClientContext context)
		{
			withDebugger = false;
			base.Run(context);
		}
	}

	/// <summary>
	/// Starts the startup project in the explicit Hot Reload launch mode. This intentionally does
	/// not change the behaviour of Run, F5, or Start Without Debugging.
	/// </summary>
	[Contribution]
	public class ExecuteWithHotReload : Execute
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.StartHotReload}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(30),
				CommandPlacement.ToolBar("Debug").WithPriority(40)
					.WithVisibleWhen(ShellExtension.StartButtonsVisible & ActivationConstraint.ClientContext(ShellContextKey.HotReloadSupported, "^true$")),
			],
			ItemId = "StartHotReload",
			Icon = "Icons.16x16.HotReload",
			TooltipText = "${res:XML.MainMenu.DebugMenu.StartHotReload.Description}",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.NoDebugSession & ActivationConstraint.ClientContext(ShellContextKey.HotReloadSupported, "^true$") & ShellExtension.CanStart,
		};

		protected override void Run(IClientContext context)
		{
			withDebugger = false;
			withHotReload = true;
			base.Run(context);
		}
	}
	
	[Contribution]
	public class ContinueDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.Continue}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertBefore: "BeforeSteppingSeparator").WithPriority(120),
				CommandPlacement.ToolBar("Debug").WithPriority(50).WithVisibleWhen(ShellExtension.IsDebugging | ShellExtension.ExternalSession),
			],
			ItemId = "Continue",
			Icon = "Icons.16x16.Debug.Continue",
			TooltipText = "${res:XML.MainMenu.DebugMenu.Continue.Description}",
			EnabledWhen = ShellExtension.DebuggeePaused,
			VisibleWhen = ShellExtension.DebuggerSupports("ExecutionControl"),
			Shortcut = new CommandShortcut(ModifierKey.None, "F5"),
		};

		protected override void Run(IClientContext context)
		{
			var external = ExternalDebugSessions.Current;
			if (ExternalDebugSessions.HandlesExecutionCommands(external, SD.Debugger.IsDebugging)) {
				// Run while a browser session is live must not start a second one; it only resumes a paused one.
				SD.Log.Info("Debugger Command: Continue (external session)");
				if (external.IsPaused)
					external.Continue();
			} else if (SD.Debugger.IsDebugging) {
				SD.Log.Info("Debugger Command: Continue");
				SD.Debugger.Continue();
			} else {
				SD.Log.Info("Debugger Command: Run");
				new Execute().Run();
			}
		}
	}
	
	/// <summary><see cref="ContinueDebuggingCommand"/> under the name it has while nothing is being debugged: both are F5.</summary>
	[Contribution]
	public sealed class StartDebuggingCommand : ContinueDebuggingCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.RunMenu.Run}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(10)],
			ItemId = "Run",
			Icon = "Icons.16x16.RunProgramIcon",
			EnabledWhen = Execute.CanRun & ShellExtension.NoDebugSession & ShellExtension.CanStart,
			VisibleWhen = ShellExtension.DebuggerSupports("Start"),
			Shortcut = new CommandShortcut(ModifierKey.None, "F5"),
		};
	}

	[Contribution]
	public class BreakDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.Break}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertAfter: "ExecutionControlSeparator").WithPriority(110),
				CommandPlacement.ToolBar("Debug").WithPriority(60).WithVisibleWhen(ShellExtension.IsDebugging),
			],
			ItemId = "Break",
			Icon = "Icons.16x16.Debug.Break",
			TooltipText = "${res:XML.MainMenu.DebugMenu.Break.Description}",
			EnabledWhen = ShellExtension.IsDebugging & ShellExtension.IsProcessRunning,
			VisibleWhen = ShellExtension.DebuggerSupports("ExecutionControl"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Log.Info("Debugger Command: Break");
			SD.Debugger.Break();
		}
	}
	
	[Contribution]
	public class StopDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.Stop}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(70),
				CommandPlacement.ToolBar("Debug").WithInsertPosition(insertBefore: "SteppingSeparator").WithPriority(70),
			],
			ItemId = "Stop",
			Icon = "Icons.16x16.StopProcess",
			TooltipText = "${res:XML.MainMenu.DebugMenu.Stop.Description}",
			EnabledWhen = ShellExtension.IsDebugging | ShellExtension.IsProcessRunning | ShellExtension.ExternalSession,
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Stop"),
			Shortcut = new CommandShortcut(ModifierKey.Shift, "F5"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Log.Info("Debugger Command: Stop");
			StopEverything();
		}

		/// <summary>Ends all that the IDE debugs, and what it runs along with that.</summary>
		internal static void StopEverything()
		{
			var external = ExternalDebugSessions.Current;
			// A page session runs next to the managed debugger of its server: one Stop ends both.
			if (external != null)
				external.Stop();
			if (external == null || SD.Debugger.IsDebugging)
				SD.Debugger.Stop();
			// So do the projects an extension runs, also when a page session holds their place.
			ProjectSessions.StopAll();
			// Projects of a multiple-startup run that were started without the debugger stop together with it.
			StartupRun.StopAll();
		}
	}
	
	[Contribution]
	public class StepDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.StepOver}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertAfter: "BeforeSteppingSeparator").WithPriority(140),
				CommandPlacement.ToolBar("Debug").WithInsertPosition(insertAfter: "SteppingSeparator").WithPriority(90),
			],
			ItemId = "Step over",
			Icon = "Icons.16x16.Debug.StepOver",
			TooltipText = "${res:XML.MainMenu.DebugMenu.StepOver.Description}",
			EnabledWhen = (ShellExtension.DebuggeePaused | (ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Start") & ShellExtension.SolutionOpen)),
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Stepping"),
			Shortcut = new CommandShortcut(ModifierKey.None, "F10"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Log.Info("Debugger Command: StepOver");
			var external = ExternalDebugSessions.Current;
			if (ExternalDebugSessions.HandlesExecutionCommands(external, SD.Debugger.IsDebugging)) {
				if (external.IsPaused)
					external.StepOver();
			} else if (!SD.Debugger.IsDebugging) {
				SD.Debugger.BreakAtBeginning = true;
				new Execute().Run();
			} else {
				SD.Debugger.StepOver();
			}
		}
	}
	
	[Contribution]
	public class StepIntoDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.StepInto}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithPriority(150),
				CommandPlacement.ToolBar("Debug").WithPriority(100),
			],
			ItemId = "Step into",
			Icon = "Icons.16x16.Debug.StepInto",
			TooltipText = "${res:XML.MainMenu.DebugMenu.StepInto.Description}",
			EnabledWhen = (ShellExtension.DebuggeePaused | (ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Start") & ShellExtension.SolutionOpen)),
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Stepping"),
			Shortcut = new CommandShortcut(ModifierKey.None, "F11"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Log.Info("Debugger Command: StepInto");
			var external = ExternalDebugSessions.Current;
			if (ExternalDebugSessions.HandlesExecutionCommands(external, SD.Debugger.IsDebugging)) {
				if (external.IsPaused)
					external.StepInto();
			} else if (!SD.Debugger.IsDebugging) {
				SD.Debugger.BreakAtBeginning = true;
				new Execute().Run();
			} else {
				SD.Debugger.StepInto();
			}
		}
	}
	
	[Contribution]
	public class StepOutDebuggingCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.StepOut}") {
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertBefore: "ToggleBreakpointSeparator").WithPriority(160),
				CommandPlacement.ToolBar("Debug").WithPriority(110),
			],
			ItemId = "Step out",
			Icon = "Icons.16x16.Debug.StepOut",
			TooltipText = "${res:XML.MainMenu.DebugMenu.StepOut.Description}",
			EnabledWhen = ShellExtension.DebuggeePaused,
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Stepping"),
			Shortcut = new CommandShortcut(ModifierKey.Shift, "F11"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Log.Info("Debugger Command: StepOut");
			var external = ExternalDebugSessions.Current;
			if (ExternalDebugSessions.HandlesExecutionCommands(external, SD.Debugger.IsDebugging)) {
				if (external.IsPaused)
					external.StepOut();
			} else {
				SD.Debugger.StepOut();
			}
		}
	}
	
	[Contribution]
	public class ToggleBreakpointCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.ToggleBreakpoint}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertAfter: "ToggleBreakpointSeparator").WithPriority(180)],
			ItemId = "Toggle Breakpoint",
			Icon = "Bookmarks.Breakpoint",
			EnabledWhen = (ShellExtension.EditorActive & !ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "untitled")),
			Shortcut = new CommandShortcut(ModifierKey.None, "F7"),
		};

		protected override void Run(IClientContext context)
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			
			if (editor != null) {
				if (!string.IsNullOrEmpty(editor.FileName)) {
					SD.Debugger.ToggleBreakpointAt(editor, editor.Caret.Line, editor.Caret.Column);
				}
			}
		}
	}
	
	[Contribution]
	public class AttachToProcessCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.Attach}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(80)],
			ItemId = "Attach",
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Attaching"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Debugger.ShowAttachDialog();
		}
	}
	
	[Contribution]
	public class DetachFromProcessCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.Detach}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithInsertPosition(insertBefore: "ExecutionControlSeparator").WithPriority(90)],
			ItemId = "Detach",
			EnabledWhen = ShellExtension.IsDebugging,
			VisibleWhen = ShellContextKey.Has(ShellContextKey.DebuggerSupports, "Detaching"),
		};

		protected override void Run(IClientContext context)
		{
			SD.Debugger.Detach();
		}
	}
	
	[Contribution]
	public class ExecuteLastBuild : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.RunLastBuild}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(60)],
			ItemId = "RunWithoutBuild",
			EnabledWhen = ShellExtension.SolutionOpen & !ShellExtension.IsDebugging,
			Shortcut = new CommandShortcut(ModifierKey.Control | ModifierKey.Shift, "F5"),
		};

		protected override void Run(IClientContext context)
		{
			if (SD.ProjectService.CurrentSolution == null)
				return;
			
			if (SD.ProjectService.CurrentSolution.StartupProject == null)
				return;
			
			SD.ProjectService.CurrentSolution.StartupProject.Start(false);
		}
	}
}
