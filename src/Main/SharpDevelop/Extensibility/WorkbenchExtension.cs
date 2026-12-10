using System;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SharpDevelop.Extensibility
{
	/// <summary>
	/// The IDE's own commands that live in the workbench's assembly, beside those of <see cref="ShellExtension"/>: the
	/// build generates AddIns/OpenDevelop.Commands.addin from this assembly's [Contribution] classes.
	/// </summary>
	[Contribution]
	public sealed class WorkbenchExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.Workbench", new Version(1, 0), "LeXtudio", "OpenDevelop workbench commands",
				"The pads, options pages and commands of the IDE's workbench"),
			RequiresInProcessHosting = true,
		};
	}
}
