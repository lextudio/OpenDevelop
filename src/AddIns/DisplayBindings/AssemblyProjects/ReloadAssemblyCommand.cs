#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>Reads one open assembly again, as ILSpy's entry of that name; the tool bar has it for all.</summary>
	[Contribution]
	public sealed class ReloadAssemblyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AssemblyProjects.Reload}") {
			Placements = [OpenAssemblyNode.Menu],
			Icon = ImageMoniker.KnownValues.Refresh,
			InsertAfter = typeof(CloseAssemblyCommand).FullName,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await context.GetSelectedPathAsync(cancellationToken).ConfigureAwait(false) is { } folder
				&& ReadOnlyProjects.Items.FirstOrDefault(project => FileUtility.IsEqualFileName(project.Folder, folder)) is { } project)
				await OpenAssemblies.ReloadAsync(project).ConfigureAwait(false);
		}
	}
}
