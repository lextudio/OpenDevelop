#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace FSharpBinding
{
	/// <summary>The walkthrough of F#.</summary>
	public static class FSharpWalkthrough
	{
		[Contribution]
		public static Walkthrough LearnFSharp { get; } = new("learn-fsharp", "${res:Walkthrough.FSharp.Title}", "${res:Walkthrough.FSharp.Description}",
			new WalkthroughStep("interactive", "${res:Walkthrough.FSharp.Interactive.Title}", "${res:Walkthrough.FSharp.Interactive.Text}") {
				Action = WalkthroughAction.Command<ShowFSharpInteractiveCommand>("${res:Walkthrough.FSharp.Interactive.Button}"),
			},
			new WalkthroughStep("try", "${res:Walkthrough.FSharp.Try.Title}", "${res:Walkthrough.FSharp.Try.Text}"),
			new WalkthroughStep("create", "${res:Walkthrough.FSharp.Create.Title}", "${res:Walkthrough.FSharp.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.FSharp),
			},
			new WalkthroughStep("write", "${res:Walkthrough.File.Write.Title}", "${res:Walkthrough.FSharp.Write.Text}") {
				CompletedWhen = WalkthroughConditions.Editing(@"\.fs$"),
			},
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.FSharp.Run.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramRuns,
			},
			new WalkthroughStep("case", "${res:Walkthrough.FSharp.Case.Title}", "${res:Walkthrough.FSharp.Case.Text}"),
			new WalkthroughStep("files", "${res:Walkthrough.FSharp.Files.Title}", "${res:Walkthrough.FSharp.Files.Text}"),
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Wpf.Breakpoint.Title}", "${res:Walkthrough.FSharp.Breakpoint.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramPaused,
			},
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.FSharp.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/fsharp"),
			}) {
				Order = 12, Group = WalkthroughGroup.Languages,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
