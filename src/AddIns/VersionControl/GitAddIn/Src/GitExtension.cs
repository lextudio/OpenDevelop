using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.GitAddIn
{
	[Contribution]
	public sealed class GitExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.GitAddIn", new Version(1, 0), "Daniel Grunwald", "Git AddIn", "Git Binding"),
			// The change markers, the Solution Explorer overlays and the blame lens are the IDE's own services.
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>
	/// At startup: the editor's change markers compare against HEAD, the Solution Explorer shows Git status overlays,
	/// files added, removed or renamed in the IDE are added to or removed from the index (see the settings), and the
	/// "Author, N days ago" lens follows the repository's changes.
	/// </summary>
	[Contribution]
	public sealed class StartGitCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Start Git integration") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				VersioningServices.Instance.DocumentVersionProviders.Add(new GitVersionProvider());
				new RegisterEventsCommand().Run();
				new GitHistoryCodeLensRefresh(Extensibility).Run();
			});
	}
}
