#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace TypeScriptBinding
{
	/// <summary>The walkthrough of a Node project.</summary>
	public static class NodeWalkthrough
	{
		[Contribution]
		public static Walkthrough FirstNodeProgram { get; } = new("first-node-program", "${res:Walkthrough.Node.Title}", "${res:Walkthrough.Node.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Node.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("OpenDevelopNodeSdk", "^(?i)true$"),
			},
			new WalkthroughStep("write", "${res:Walkthrough.File.Write.Title}", "${res:Walkthrough.Node.Write.Text}") {
				CompletedWhen = WalkthroughConditions.Editing(@"\.ts$"),
			},
			new WalkthroughStep("type", "${res:Walkthrough.Node.Type.Title}", "${res:Walkthrough.Node.Type.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Node.Run.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectBuildProperty("OpenDevelopNodeSdk", "^(?i)true$") & WalkthroughConditions.ProgramRuns,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.Node.Breakpoint.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramPaused,
			}) {
				Order = 27, Group = WalkthroughGroup.Applications,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
