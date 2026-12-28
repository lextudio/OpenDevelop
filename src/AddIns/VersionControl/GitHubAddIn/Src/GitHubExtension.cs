using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitHubAddIn.Views;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.GitHubAddIn;

[Contribution]
public sealed class GitHubExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.GitHubAddIn", new Version(1, 0), "OpenDevelop", "GitHub", "Signs in at GitHub and opens the user's repositories"),
		// The account is shown in the main window and on the Start Page.
		RequiresInProcessHosting = true,
	};
}

/// <summary>At startup: shows the account, and finds out in the background who had signed in.</summary>
[Contribution]
public sealed class StartGitHubCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Start GitHub integration") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => SD.MainThread.InvokeAsync(() => {
		AddInSlot.Add(AddInSlot.TitleBar, () => new AccountButton());
		AddInSlot.Add(AddInSlot.StartPage, () => new StartPageView());
		SD.Services.AddService(typeof(IGitHubAccount), GitHubAccount.Current);
		GitHubAccount.Current.RefreshAsync().FireAndForget();
	});
}

/// <summary>File &gt; Open GitHub Repository.</summary>
[Contribution]
public sealed class OpenGitHubRepositoryCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:GitHub.OpenRepository.Menu}") {
		Placements = [CommandPlacement.KnownPlacements.FileMenu.WithInsertPosition(insertBefore: "Close", insertAfter: "Open")],
		Icon = "KnownMonikers.GitHub",
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => OpenRepositoryWindow.Ask());
}
