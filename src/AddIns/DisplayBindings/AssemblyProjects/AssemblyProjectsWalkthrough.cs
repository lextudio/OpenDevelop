#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The walkthrough of decompiled code.</summary>
	public static class AssemblyProjectsWalkthrough
	{
		[Contribution]
		public static Walkthrough CodeWithoutSource { get; } = new("code-without-source", "${res:Walkthrough.Decompile.Title}", "${res:Walkthrough.Decompile.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Decompile.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp) | ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB),
			},
			new WalkthroughStep("open", "${res:Walkthrough.Decompile.Open.Title}", "${res:Walkthrough.Decompile.Open.Text}"),
			new WalkthroughStep("browse", "${res:Walkthrough.Decompile.Browse.Title}", "${res:Walkthrough.Decompile.Browse.Text}"),
			new WalkthroughStep("justmycode", "${res:Walkthrough.Decompile.Justmycode.Title}", "${res:Walkthrough.Decompile.Justmycode.Text}"),
			new WalkthroughStep("step", "${res:Walkthrough.Decompile.Step.Title}", "${res:Walkthrough.Decompile.Step.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramPaused,
			},
			new WalkthroughStep("assembly", "${res:Walkthrough.Decompile.Assembly.Title}", "${res:Walkthrough.Decompile.Assembly.Text}") {
				Action = WalkthroughAction.Command<OpenAssemblyCommand>("${res:Walkthrough.Decompile.Assembly.Button}"),
			}) {
				Order = 27, Group = WalkthroughGroup.DebuggingAndTests,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
