using System;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The IDE's own commands, contributed through OpenDevelop.Extensibility as an add-in's are: the build generates
	/// AddIns/ICSharpCode.SharpDevelop.Commands.addin from this assembly's [Contribution] classes.
	/// The items one manifest adds to a menu keep their own order there, so an item's <c>Order</c> is its place in the whole
	/// menu even when it also names an insert position.
	/// </summary>
	[Contribution]
	public sealed class ShellExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.Shell", new Version(1, 0), "LeXtudio", "OpenDevelop commands",
				"The IDE's own commands, options pages and file icons"),
			RequiresInProcessHosting = true,
		};

		/// <summary>A text editor is active.</summary>
		internal static ActivationConstraint EditorActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.TextEditorActive, "^true$");

		/// <summary>The active document is no decompiled code, which is only there to read. The commands that change its text are disabled there,
		/// and <see cref="MainThreadCommand.ChangesText"/> refuses what reaches them in another way.</summary>
		internal static ActivationConstraint NotDecompiled { get; } = !ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "decompiled");

		/// <summary>A text editor is active, and its text can be changed.</summary>
		internal static ActivationConstraint EditorWriteable { get; } = EditorActive & NotDecompiled;

		/// <summary>Any document is active.</summary>
		internal static ActivationConstraint DocumentActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, ".");

		internal static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>There is something to run: a solution, or a folder workspace (Node scripts and launch configurations, or C# file-based apps).</summary>
		internal static ActivationConstraint CanRunWorkspace { get; } = SolutionOpen | ActivationConstraint.ClientContext(ShellContextKey.FolderWorkspaceOpen, "^true$");

		/// <summary>The active document is a C# file-based app.</summary>
		internal static ActivationConstraint FileBasedAppActive { get; } = ActivationConstraint.ClientContext(ShellContextKey.ActiveFileBasedApp, "^true$");

		/// <summary>The active document runs by itself: a C# file-based app, or a file an extension's FileRunner takes.</summary>
		internal static ActivationConstraint RunnableFileActive { get; } = ActivationConstraint.ClientContext(ShellContextKey.ActiveRunnableFile, "^true$");

		/// <summary>A project is the menu's owner, or the current one.</summary>
		internal static ActivationConstraint ProjectActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, ".");

		/// <summary>The project can have packages, references and a program to run: all but one that uses no SDK and imports nothing, such as a translation project.</summary>
		public static ActivationConstraint ProjectHasProgram { get; } = !ActivationConstraint.ClientContext(ShellContextKey.IsStandaloneProject, "^true$");

		internal static ActivationConstraint OwnerIsWriteable { get; } = ActivationConstraint.ClientContext(ShellContextKey.OwnerIsWriteable, "^true$");

		/// <summary>The active document can be saved and has something to save.</summary>
		internal static ActivationConstraint DocumentNeedsSaving { get; } =
			(ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "dirty") | ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "untitled"))
			& !ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "viewonly");

		/// <summary>No build is running: only one runs at a time, and the designer starts them too.</summary>
		internal static ActivationConstraint NotBuilding { get; } = !ActivationConstraint.ClientContext(ClientContextKey.Solution.IsBuilding, "^true$");

		/// <summary>The program can be started or built: at once, or when the build that a designer started for its page has ended.</summary>
		internal static ActivationConstraint CanStart { get; } = NotBuilding | ActivationConstraint.ClientContext(ShellContextKey.IsDesignerBuilding, "^true$");

		/// <summary>The debugger has <paramref name="feature"/>.</summary>
		internal static ActivationConstraint DebuggerSupports(string feature) => ShellContextKey.Has(ShellContextKey.DebuggerSupports, feature);

		/// <summary>The toolbar's start buttons make way for Continue and Break while a debugger that has them runs.</summary>
		internal static ActivationConstraint StartButtonsVisible => NoDebugSession | !DebuggerSupports("ExecutionControl");

		internal static ActivationConstraint IsDebugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$");

		/// <summary>A debug session outside the managed debugger runs: a Node program, or a page in a browser.</summary>
		internal static ActivationConstraint ExternalSession { get; } = ActivationConstraint.ClientContext(ShellContextKey.ExternalDebugSession, "^true$");

		/// <summary>Neither the managed debugger nor an external session runs.</summary>
		internal static ActivationConstraint NoDebugSession { get; } = !IsDebugging & !ExternalSession;

		/// <summary>The managed debugger or an external session is stopped, so Continue and the Step commands have something to act on.</summary>
		internal static ActivationConstraint DebuggeePaused => IsDebugging & !IsProcessRunning
			| ActivationConstraint.ClientContext(ShellContextKey.ExternalDebugSessionPaused, "^true$");

		internal static ActivationConstraint IsProcessRunning { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^true$");
	}
}
