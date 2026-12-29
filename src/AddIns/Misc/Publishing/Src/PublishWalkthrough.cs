#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.Publishing
{
	/// <summary>The walkthrough of the publish wizard, from a program to the package that others install.</summary>
	public static class PublishWalkthrough
	{
		[Contribution]
		public static Walkthrough PublishProgram { get; } = new("publish-program", "${res:Walkthrough.Publish.Title}", "${res:Walkthrough.Publish.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.Publish.Create.Title}", "${res:Walkthrough.Publish.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("IsOpenAvalonDesktop", "^(?i)true$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.Publish.Run.Title}", "${res:Walkthrough.Publish.Run.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("IsOpenAvalonDesktop", "^(?i)true$")
					& ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$"),
			},
			new WalkthroughStep("wizard", "${res:Walkthrough.Publish.Wizard.Title}", "${res:Walkthrough.Publish.Wizard.Text}") {
				Action = WalkthroughAction.Command<PublishProjectCommand>("${res:Publishing.Command}"),
			},
			new WalkthroughStep("about", "${res:Walkthrough.Publish.About.Title}", "${res:Walkthrough.Publish.About.Text}"),
			new WalkthroughStep("sign", "${res:Walkthrough.Publish.Sign.Title}", "${res:Walkthrough.Publish.Sign.Text}"),
			new WalkthroughStep("result", "${res:Walkthrough.Publish.Result.Title}", "${res:Walkthrough.Publish.Result.Text}"),
			new WalkthroughStep("try", "${res:Walkthrough.Publish.Try.Title}", "${res:Walkthrough.Publish.Try.Text}")) { Order = 27, Group = WalkthroughGroup.GitAndPublishing, VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$") };
	}
}
