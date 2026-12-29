#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.GitAddIn.Workbench;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.GitAddIn
{
	/// <summary>The walkthroughs of Git: from a change to a commit, its history and a branch, and how to merge branches.</summary>
	public static class GitWalkthrough
	{
		[Contribution]
		public static Walkthrough UseGit { get; } = new("use-git", "${res:Walkthrough.Git.Title}", "${res:Walkthrough.Git.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.Git.Open.Title}", "${res:Walkthrough.Git.Open.Text}") {
				CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			},
			new WalkthroughStep("change", "${res:Walkthrough.Git.Change.Title}", "${res:Walkthrough.Git.Change.Text}") {
				CompletedWhen = ActivationConstraint.ClientContext("OpenDevelop.AnyDocumentDirty", "^true$"),
			},
			new WalkthroughStep("changes", "${res:Walkthrough.Git.Changes.Title}", "${res:Walkthrough.Git.Changes.Text}") {
				Action = WalkthroughAction.Command<ShowGitChangesCommand>("${res:Walkthrough.Git.Changes.Button}"),
			},
			new WalkthroughStep("commit", "${res:Walkthrough.Git.Commit.Title}", "${res:Walkthrough.Git.Commit.Text}"),
			new WalkthroughStep("history", "${res:Walkthrough.Git.History.Title}", "${res:Walkthrough.Git.History.Text}") {
				Action = WalkthroughAction.Command<ShowGitWorkbenchCommand>("${res:Walkthrough.Git.History.Button}"),
			},
			new WalkthroughStep("branch", "${res:Walkthrough.Git.Branch.Title}", "${res:Walkthrough.Git.Branch.Text}")) { Order = 30, Group = WalkthroughGroup.GitAndPublishing };

		[Contribution]
		public static Walkthrough MergeBranches { get; } = new("git-branches", "${res:Walkthrough.GitBranches.Title}", "${res:Walkthrough.GitBranches.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.GitBranches.Open.Title}", "${res:Walkthrough.GitBranches.Open.Text}") {
				CompletedWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
			},
			new WalkthroughStep("branch", "${res:Walkthrough.GitBranches.Branch.Title}", "${res:Walkthrough.GitBranches.Branch.Text}") {
				Action = WalkthroughAction.Command<ShowGitWorkbenchCommand>("${res:Walkthrough.GitBranches.Branch.Button}"),
			},
			new WalkthroughStep("first", "${res:Walkthrough.GitBranches.First.Title}", "${res:Walkthrough.GitBranches.First.Text}"),
			new WalkthroughStep("second", "${res:Walkthrough.GitBranches.Second.Title}", "${res:Walkthrough.GitBranches.Second.Text}"),
			new WalkthroughStep("merge", "${res:Walkthrough.GitBranches.Merge.Title}", "${res:Walkthrough.GitBranches.Merge.Text}"),
			new WalkthroughStep("resolve", "${res:Walkthrough.GitBranches.Resolve.Title}", "${res:Walkthrough.GitBranches.Resolve.Text}"),
			new WalkthroughStep("look", "${res:Walkthrough.GitBranches.Look.Title}", "${res:Walkthrough.GitBranches.Look.Text}") {
				Action = WalkthroughAction.Command<ShowGitWorkbenchCommand>("${res:Walkthrough.GitBranches.Branch.Button}"),
			}) {
				Order = 32, Group = WalkthroughGroup.GitAndPublishing,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}

	/// <summary>Opens the Git Changes pad for a step of <see cref="GitWalkthrough"/>. The View menu has the pad's own item.</summary>
	[Contribution]
	public sealed class ShowGitChangesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.Git.Changes}");

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => ChangesToolWindow.ShowAsync(true);
	}
}
