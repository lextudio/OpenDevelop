#nullable enable
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.TreeNodes;
using ICSharpCode.ILSpyX;
using ICSharpCode.ILSpyX.TreeView;
using ICSharpCode.SharpDevelop.Project;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>ILSpy's "Scope search to this assembly / namespace" for a decompiled file and for the nodes of an open assembly in the Projects pad.</summary>
	static class ScopeSearch
	{
		internal static readonly CommandPlacement AssemblyMenu = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyProjectNode");
		internal static readonly CommandPlacement FolderMenu = CommandPlacement.AtPath("/SharpDevelop/Pads/ProjectBrowser/ContextMenu/ReadOnlyFolderNode");
		// The IDE's own key (ShellContextKey.ActiveDocumentState): it knows which files are decompiled.
		internal static ActivationConstraint InDecompiledFile => ActivationConstraint.ClientContext("OpenDevelop.ActiveDocumentState", "(^|;)decompiled(;|$)");

		/// <summary>The project whose folder, or one below it, this is.</summary>
		internal static ReadOnlyProject? ProjectOf(string? folder)
			=> ReadOnlyProjects.Items.FirstOrDefault(project => project.Folder == folder || project.Contains(folder));

		internal static void ToAssembly(LoadedAssembly assembly)
			=> Run(new ScopeSearchToAssembly(IlSpyWorkspaceHost.SearchPane), IlSpyWorkspaceHost.AssemblyTreeModel.FindAssemblyNode(assembly));

		/// <summary>Nothing happens for the namespace without a name: the search has no word for it.</summary>
		internal static void ToNamespace(string name)
		{
			if (name.Length > 0)
				Run(new ScopeSearchToNamespace(IlSpyWorkspaceHost.SearchPane), new NamespaceTreeNode(name));
		}

		static void Run(IContextMenuEntry entry, SharpTreeNode? node)
		{
			if (node == null)
				return;
			var context = TextViewContext.Create(IlSpyWorkspaceHost.AssemblyTreeModel, [node]);
			if (!entry.IsEnabled(context))
				return;
			entry.Execute(context);
			IlSpyWorkspaceHost.ActivatePane("Search");
		}
	}

	[Contribution]
	public sealed class SearchInAssemblyOfSymbolCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.SearchInAssembly}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ScopeSearch.InDecompiledFile,
			InsertAfter = typeof(AnalyzeSymbolCommand).FullName,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DecompiledEntity.UseAtCaretAsync((assembly, _) => ScopeSearch.ToAssembly(assembly), cancellationToken);
	}

	[Contribution]
	public sealed class SearchInNamespaceOfSymbolCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.SearchInNamespace}") {
			Placements = [CommandPlacement.KnownPlacements.EditorContextMenu],
			VisibleWhen = ScopeSearch.InDecompiledFile,
			InsertAfter = typeof(SearchInAssemblyOfSymbolCommand).FullName,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> DecompiledEntity.UseAtCaretAsync((_, entity) => ScopeSearch.ToNamespace(entity.Namespace), cancellationToken);
	}

	[Contribution]
	public sealed class SearchInAssemblyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.SearchInAssembly}") {
			Placements = [ScopeSearch.AssemblyMenu],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (ScopeSearch.ProjectOf(await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false))?.DecompiledFrom?.AssemblyFile is { } file)
				await DecompiledEntity.UseAssemblyAsync(file, (assembly, _) => ScopeSearch.ToAssembly(assembly)).ConfigureAwait(false);
		}
	}

	[Contribution]
	public sealed class SearchInNamespaceCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.SearchInNamespace}") {
			Placements = [ScopeSearch.FolderMenu],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? folder = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
			// The folders of an open assembly are its namespaces.
			if (ScopeSearch.ProjectOf(folder) is { DecompiledFrom.AssemblyFile: { } file } project)
				await DecompiledEntity.UseAssemblyAsync(file, (_, _) => ScopeSearch.ToNamespace(Path.GetRelativePath(project.Folder, folder!).Replace(Path.DirectorySeparatorChar, '.'))).ConfigureAwait(false);
		}
	}
}
