#nullable enable
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

using ICSharpCode.Core.Presentation;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.Views;
using ICSharpCode.ILSpyX;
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
			await DecompiledEntity.UseAssemblyAsync(file, (assembly, _) => Execute(assembly)).ConfigureAwait(false);
		}

		private protected void Execute(LoadedAssembly assembly)
		{
			var model = IlSpyWorkspaceHost.AssemblyTreeModel;
			if (model.FindAssemblyNode(assembly) is not { } node)
				return;
			var entry = App.ExportProvider.GetExports<IContextMenuEntry, IContextMenuEntryMetadata>().Select(export => export.Value).Single(entry => entry.GetType().Name == Entry);
			var selection = TextViewContext.Create(model, [node]);
			// Not for a .pdb or .wasm file, which is open as a project too.
			if (entry.IsVisible(selection) && entry.IsEnabled(selection))
				entry.Execute(selection);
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

	/// <summary>Writes all files of a program that was published as a single file into a folder. Its nodes have ILSpy's entry for one of them.</summary>
	[Contribution]
	public sealed class ExtractAllCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ILSpy.ExtractAllPackageEntries}") {
			Placements = [ScopeSearch.AssemblyMenu],
			// The path of an open assembly is its folder in the cache, that of another file the file itself.
			VisibleWhen = !ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionPath, @"[\\/]OpenDevelop[\\/]Decompiled[\\/]|\.([pP][dD][bB]|[wW][aA][sS][mM]|[dD][lL][lL])$"),
		};
		private protected override string Entry => "ExtractAllPackageEntriesContextMenuEntry";

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await GetFileAsync(context, cancellationToken).ConfigureAwait(false) is { } file)
				await DecompiledEntity.UseBundleAsync(file, Execute).ConfigureAwait(false);
		}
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

	/// <summary>As ILSpy's entry, with its dialog: here the assembly's files are decompiled again, with the references of that framework.</summary>
	[Contribution]
	public sealed class SetTargetFrameworkCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.SetTargetFramework}");
		private protected override string Entry => "SetTargetFrameworkContextMenuEntry";

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await GetFileAsync(context, cancellationToken).ConfigureAwait(false) is not { } file || !OpenAssemblies.IsAssembly(file))
				return;
			string? before = TargetFrameworks.Selected(file);
			string current = before ?? await Task.Run(() => TargetFrameworks.Detect(file), cancellationToken).ConfigureAwait(false);
			string? result = await SD.MainThread.InvokeAsync(() => {
				var dialog = new SetTargetFrameworkDialog(current) { Owner = DialogOwner.ActiveOr(Application.Current.MainWindow) };
				return dialog.ShowDialog() == true ? dialog.Result : null;
			}).ConfigureAwait(false);
			if (result == null)
				return;
			string? framework = result.Length == 0 ? null : result;
			if (framework != before && (before != null || framework != current))
				await TargetFrameworks.SelectAndReopenAsync(file, framework).ConfigureAwait(false);
		}
	}

	/// <summary>Always in the menu, which cannot ask whether a framework was set; without one it does nothing.</summary>
	[Contribution]
	public sealed class ResetTargetFrameworkCommand : AssemblyNodeCommand
	{
		public override CommandConfiguration CommandConfiguration => InMenu("${res:ILSpy.ResetTargetFramework}");
		private protected override string Entry => "ResetTargetFrameworkContextMenuEntry";

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await GetFileAsync(context, cancellationToken).ConfigureAwait(false) is { } file && TargetFrameworks.Selected(file) != null)
				await TargetFrameworks.SelectAndReopenAsync(file, null).ConfigureAwait(false);
		}
	}
}
