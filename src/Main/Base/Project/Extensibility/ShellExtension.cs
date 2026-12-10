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

		/// <summary>Any document is active.</summary>
		internal static ActivationConstraint DocumentActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, ".");

		internal static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>A project is the menu's owner, or the current one.</summary>
		internal static ActivationConstraint ProjectActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, ".");

		internal static ActivationConstraint OwnerIsWriteable { get; } = ActivationConstraint.ClientContext(ShellContextKey.OwnerIsWriteable, "^true$");

		/// <summary>The active document can be saved and has something to save.</summary>
		internal static ActivationConstraint DocumentNeedsSaving { get; } =
			(ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "dirty") | ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "untitled"))
			& !ShellContextKey.Has(ShellContextKey.ActiveDocumentState, "viewonly");

		/// <summary>No build is running: only one runs at a time, and the designer starts them too.</summary>
		internal static ActivationConstraint NotBuilding { get; } = !ActivationConstraint.ClientContext(ClientContextKey.Solution.IsBuilding, "^true$");

		/// <summary>The debugger has <paramref name="feature"/>.</summary>
		internal static ActivationConstraint DebuggerSupports(string feature) => ShellContextKey.Has(ShellContextKey.DebuggerSupports, feature);

		/// <summary>The toolbar's start buttons make way for Continue and Break while a debugger that has them runs.</summary>
		internal static ActivationConstraint StartButtonsVisible => !IsDebugging | !DebuggerSupports("ExecutionControl");

		internal static ActivationConstraint IsDebugging { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$");

		internal static ActivationConstraint IsProcessRunning { get; } = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^true$");
	}
}
