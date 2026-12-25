#nullable enable
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>File &gt; Open &gt; Assembly.</summary>
	[Contribution]
	public sealed class OpenAssemblyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:File.Open.Assembly}") {
			Placements = [CommandPlacement.KnownPlacements.FileOpenMenu],
			InsertAfter = "Project",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var paths = await Extensibility.Shell().ShowOpenMultipleFilesDialogAsync(new FileDialogOptions {
				Filters = new DialogFilters(new DialogFilter(StringParser.Parse("${res:AssemblyProjects.AssembliesAndPackages}"), ".dll", ".exe", ".winmd", NuGetPackage.Extension), new DialogFilter(StringParser.Parse("${res:SharpDevelop.FileFilter.AllFiles}"), "*")),
			}, cancellationToken);
			foreach (string path in paths ?? []) {
				// Any other file, such as a native library or a damaged assembly, would open as text.
				if (NuGetPackage.IsPackage(path) || await Task.Run(() => OpenAssemblies.IsAssembly(path), cancellationToken))
					await Extensibility.Documents().OpenDocumentAsync(path, cancellationToken);
				else if (await Task.Run(() => SingleFileApp.IsBundle(path), cancellationToken)) // on macOS and Linux without an extension
					await OpenAssemblies.OpenModuleAsync(path, remember: true);
				else
					await Extensibility.Shell().ShowPromptAsync(StringParser.Parse("${res:AssemblyProjects.NoAssemblies}", new StringTagPair("Path", path)), PromptOptions.ErrorConfirm, cancellationToken);
			}
		}
	}

	/// <summary>Opens the selected module of the debugger's Modules window.</summary>
	[Contribution]
	public sealed class OpenLoadedModuleCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.OpenModule}") {
			Placements = [CommandPlacement.KnownPlacements.DebuggerModuleContextMenu],
			Icon = "Assembly",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? path = await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false);
			if (!string.IsNullOrEmpty(path) && OpenAssemblies.IsAssembly(path)) {
				await OpenAssemblies.OpenAsync(path, remember: true).ConfigureAwait(false);
				// As for a file opened from the menu.
				await SD.MainThread.InvokeAsync(() => SD.FileService.RecentOpen.AddRecentFile(FileName.Create(path)));
			}
		}
	}
}
