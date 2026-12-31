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
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Gui;
using System.Windows.Input;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

#pragma warning disable OD0001 // The command classes are obsolete for add-ins; these are the IDE's own menu commands.
namespace ICSharpCode.SharpDevelop.Project.Commands
{
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public abstract class AbstractBuildMenuCommand : MainThreadCommand
	{
		public virtual bool CanRunBuild {
			get {
				return SD.ProjectService.CurrentSolution!=null;
			}
		}

		public virtual void BeforeBuild()
		{
			TaskService.BuildMessageViewCategory.ClearText();
			TaskService.ClearExceptCommentTasks();
			ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
		}
		
		public virtual void AfterBuild() {}
		
		protected override void Run(IClientContext context)
		{
			if (CanRunBuild) {
				// Chosen while a designer builds its page's project: this build follows, and clears the errors of that one.
				if (context != null && StartAfterDesignerBuild.Instance.Keep(SD.ProjectService.CurrentSolution, RunLater(context)))
					return;
				if (SD.Debugger.IsDebuggerLoaded && SD.Debugger.IsDebugging) {
					if (SD.MessageService.AskQuestion("${res:XML.MainMenu.RunMenu.Compile.StopDebuggingQuestion}",
					                               "${res:XML.MainMenu.RunMenu.Compile.StopDebuggingTitle}"))
					{
						SD.Debugger.Stop();
					} else {
						return;
					}
				}
				BeforeBuild();
				StartBuild();
			} else {
				AddNoSingleFileCompilationError();
			}
		}
		
		/// <summary>What runs this command after a designer's build.</summary>
		private protected virtual Action RunLater(IClientContext context) => () => Run(context);

		BuildResults lastBuildResults;
		
		public BuildResults LastBuildResults {
			get { return lastBuildResults; }
			protected set { lastBuildResults = value; }
		}
		
		protected void CallbackMethod(BuildResults results)
		{
			lastBuildResults = results;
			AfterBuild();
			OnBuildComplete(EventArgs.Empty);
		}
		
		public abstract void StartBuild();
		
		public event EventHandler BuildComplete;
		
		protected virtual void OnBuildComplete(EventArgs e)
		{
			if (BuildComplete != null) {
				BuildComplete(this, e);
			}
		}
		
		/// <summary>
		/// Notifies the user that #develp's internal MSBuildEngine
		/// implementation only supports compiling solutions and projects;
		/// it does not allow compiling individual files.
		/// </summary>
		/// <remarks>Adds a message to the <see cref="TaskService"/> and
		/// shows the <see cref="ErrorListPad"/>.</remarks>
		public static void AddNoSingleFileCompilationError()
		{
			TaskService.Add(new SDTask(null, StringParser.Parse("${res:BackendBindings.ExecutionManager.NoSingleFileCompilation}"), 0, 0, TaskType.Error));
			SD.Workbench.GetPad("ICSharpCode.SharpDevelop.Gui.ErrorListPad").BringPadToFront();
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class Build : AbstractBuildMenuCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.BuildSolution}") {
			Placements = [
				ShellPlacements.Build.WithPriority(10),
				CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithPriority(10),
				CommandPlacement.ToolBar("Build").WithPriority(10),
			],
			ItemId = "Build",
			Icon = "Icons.16x16.BuildCombine",
			TooltipText = "${res:XML.MainMenu.RunMenu.BuildSolution.Description}",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.CanStart,
			Shortcut = new CommandShortcut(ModifierKey.None, "F8"),
		};

		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(SD.ProjectService.CurrentSolution, new BuildOptions(BuildTarget.Build)));
		}
	}
	
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class BuildBeforeExecute : Build
	{
		protected override void Run(IClientContext context)
		{
			if (BuildOptions.BuildOnExecute == BuildDetection.DoNotBuild) {
				LastBuildResults = new BuildResults { Result = BuildResultCode.Success };
				OnBuildComplete(EventArgs.Empty);
			} else {
				base.Run(context);
			}
		}
		
		public override async void StartBuild()
		{
			var options = new BuildOptions(BuildTarget.Build) { BuildDetection = BuildOptions.BuildOnExecute };
			CallbackMethod(await SD.BuildService.BuildAsync(SD.ProjectService.CurrentSolution, options));
		}
	}
	
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class BuildProjectBeforeExecute : BuildProject
	{
		public BuildProjectBeforeExecute(IProject project) : base(project)
		{
		}
		
		protected override void Run(IClientContext context)
		{
			if (BuildOptions.BuildOnExecute == BuildDetection.DoNotBuild) {
				LastBuildResults = new BuildResults { Result = BuildResultCode.Success };
				OnBuildComplete(EventArgs.Empty);
			} else {
				base.Run(context);
			}
		}
		
		public override async void StartBuild()
		{
			var options = new BuildOptions(BuildTarget.Build) { BuildDetection = BuildOptions.BuildOnExecute };
			CallbackMethod(await SD.BuildService.BuildAsync(this.ProjectToBuild, options));
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class Rebuild : Build
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.RebuildSolution}") {
			Placements = [
				ShellPlacements.Build.WithPriority(20),
				CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithPriority(20),
			],
			ItemId = "Rebuild",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.CanStart,
			Shortcut = new CommandShortcut(ModifierKey.Alt, "F8"),
		};

		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(SD.ProjectService.CurrentSolution, new BuildOptions(BuildTarget.Rebuild)));
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class Clean : AbstractBuildMenuCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.CleanSolution}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertBefore: "Separator1").WithPriority(30),
				CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "CombineBuildGroupSeparator").WithPriority(30),
			],
			ItemId = "Clean",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.CanStart,
		};

		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(SD.ProjectService.CurrentSolution, new BuildOptions(BuildTarget.Clean)));
		}
	}
	
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public abstract class AbstractProjectBuildMenuCommand : AbstractBuildMenuCommand
	{
		protected IProject targetProject;
		protected IProject ProjectToBuild {
			get {
				return targetProject ?? SD.ProjectService.CurrentProject;
			}
		}
		
		public override bool CanRunBuild {
			get {
				return base.CanRunBuild && this.ProjectToBuild != null;
			}
		}

		/// <summary>Builds the project that is current now, when the command is chosen, whichever file the user goes to until then.</summary>
		private protected override Action RunLater(IClientContext context)
		{
			IProject chosen = this.ProjectToBuild;
			return () => {
				IProject target = targetProject;
				// Gone from the solution since then: the current one, as without the wait.
				if (SD.ProjectService.CurrentSolution?.Projects.Contains(chosen) == true)
					targetProject = chosen;
				try {
					// StartBuild reads the project before it first waits.
					Run(context);
				} finally {
					targetProject = target;
				}
			};
		}
	}
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class BuildProject : AbstractProjectBuildMenuCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.BuildProject}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertAfter: "Separator1").WithPriority(50).WithVisibleWhen(ShellExtension.ProjectActive),
				CommandPlacement.ToolBar("Build").WithPriority(20),
			],
			ItemId = "Build project",
			Icon = "Icons.16x16.BuildCurrentSelectedProject",
			TooltipText = "${res:XML.MainMenu.RunMenu.BuildProject.Description}",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.ProjectActive & ShellExtension.CanStart,
			Shortcut = new CommandShortcut(ModifierKey.None, "F9"),
		};

		public BuildProject()
		{
		}
		public BuildProject(IProject targetProject)
		{
			this.targetProject = targetProject;
		}
		
		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(this.ProjectToBuild, new BuildOptions(BuildTarget.Build)));
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class RebuildProject : BuildProject
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.RebuildProject}") {
			Placements = [
				ShellPlacements.Build.WithPriority(60).WithVisibleWhen(ShellExtension.ProjectActive),
			],
			ItemId = "Rebuild project",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.ProjectActive & ShellExtension.CanStart,
			Shortcut = new CommandShortcut(ModifierKey.Alt, "F9"),
		};

		public RebuildProject() {}
		public RebuildProject(IProject targetProject) : base(targetProject) {}
		
		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(this.ProjectToBuild, new BuildOptions(BuildTarget.Rebuild)));
		}
	}
	
	[Contribution]
	[Obsolete("Use Extensibility.Workspaces().BuildAsync, RebuildAsync or CleanAsync instead, or SD.BuildService in code that runs in the IDE's process; see doc/technotes/extensibility-v2-design.md.", DiagnosticId = "OD0001")]
	public class CleanProject : AbstractProjectBuildMenuCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.CleanProject}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertBefore: "Separator2").WithPriority(70).WithVisibleWhen(ShellExtension.ProjectActive),
			],
			ItemId = "Clean project",
			EnabledWhen = ShellExtension.SolutionOpen & ShellExtension.ProjectActive & ShellExtension.CanStart,
		};

		public override async void StartBuild()
		{
			CallbackMethod(await SD.BuildService.BuildAsync(this.ProjectToBuild, new BuildOptions(BuildTarget.Clean)));
		}
	}
	
	/// <summary>
	/// Build > Build File-Based App: <c>dotnet build</c> on the C# file-based app in the active editor, with the SDK selected in
	/// Options (doc/technotes/file-based-apps.md). Shown only for such an app; a folder of apps has no solution to build.
	/// </summary>
	[Contribution]
	public class BuildFileBasedApp : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.BuildFileBasedApp}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertAfter: "Separator1").WithPriority(45).WithVisibleWhen(ShellExtension.FileBasedAppActive),
			],
			ItemId = "Build file-based app",
			Icon = "Icons.16x16.BuildCurrentSelectedProject",
			EnabledWhen = ShellExtension.FileBasedAppActive & ShellExtension.NotBuilding,
		};

		protected virtual bool Rebuild => false;

		protected override void Run(IClientContext context)
		{
			string file = ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.ActiveFileBasedAppFile();
			if (file != null)
				FileBasedAppRunner.TryBuild(file, Rebuild);
		}
	}

	/// <summary>Build > Rebuild File-Based App: <see cref="BuildFileBasedApp"/> without reusing what an earlier build left.</summary>
	[Contribution]
	public sealed class RebuildFileBasedApp : BuildFileBasedApp
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.RebuildFileBasedApp}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertAfter: "Separator1").WithPriority(46).WithVisibleWhen(ShellExtension.FileBasedAppActive),
			],
			ItemId = "Rebuild file-based app",
			EnabledWhen = ShellExtension.FileBasedAppActive & ShellExtension.NotBuilding,
		};

		protected override bool Rebuild => true;
	}

	/// <summary>
	/// Build > Convert File-Based App to Project (also in the editor's context menu): <c>dotnet project convert</c> on the app
	/// in the active editor, which writes a project beside it and keeps the file.
	/// </summary>
	[Contribution]
	public sealed class ConvertFileBasedAppToProject : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.ConvertFileBasedApp}") {
			Placements = [
				ShellPlacements.Build.WithInsertPosition(insertAfter: "Separator1").WithPriority(47).WithVisibleWhen(ShellExtension.FileBasedAppActive),
				CommandPlacement.KnownPlacements.EditorContextMenu.WithPriority(900).WithVisibleWhen(ShellExtension.FileBasedAppActive),
			],
			ItemId = "Convert file-based app to project",
			EnabledWhen = ShellExtension.FileBasedAppActive & ShellExtension.NotBuilding,
		};

		protected override void Run(IClientContext context)
		{
			string file = ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.ActiveFileBasedAppFile();
			if (file != null)
				FileBasedAppRunner.TryConvertToProject(file);
		}
	}

	/// <summary>
	/// Run File-Based App in the editor's context menu: Ctrl+F5 for the app in the active editor, also when a solution or nothing
	/// is open.
	/// </summary>
	[Contribution]
	public class RunFileBasedApp : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.RunFileBasedApp}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu.WithPriority(898).WithVisibleWhen(ShellExtension.FileBasedAppActive)],
			ItemId = "Run file-based app",
			Icon = "Icons.16x16.RunProgramIcon",
			EnabledWhen = ShellExtension.FileBasedAppActive,
		};

		protected override void Run(IClientContext context)
		{
			string file = ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.ActiveFileBasedAppFile();
			if (file != null)
				Start(file);
		}

		protected virtual void Start(string file) => FileBasedAppRunner.TryRun(file);
	}

	/// <summary>Debug File-Based App in the editor's context menu: F5 for the app in the active editor, as <see cref="RunFileBasedApp"/>.</summary>
	[Contribution]
	public sealed class DebugFileBasedApp : RunFileBasedApp
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.DebugFileBasedApp}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu.WithPriority(899).WithVisibleWhen(ShellExtension.FileBasedAppActive)],
			ItemId = "Debug file-based app",
			EnabledWhen = ShellExtension.FileBasedAppActive & ShellExtension.NotBuilding & ShellExtension.NoDebugSession,
		};

		protected override void Start(string file) => FileBasedAppRunner.TryDebug(file);
	}

	/// <summary>
	/// Debug > File-Based App Launch Settings: opens <c>&lt;name&gt;.run.json</c>, which gives the app or script in the active editor its
	/// command line arguments and environment variables for F5 and Ctrl+F5, like a project's Debug properties.
	/// </summary>
	[Contribution]
	public sealed class EditFileBasedAppLaunchSettings : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.DebugMenu.FileBasedAppLaunchSettings}") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu.WithPriority(900).WithVisibleWhen(ShellExtension.RunnableFileActive)],
			ItemId = "File-based app launch settings",
			EnabledWhen = ShellExtension.RunnableFileActive,
		};

		protected override void Run(IClientContext context)
		{
			string file = ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.ActiveRunnableFilePath();
			if (file != null)
				FileBasedAppRunner.TryEditLaunchSettings(file);
		}
	}

	/// <summary>
	/// Debug &gt; File-Based App Launch Profile: which profile of the active app's or script's launch settings F5 and Ctrl+F5 use, the
	/// first one until the user picks another (the SDK's own default).
	/// </summary>
	[Contribution]
	public sealed class FileBasedAppLaunchProfileMenuAnchor : DynamicCommandAnchor
	{
		static CommandPlacement Menu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.DebugMenu, "FileBasedAppLaunchProfile",
			"${res:XML.MainMenu.DebugMenu.FileBasedAppLaunchProfile}", visibleWhen: ShellExtension.RunnableFileActive, order: 899);

		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("File-based app launch profiles") {
			Placements = [Menu],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			string file = ICSharpCode.SharpDevelop.Extensibility.ShellContextKey.ActiveRunnableFilePath();
			if (file == null)
				return [];
			var profiles = FileRunners.LaunchProfiles(file, FileBasedAppRunner.ReadLaunchProfiles(file));
			if (profiles.Count == 0)
				return [new DynamicMenuCommand("${res:XML.MainMenu.DebugMenu.FileBasedAppNoLaunchProfiles}", (_, _) => Task.CompletedTask) { IsEnabled = false }];
			var effective = FileBasedAppRunner.EffectiveLaunchProfile(profiles, FileBasedAppRunner.StoredLaunchProfile(file));
			return profiles.Select(profile => new DynamicMenuCommand(profile.Name.Replace("&", "&&"), (_, _) => SD.MainThread.InvokeAsync(() => {
				FileBasedAppRunner.SelectLaunchProfile(file, profile.Name);
			})) { IsChecked = profile == effective }).ToArray();
		}
	}

	/// <summary><see cref="BuildProject"/> in the project's own context menu, whose label need not name the project.</summary>
	[Contribution]
	public sealed class BuildProjectFromContextMenu : BuildProject
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.Build}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithPriority(10)],
			ItemId = "Build project",
			Icon = "Icons.16x16.BuildCurrentSelectedProject",
			EnabledWhen = base.CommandConfiguration.EnabledWhen,
		};
	}

	/// <summary><see cref="RebuildProject"/> in the project's own context menu, whose label need not name the project.</summary>
	[Contribution]
	public sealed class RebuildProjectFromContextMenu : RebuildProject
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.Rebuild}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithPriority(20)],
			ItemId = "Rebuild project",
			EnabledWhen = base.CommandConfiguration.EnabledWhen,
		};
	}

	/// <summary><see cref="CleanProject"/> in the project's own context menu, whose label need not name the project.</summary>
	[Contribution]
	public sealed class CleanProjectFromContextMenu : CleanProject
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.Clean}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertBefore: "CombineBuildGroupSeparator").WithPriority(30)],
			ItemId = "Clean project",
			EnabledWhen = base.CommandConfiguration.EnabledWhen,
		};
	}

	[Contribution]
	public class AbortBuild : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.AbortBuild}") {
			Placements = [ShellPlacements.Build.WithInsertPosition(insertBefore: "Separator3", insertAfter: "Separator2").WithPriority(90)],
			ItemId = "AbortBuild",
			EnabledWhen = ShellExtension.SolutionOpen & !ShellExtension.NotBuilding,
			Shortcut = new CommandShortcut(ModifierKey.None, "Pause"),
		};

		protected override void Run(IClientContext context)
		{
			SD.BuildService.CancelBuild();
		}
		
	}
	
	[Contribution]
	public sealed class SetConfigurationMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Solution configurations") {
			Placements = [ShellPlacements.BuildSetConfiguration],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			ISolution solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return [];
			return solution.ConfigurationNames.Select(name => new DynamicMenuCommand(name.Replace("&", "&&"), (_, _) => SD.MainThread.InvokeAsync(() => {
				solution.ActiveConfiguration = new ConfigurationAndPlatform(name, solution.ActiveConfiguration.Platform);
			})) { IsChecked = name == solution.ActiveConfiguration.Configuration }).ToArray();
		}
	}

	[Contribution]
	public sealed class SetPlatformMenuAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Solution platforms") {
			Placements = [ShellPlacements.BuildSetPlatform],
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			ISolution solution = SD.ProjectService.CurrentSolution;
			if (solution == null)
				return [];
			return solution.PlatformNames.Select(name => new DynamicMenuCommand(name.Replace("&", "&&"), (_, _) => SD.MainThread.InvokeAsync(() => {
				solution.ActiveConfiguration = new ConfigurationAndPlatform(solution.ActiveConfiguration.Configuration, name);
			})) { IsChecked = name == solution.ActiveConfiguration.Platform }).ToArray();
		}
	}

	[Contribution]
	public class EditConfigurationsCommand : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.BuildMenu.EditConfigurationsPlatforms}") {
			Placements = [ShellPlacements.Build.WithInsertPosition(insertAfter: "SetPlatform").WithPriority(130)],
			ItemId = "EditConfigurations",
			EnabledWhen = ShellExtension.SolutionOpen,
		};

		protected override void Run(IClientContext context)
		{
			if (SD.ProjectService.CurrentSolution != null)
				SD.UIService.ShowSolutionConfigurationEditorDialog(SD.ProjectService.CurrentSolution);
		}
	}
}
