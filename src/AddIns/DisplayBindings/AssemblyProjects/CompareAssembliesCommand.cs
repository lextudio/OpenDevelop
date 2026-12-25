#nullable enable
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.ILSpy;
using ICSharpCode.ILSpy.ViewModels;
using ICSharpCode.ILSpyAddIn;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>ILSpy's "Compare...": it takes the two assemblies that are selected in the tree.</summary>
	[Contribution]
	public sealed class CompareSelectedAssembliesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.CompareSelected}") {
			Placements = [OpenAssemblyNode.MenuOfSeveral],
			// ShellContextKey.OwnerActions: "compare" for exactly two.
			VisibleWhen = ActivationConstraint.ClientContext("OpenDevelop.OwnerActions", "(^|;)compare(;|$)"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var assemblies = OpenAssemblyNode.GetSelectedFolders(context)
				.Select(folder => OpenAssemblies.Items.FirstOrDefault(entry => FileUtility.IsEqualFileName(entry.Assembly.Folder, folder))?.Assembly.AssemblyFile).OfType<string>().ToArray();
			if (assemblies.Length != 2)
				return;
			// A symbol file is open as an assembly is.
			if (assemblies.FirstOrDefault(file => !OpenAssemblies.IsAssembly(file)) is { } other)
				await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", other)), PromptOptions.ErrorConfirm, cancellationToken);
			else
				await CompareAssembliesCommand.CompareAsync(assemblies[0], assemblies[1]);
		}
	}

	/// <summary>The same for one open assembly: asks for the other.</summary>
	[Contribution]
	public sealed class CompareAssembliesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.Compare}") {
			Placements = [OpenAssemblyNode.Menu],
			InsertAfter = "OpenDevelop.AssemblyProjects.SaveProjectCommand",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await OpenAssemblyNode.GetSelectedAsync(context, cancellationToken) is not { Assembly: var assembly })
				return;
			var options = new FileDialogOptions {
				InitialDirectory = Path.GetDirectoryName(assembly.AssemblyFile),
				Filters = new DialogFilters(new DialogFilter(StringParser.Parse("${res:AssemblyProjects.Assemblies}"), ".dll", ".exe", ".winmd")),
			};
			if (await Extensibility.Shell().ShowOpenFileDialogAsync(options, cancellationToken) is not { } other)
				return;
			if (OpenAssemblies.IsAssembly(other))
				await CompareAsync(assembly.AssemblyFile, other);
			else
				await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", other)), PromptOptions.ErrorConfirm, cancellationToken);
		}

		internal static async Task CompareAsync(string left, string right)
		{
			await await SD.MainThread.InvokeAsync(async () => {
				IlSpyWorkspaceHost.EnsureInitialized();
				var model = IlSpyWorkspaceHost.AssemblyTreeModel;
				// Auto-loaded: ILSpy's saved list of assemblies stays as the user left it.
				var leftAssembly = model.AssemblyList.OpenAssembly(left, isAutoLoaded: true);
				var rightAssembly = model.AssemblyList.OpenAssembly(right, isAutoLoaded: true);
				await leftAssembly.GetLoadResultAsync();
				await rightAssembly.GetLoadResultAsync();
				CompareViewModel.Show(App.ExportProvider.GetExportedValue<TabPageModel>(), leftAssembly, rightAssembly, model);
			});
		}
	}
}
