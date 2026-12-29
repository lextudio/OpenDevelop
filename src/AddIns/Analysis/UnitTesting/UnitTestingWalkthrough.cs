#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.UnitTesting
{
	/// <summary>The walkthrough of unit tests.</summary>
	public static class UnitTestingWalkthrough
	{
		[Contribution]
		public static Walkthrough TestYourCode { get; } = new("unit-tests", "${res:Walkthrough.UnitTests.Title}", "${res:Walkthrough.UnitTests.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.UnitTests.Create.Title}", "${res:Walkthrough.UnitTests.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.TestContainer),
			},
			new WalkthroughStep("write", "${res:Walkthrough.UnitTests.Write.Title}", "${res:Walkthrough.UnitTests.Write.Text}") {
				CompletedWhen = WalkthroughConditions.Editing(@"\.(cs|vb)$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.UnitTests.Run.Title}", "${res:Walkthrough.UnitTests.Run.Text}") {
				Action = WalkthroughAction.Command<RunAllTestsInSolutionCommand>("${res:Walkthrough.UnitTests.Run.Button}"),
			},
			new WalkthroughStep("fail", "${res:Walkthrough.UnitTests.Fail.Title}", "${res:Walkthrough.UnitTests.Fail.Text}"),
			new WalkthroughStep("debug", "${res:Walkthrough.UnitTests.Debug.Title}", "${res:Walkthrough.UnitTests.Debug.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramPaused,
			},
			new WalkthroughStep("values", "${res:Walkthrough.UnitTests.Values.Title}", "${res:Walkthrough.UnitTests.Values.Text}"),
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.UnitTests.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/unit-testing"),
			}) {
				Order = 25, Group = WalkthroughGroup.DebuggingAndTests,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
