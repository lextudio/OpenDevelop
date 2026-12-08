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

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	public class Execute : AbstractMenuCommand
	{
		protected bool withDebugger = true;
		protected bool withHotReload;

		// Run builds first, which cannot start while another build is running.
		public override bool IsEnabled {
			get { return !SD.BuildService.IsBuilding; }
			set { }
		}

		public override void Run()
		{
			// A Node/TypeScript folder workspace has no MSBuild solution: F5 runs its start script or main file.
			// F5 debugs the main file (or a plain "node <file>" start script); Ctrl+F5 and everything else runs the start script.
			if (ProjectService.OpenSolution == null && JavaScriptFolderWorkspace.Root is { } folderRoot) {
				if (withDebugger)
					NodeScriptRunner.TryDebug(folderRoot);
				else
					NodeScriptRunner.TryRun(folderRoot);
				return;
			}
			Build build = new BuildBeforeExecute();
			build.BuildComplete += delegate {
				if (build.LastBuildResults.ErrorCount == 0) {
					var solution = ProjectService.OpenSolution;
					if (solution.HasMultipleStartupProjects) {
						StartMultiple(solution);
						return;
					}
					StartupRun.End();
					IProject startupProject = solution.StartupProject;
					if (startupProject != null) {
						StartProject(startupProject, withDebugger);
					} else {
						MessageService.ShowError("${res:BackendBindings.ExecutionManager.CantExecuteDLLError}");
					}
				}
			};
			build.Run();
		}

		void StartProject(IProject project, bool debug)
		{
			LoggingService.Info("Debugger Command: Start (withDebugger=" + debug + ")");
			// F5 is the normal Visual Studio XAML Hot Reload journey. Keep the
			// explicit command for users who want to opt in from the menu, but
			// automatically configure the supported Uno launch adapter here so
			// the actual F5 command, build-before-run and debugger lifecycle are
			// all part of the same session.
			bool useHotReload = withHotReload || (HotReloadService.IsEnabled && HotReloadService.IsSupported(project, debug));
			if (useHotReload)
				project.StartWithHotReload(debug);
			else
				project.Start(debug);
		}

		// Multiple startup projects: at most one project runs under the managed debugger (started last, because the
		// debugger service refuses a run-without-debugging start while it debugs); the others run without it.
		void StartMultiple(ISolution solution)
		{
			var steps = StartupRun.Plan(solution.StartupEntries, forceWithoutDebugging: !withDebugger);
			if (steps.Count == 0) {
				MessageService.ShowError("No startup project is set to start. Use Configure Startup Projects in the solution context menu.");
				return;
			}
			if (solution.StartupEntries.Count(e => e.Action == StartupAction.Start) > 1 && withDebugger)
				SD.Log.Info("Multiple startup projects: only the first project asking for debugging runs under the debugger.");
			StartupRun.Begin();
			foreach (var step in steps) {
				try {
					StartProject(step.Project, step.WithDebugging);
				} catch (Exception ex) {
					// One failing project must not keep the others from starting.
					SD.Log.Warn("Unable to start " + step.Project.Name + ": " + ex.Message);
					MessageService.ShowError("Unable to start " + step.Project.Name + ": " + ex.Message);
				}
			}
		}
	}
	
	public class ExecuteWithoutDebugger : Execute
	{
		public override void Run()
		{
			withDebugger = false;
			base.Run();
		}
	}

	/// <summary>
	/// Starts the startup project in the explicit Hot Reload launch mode. This intentionally does
	/// not change the behaviour of Run, F5, or Start Without Debugging.
	/// </summary>
	public class ExecuteWithHotReload : Execute
	{
		public override void Run()
		{
			withDebugger = false;
			withHotReload = true;
			base.Run();
		}
	}
	
	public class ContinueDebuggingCommand : AbstractMenuCommand
	{
		// When not debugging this starts Execute, which builds first.
		public override bool IsEnabled {
			get { return ExternalDebugSessions.Current != null || SD.Debugger.IsDebugging || !SD.BuildService.IsBuilding; }
			set { }
		}

		public override void Run()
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
	
	public class BreakDebuggingCommand : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.Log.Info("Debugger Command: Break");
			SD.Debugger.Break();
		}
	}
	
	public class StopDebuggingCommand : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.Log.Info("Debugger Command: Stop");
			var external = ExternalDebugSessions.Current;
			// A page session runs next to the managed debugger of its server: one Stop ends both.
			if (external != null)
				external.Stop();
			if (external == null || SD.Debugger.IsDebugging)
				SD.Debugger.Stop();
			// Projects of a multiple-startup run that were started without the debugger stop together with it.
			StartupRun.StopAll();
		}
	}
	
	public class StepDebuggingCommand : AbstractMenuCommand
	{
		public override void Run()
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
	
	public class StepIntoDebuggingCommand : AbstractMenuCommand
	{
		public override void Run()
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
	
	public class StepOutDebuggingCommand : AbstractMenuCommand
	{
		public override void Run()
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
	
	public class ToggleBreakpointCommand : AbstractMenuCommand
	{
		public override void Run()
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			
			if (editor != null) {
				if (!string.IsNullOrEmpty(editor.FileName)) {
					SD.Debugger.ToggleBreakpointAt(editor, editor.Caret.Line, editor.Caret.Column);
				}
			}
		}
	}
	
	public class AttachToProcessCommand : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.Debugger.ShowAttachDialog();
		}
	}
	
	public class DetachFromProcessCommand : AbstractMenuCommand
	{
		public override void Run()
		{
			SD.Debugger.Detach();
		}
	}
	
	public class ExecuteLastBuild : AbstractMenuCommand
	{
		public override void Run()
		{
			if (ProjectService.OpenSolution == null)
				return;
			
			if (ProjectService.OpenSolution.StartupProject == null)
				return;
			
			ProjectService.OpenSolution.StartupProject.Start(false);
		}
	}
}
