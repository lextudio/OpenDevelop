using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Debugging;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.HotReload;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>A menu's owner that knows which actions its state allows, for <see cref="ShellContextKey.OwnerActions"/>.</summary>
	interface IMenuOwnerActions
	{
		IEnumerable<string> AvailableActions { get; }
	}

	/// <summary>
	/// Client context keys of the IDE's own commands, beside the public ones of <see cref="ClientContextKey"/>:
	/// state that only the IDE's menus depend on. A key with several values lists them separated by ";".
	/// </summary>
	static class ShellContextKey
	{
		/// <summary>What the active document is: <c>dirty</c>, <c>untitled</c>, <c>viewonly</c>, <c>decompiled</c>; <c>clean</c> when none applies. Empty without a document.</summary>
		public static ClientContextKey ActiveDocumentState => new("OpenDevelop.ActiveDocumentState");

		/// <summary>Whether any open document has unsaved changes: <c>true</c> or <c>false</c>.</summary>
		public static ClientContextKey AnyDocumentDirty => new("OpenDevelop.AnyDocumentDirty");

		/// <summary>The names of the states set on the menu's owner (<see cref="IOwnerState"/>); empty for any other owner.</summary>
		public static ClientContextKey OwnerState => new("OpenDevelop.OwnerState");

		/// <summary>Whether the menu's owner can be changed: the solution for a solution folder, else the owner's or the current project.</summary>
		public static ClientContextKey OwnerIsWriteable => new("OpenDevelop.OwnerIsWriteable");

		/// <summary>The features the current debugger supports (<see cref="DebuggerFeatures"/>).</summary>
		public static ClientContextKey DebuggerSupports => new("OpenDevelop.DebuggerSupports");

		/// <summary>Whether the owning or startup project supports Hot Reload.</summary>
		public static ClientContextKey HotReloadSupported => new("OpenDevelop.HotReloadSupported");

		/// <summary>Whether the IDE can look for a new version of itself.</summary>
		public static ClientContextKey UpdatesAvailable => new("OpenDevelop.UpdatesAvailable");

		/// <summary>Whether a Hot Reload session can take changes.</summary>
		public static ClientContextKey HotReloadSessionActive => new("OpenDevelop.HotReloadSessionActive");

		/// <summary>Whether a debug session outside <see cref="IDebuggerService"/> runs (<see cref="ExternalDebugSessions"/>).</summary>
		public static ClientContextKey ExternalDebugSession => new("OpenDevelop.ExternalDebugSession");

		/// <summary>Whether that session is paused and the Continue and Step commands go to it (<see cref="ExternalDebugSessions.HandlesExecutionCommands"/>).</summary>
		public static ClientContextKey ExternalDebugSessionPaused => new("OpenDevelop.ExternalDebugSessionPaused");

		/// <summary>Whether a folder is open instead of a solution (<see cref="FolderWorkspace"/>).</summary>
		public static ClientContextKey FolderWorkspaceOpen => new("OpenDevelop.FolderWorkspaceOpen");

		/// <summary>Where the navigation history leads: <c>back</c>, <c>forward</c>.</summary>
		public static ClientContextKey Navigation => new("OpenDevelop.Navigation");

		/// <summary>"true" when the active document is a C# file-based app (doc/technotes/file-based-apps.md).</summary>
		public static ClientContextKey ActiveFileBasedApp => new("OpenDevelop.ActiveFileBasedApp");

		/// <summary>"true" when the active document runs by itself: a C# file-based app, or a file an extension's FileRunner takes.</summary>
		public static ClientContextKey ActiveRunnableFile => new("OpenDevelop.ActiveRunnableFile");

		/// <summary>Whether the workspace is trusted to build.</summary>
		public static ClientContextKey CanBuildWorkspace => new("OpenDevelop.CanBuildWorkspace");

		/// <summary>The help link of the task selected in the list that owns the menu (the Error List's); empty without one.</summary>
		public static ClientContextKey TaskHelpLink => new("OpenDevelop.TaskHelpLink");

		/// <summary>What can be done with the menu's owner now (<see cref="IMenuOwnerActions"/>); empty for any other owner.</summary>
		public static ClientContextKey OwnerActions => new("OpenDevelop.OwnerActions");

		/// <summary>Whether the project is a portable class library.</summary>
		public static ClientContextKey IsPortableLibrary => new("OpenDevelop.IsPortableLibrary");

		/// <summary>Whether the project uses no SDK and imports nothing (<see cref="StandaloneProjectFile"/>), such as a translation project.</summary>
		public static ClientContextKey IsStandaloneProject => new("OpenDevelop.IsStandaloneProject");

		/// <summary>Whether the build that runs is one a designer started for its page.</summary>
		public static ClientContextKey IsDesignerBuilding => new("OpenDevelop.IsDesignerBuilding");

		/// <summary>Whether something knows the indentation of the active editor's language (<see cref="Editor.Commands.DocumentFormatter.CanIndentLines"/>).</summary>
		public static ClientContextKey CanIndentLines => new("OpenDevelop.CanIndentLines");

		/// <summary>Whether the IDE runs on Windows.</summary>
		public static ClientContextKey IsWindows => new("OpenDevelop.IsWindows");

		/// <summary>Whether the IDE runs inside a page of a web browser.</summary>
		public static ClientContextKey IsBrowser => new("OpenDevelop.IsBrowser");

		/// <summary>A constraint on one of these keys having <paramref name="value"/> among its values.</summary>
		public static ActivationConstraint Has(ClientContextKey key, string value) => ActivationConstraint.ClientContext(key, "(^|;)" + value + "(;|$)");

		/// <summary>The key's value for a menu of <paramref name="owner"/>, or null when it is not one of these.</summary>
		public static string GetValue(string key, object owner)
		{
			if (key == ActiveDocumentState.Name)
				return DocumentState(SD.Workbench?.ActiveWorkbenchWindow);
			if (key == AnyDocumentDirty.Name)
				return Flag(SD.Workbench?.ViewContentCollection is { } views && (views.Any(v => v.IsDirty) || PendingEdits.HasTypedText(views)));
			if (key == OwnerState.Name)
				return owner is IOwnerState { InternalState: { } state } ? StateNames(state) : string.Empty;
			if (key == OwnerIsWriteable.Name) {
				if (owner is ISolutionFolderNode)
					return Flag(SD.ProjectService.CurrentSolution is { IsReadOnly: false });
				return Flag((owner as IProject ?? SD.ProjectService.CurrentProject) is { IsReadOnly: false });
			}
			if (key == DebuggerSupports.Name)
				return string.Join(";", Enum.GetValues<DebuggerFeatures>().Where(SD.Debugger.Supports));
			if (key == HotReloadSupported.Name)
				return Flag(HotReloadService.IsSupported(owner as IProject ?? SD.ProjectService.CurrentSolution?.StartupProject));
			if (key == UpdatesAvailable.Name)
				return Flag(Updates.UpdateService.IsAvailable);
			if (key == HotReloadSessionActive.Name)
				return Flag(HotReloadWorkflow.DecideApplyAction(HotReloadService.CurrentSession) != HotReloadApplyAction.None);
			if (key == ExternalDebugSession.Name)
				return Flag(ExternalDebugSessions.Current != null);
			if (key == ExternalDebugSessionPaused.Name)
				return Flag(ExternalDebugSessions.Current is { IsPaused: true } session
					&& ExternalDebugSessions.HandlesExecutionCommands(session, SD.Debugger.IsDebugging));
			if (key == FolderWorkspaceOpen.Name)
				return Flag(FolderWorkspace.Root != null);
			if (key == ActiveFileBasedApp.Name)
				return Flag(ActiveFileBasedAppFile() != null);
			if (key == ActiveRunnableFile.Name)
				return Flag(ActiveRunnableFilePath() != null);
			if (key == Navigation.Name)
				return (NavigationService.CanNavigateBack ? "back;" : "") + (NavigationService.CanNavigateForwards ? "forward" : "");
			if (key == CanBuildWorkspace.Name)
				return Flag(WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild));
			if (key == TaskHelpLink.Name)
				return ((owner as System.Windows.Controls.ListView)?.SelectedItem as SDTask)?.HelpLink ?? string.Empty;
			if (key == OwnerActions.Name)
				return string.Join(";", (owner as IMenuOwnerActions)?.AvailableActions ?? []);
			if (key == IsPortableLibrary.Name)
				return Flag((owner as IProject ?? SD.ProjectService.CurrentProject)?.HasProjectType(ProjectTypeGuids.PortableLibrary) == true);
			if (key == IsStandaloneProject.Name)
				return Flag(ExtensionClientContextConditionEvaluator.ProjectOf(owner)?.FileName is { } projectFile && StandaloneProjectFile.Is(projectFile));
			if (key == IsDesignerBuilding.Name)
				return Flag(Project.StartAfterDesignerBuild.Instance.IsBuilding);
			if (key == CanIndentLines.Name)
				return Flag(Editor.Commands.DocumentFormatter.CanIndentLines(SD.GetActiveViewContentService<Editor.ITextEditor>()));
			if (key == IsWindows.Name)
				return Flag(OperatingSystem.IsWindows());
			if (key == IsBrowser.Name)
				return Flag(OperatingSystem.IsBrowser());
			return null;
		}

		/// <summary>The file of the active document when it is a C# file-based app, else null.</summary>
		internal static string ActiveFileBasedAppFile()
		{
			string file = SD.Workbench?.ActiveViewContent?.PrimaryFileName?.ToString();
			return file != null && File.Exists(file) && FileBasedApps.IsEntryPoint(file) ? file : null;
		}

		/// <summary>The file of the active document when it runs by itself (<see cref="FileRunners"/>), else null.</summary>
		internal static string ActiveRunnableFilePath()
		{
			string file = SD.Workbench?.ActiveViewContent?.PrimaryFileName?.ToString();
			return file != null && FileRunners.CanRun(file, FileRunners.All()) ? file : null;
		}

		static string DocumentState(IWorkbenchWindow window)
		{
			if (window == null)
				return string.Empty;
			var states = new List<string>();
			if (window.ViewContents.Any(v => v.IsDirty) || PendingEdits.HasTypedText(window.ViewContents))
				states.Add("dirty");
			if (window.ActiveViewContent?.PrimaryFile is { IsUntitled: true })
				states.Add("untitled");
			if (window.ActiveViewContent is { IsViewOnly: true })
				states.Add("viewonly");
			if (ICSharpCode.SharpDevelop.Gui.DecompiledDocument.Find(window.ActiveViewContent?.PrimaryFileName) != null)
				states.Add("decompiled");
			return states.Count == 0 ? "clean" : string.Join(";", states);
		}

		/// <summary>The names of every value of the enumeration that shares a bit with <paramref name="state"/>.</summary>
		internal static string StateNames(Enum state)
		{
			ulong value = Convert.ToUInt64(state);
			return string.Join(";", Enum.GetNames(state.GetType()).Where(n => (Convert.ToUInt64(Enum.Parse(state.GetType(), n)) & value) != 0));
		}

		static string Flag(bool value) => value ? "true" : "false";
	}
}
