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
				"The IDE's own menu and toolbar commands"),
			RequiresInProcessHosting = true,
		};

		/// <summary>A text editor is active.</summary>
		internal static ActivationConstraint EditorActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.TextEditorActive, "^true$");

		/// <summary>Any document is active.</summary>
		internal static ActivationConstraint DocumentActive { get; } = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveViewType, ".");

		internal static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);
	}
}
