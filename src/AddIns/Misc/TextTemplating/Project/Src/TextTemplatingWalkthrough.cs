#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.TextTemplating
{
	/// <summary>The walkthrough of T4 templates.</summary>
	public static class TextTemplatingWalkthrough
	{
		[Contribution]
		public static Walkthrough TextTemplates { get; } = new("text-templates", "${res:Walkthrough.T4.Title}", "${res:Walkthrough.T4.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.T4.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp),
			},
			new WalkthroughStep("template", "${res:Walkthrough.T4.Template.Title}", "${res:Walkthrough.T4.Template.Text}"),
			new WalkthroughStep("process", "${res:Walkthrough.T4.Process.Title}", "${res:Walkthrough.T4.Process.Text}") {
				Action = WalkthroughAction.Command<GenerateT4Command>("${res:Walkthrough.T4.Process.Button}"),
				CompletedWhen = ActivationConstraint.ProjectAddedItem(@"[/\\]Planets\.cs$"),
			},
			new WalkthroughStep("use", "${res:Walkthrough.T4.Use.Title}", "${res:Walkthrough.T4.Use.Text}") {
				CompletedWhen = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$"),
			}) {
				Order = 55, Group = WalkthroughGroup.ToolsAndExtensions,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
