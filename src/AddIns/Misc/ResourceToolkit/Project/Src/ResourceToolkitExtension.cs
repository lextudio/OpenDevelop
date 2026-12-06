using System;
using Hornung.ResourceToolkit.CodeCompletion;
using Hornung.ResourceToolkit.Commands;
using Hornung.ResourceToolkit.ToolTips;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace Hornung.ResourceToolkit
{
	/// <summary>
	/// The Resource Toolkit, written against OpenDevelop.Extensibility: resource key completion and tooltips in the text
	/// editor, and commands that find missing and unused resource keys. It runs in the IDE's process. Its resolvers,
	/// resource file readers and search locations are its own and listed in code; no other extension adds to them.
	/// </summary>
	[Contribution]
	public sealed class ResourceToolkitExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("Hornung.ResourceToolkit", new Version(1, 0), "Christian Hornung", "Hornung.ResourceToolkit",
				"Provides tooltips and code completion for resource entries to simplify working with localizable resources using the standard .NET framework classes or ICSharpCode.Core."),
			RequiresInProcessHosting = true,
		};

		static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>Tools &gt; Resource Toolkit, where the IDE lists its tools.</summary>
		static CommandPlacement ToolsMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.ToolsMenu, "ResourceToolkit",
			"${res:Hornung.ResourceToolkit.ToolsMenuLabel}", insertBefore: "WorkspaceTrust", insertAfter: "ToolList");

		/// <summary>Tools &gt; Resource Toolkit &gt; Find Missing Resource Keys.</summary>
		static CommandPlacement FindMissingMenu { get; } = CommandPlacement.Submenu(ToolsMenu, "FindMissingResourceKeys",
			"${res:Hornung.ResourceToolkit.FindMissingResourceKeys}", order: 10);

		[Contribution]
		public static HostContribution CSharpCompletion { get; } = HostContribution.CodeCompletionBinding(typeof(CSharpResourceCodeCompletionBinding), ".cs");
		[Contribution]
		public static HostContribution VBNetCompletion { get; } = HostContribution.CodeCompletionBinding(typeof(VBNetResourceCodeCompletionBinding), ".vb");
		[Contribution]
		public static HostContribution CoreCompletion { get; } = HostContribution.CodeCompletionBindingForAllFiles(typeof(ICSharpCodeCoreResourceCodeCompletionBinding));
		[Contribution]
		public static HostContribution ToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(ResourceToolTipProvider), insertAfter: "DefaultDebuggerToolTips");

		[Contribution]
		public static HostContribution EditorMenu { get; } = HostContribution.MenuItemBuilder(typeof(TextEditorContextMenuBuilder),
			CommandPlacement.KnownPlacements.TextEditorContextMenu);

		[Contribution]
		public static HostContribution FindMissingInSolution { get; } = HostContribution.MenuCommand(typeof(FindMissingResourceKeysWholeSolutionCommand),
			"${res:Dialog.NewProject.SearchReplace.LookIn.WholeSolution}", FindMissingMenu, order: 10, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution FindMissingInProject { get; } = HostContribution.MenuCommand(typeof(FindMissingResourceKeysCurrentProjectCommand),
			"${res:Dialog.NewProject.SearchReplace.LookIn.WholeProject}", FindMissingMenu, order: 20);
		[Contribution]
		public static HostContribution FindMissingInOpenFiles { get; } = HostContribution.MenuCommand(typeof(FindMissingResourceKeysOpenFilesCommand),
			"${res:Dialog.NewProject.SearchReplace.LookIn.AllOpenDocuments}", FindMissingMenu, order: 30);
		[Contribution]
		public static HostContribution FindMissingInFile { get; } = HostContribution.MenuCommand(typeof(FindMissingResourceKeysCurrentFileCommand),
			"${res:Dialog.NewProject.SearchReplace.LookIn.CurrentDocument}", FindMissingMenu, order: 40);
		[Contribution]
		public static HostContribution FindUnused { get; } = HostContribution.MenuCommand(typeof(FindUnusedResourceKeysCommand),
			"${res:Hornung.ResourceToolkit.FindUnusedResourceKeys}", ToolsMenu, order: 20, enabledWhen: SolutionOpen);
	}
}
