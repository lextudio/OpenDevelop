#nullable enable
using System.IO;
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
	/// <summary>ILSpy's "Compare..." for an open assembly. ILSpy takes the two that are selected in its tree; the Projects pad selects one, so this asks for the other.</summary>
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
				IlSpyWorkspaceHost.EnsureInitialized(showPanes: false);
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
