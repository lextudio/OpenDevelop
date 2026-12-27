using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitAddIn.Workbench;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.GitAddIn
{
	[Contribution]
	public sealed class GitExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.GitAddIn", new Version(1, 0), "Daniel Grunwald", "Git AddIn", "Commits, branches, tags and changes of Git repositories"),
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

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var events = new RegisterEventsCommand();
			await SD.MainThread.InvokeAsync(() => {
				VersioningServices.Instance.DocumentVersionProviders.Add(new GitVersionProvider());
				events.Run();
				ChangesToolWindow.Register(Extensibility);
				new GitHistoryCodeLensRefresh(Extensibility).Run();
			});
			// Kept for the IDE's lifetime, as the event handlers they replace were.
			await AddInOptions.ObserveAsync(Extensibility, cancellationToken);
			await GitMessageView.InitializeAsync(Extensibility, cancellationToken);
			OverlayIconManager.Registration = await Extensibility.Workspaces().RegisterItemBadgeProviderAsync(OverlayIconManager.Provider, cancellationToken);
			await Extensibility.Workspaces().SubscribeAsync(events, cancellationToken);
		}
	}
}
