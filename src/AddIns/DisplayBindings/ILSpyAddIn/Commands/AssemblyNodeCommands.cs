#nullable enable
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.ILSpy;
using ICSharpCode.SharpDevelop;

using OpenDevelop.AssemblyProjects;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ILSpyAddIn.Commands
{
	/// <summary>An entry of ILSpy's menu for an assembly, in the menu of an open assembly in the Projects pad.</summary>
	public abstract class AssemblyNodeCommand : Command
	{
		private protected static CommandConfiguration InMenu(string text) => new(text) { Placements = [ScopeSearch.AssemblyMenu] };

		private protected static async Task<string?> GetFileAsync(IClientContext context, CancellationToken cancellationToken)
			=> ScopeSearch.ProjectOf(await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false))?.DecompiledFrom?.AssemblyFile;

		/// <summary>The class of ILSpy's entry.</summary>
		private protected abstract string Entry { get; }

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await GetFileAsync(context, cancellationToken).ConfigureAwait(false) is not { } file)
				return;
			await DecompiledEntity.UseAssemblyAsync(file, (assembly, _) => {
				var model = IlSpyWorkspaceHost.AssemblyTreeModel;
				if (model.FindAssemblyNode(assembly) is not { } node)
					return;
				var entry = App.ExportProvider.GetExports<IContextMenuEntry, IContextMenuEntryMetadata>().Select(export => export.Value).Single(entry => entry.GetType().Name == Entry);
				var selection = TextViewContext.Create(model, [node]);
				// Not for a .pdb or .wasm file, which is open as a project too.
				if (entry.IsVisible(selection) && entry.IsEnabled(selection))
					entry.Execute(selection);
			}).ConfigureAwait(false);
		}
	}

	[Contribution]
	public sealed class LoadDependenciesCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.LoadDependencies}");
		private protected override string Entry => "LoadDependencies";
	}

	[Contribution]
	public sealed class CreateDiagramCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.CreateDiagram}");
		private protected override string Entry => "CreateDiagramContextMenuEntry";
	}

	[Contribution]
	public sealed class GeneratePdbCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.GeneratePdb}");
		private protected override string Entry => "GeneratePdbContextMenuEntry";
	}

	[Contribution]
	public sealed class OpenContainingFolderCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:OpenFileTabEventHandler.FileContainingFolderInExplorer}");
		private protected override string Entry => "OpenContainingFolder";
	}

	[Contribution]
	public sealed class OpenCommandLineCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ProjectBrowser.ContextMenu.OpenInTerminal}");
		private protected override string Entry => "OpenCmdHere";
	}

	/// <summary>As ILSpy's entry, which shows its own tree again afterwards: here the assembly's files are decompiled again, with the names from the PDB.</summary>
	[Contribution]
	public sealed class SelectPdbCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.SelectPdb}");
		private protected override string Entry => "SelectPdbContextMenuEntry";

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await GetFileAsync(context, cancellationToken).ConfigureAwait(false) is not { } file || !OpenAssemblies.IsAssembly(file))
				return;
			if (await Extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions {
				InitialDirectory = Path.GetDirectoryName(file),
				InitialFileName = Path.GetFileNameWithoutExtension(file) + ".pdb",
				Filters = new DialogFilters(new DialogFilter("Portable PDB", ".pdb"), new DialogFilter("*.*", "*")),
			}, cancellationToken) is { } pdb)
				await SelectAsync(file, pdb).ConfigureAwait(false);
		}

		internal static async Task SelectAsync(string file, string pdb)
		{
			await SD.MainThread.InvokeAsync(() => {
				IlSpyWorkspaceHost.EnsureInitialized();
				return IlSpyWorkspaceHost.AssemblyTreeModel.AssemblyList.OpenAssembly(file, isAutoLoaded: true).LoadDebugInfo(pdb);
			}).Unwrap().ConfigureAwait(false);
			await OpenAssemblies.SelectPdbAsync(file, pdb).ConfigureAwait(false);
		}
	}
}
