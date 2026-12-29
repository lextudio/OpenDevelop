#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.GitHubAddIn;

/// <summary>The walkthrough of GitHub: from the sign-in to a pushed commit.</summary>
public static class GitHubWalkthrough
{
	[Contribution]
	public static Walkthrough UseGitHub { get; } = new("use-github", "${res:Walkthrough.GitHub.Title}", "${res:Walkthrough.GitHub.Description}",
		new WalkthroughStep("sign-in", "${res:Walkthrough.GitHub.SignIn.Title}", "${res:Walkthrough.GitHub.SignIn.Text}") {
			Action = WalkthroughAction.Command<SignInToGitHubCommand>("${res:GitHub.SignIn}"),
		},
		new WalkthroughStep("open", "${res:Walkthrough.GitHub.Open.Title}", "${res:Walkthrough.GitHub.Open.Text}") {
			Action = WalkthroughAction.Command<OpenGitHubRepositoryCommand>("${res:GitHub.OpenRepository.Menu}"),
		},
		new WalkthroughStep("commit", "${res:Walkthrough.GitHub.Commit.Title}", "${res:Walkthrough.GitHub.Commit.Text}"),
		new WalkthroughStep("push", "${res:Walkthrough.GitHub.Push.Title}", "${res:Walkthrough.GitHub.Push.Text}")) { Order = 40, Group = WalkthroughGroup.GitAndPublishing };
}

/// <summary>The sign-in for a step of <see cref="GitHubWalkthrough"/>, as the button in the title bar does it.</summary>
[Contribution]
public sealed class SignInToGitHubCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("${res:GitHub.SignIn}");

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => SD.MainThread.InvokeAsync(() => {
		if (GitHubAccount.Current.Account == null)
			GitHubAccount.Current.SignInAsync().FireAndForget();
	});
}
