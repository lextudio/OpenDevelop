#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace CSharpBinding
{
	/// <summary>The walkthroughs of the editor for C# and of C# Interactive.</summary>
	public static class CSharpWalkthroughs
	{
		[Contribution]
		public static Walkthrough TryCSharp { get; } = new("csharp-interactive", "${res:Walkthrough.CSharpInteractive.Title}", "${res:Walkthrough.CSharpInteractive.Description}",
			new WalkthroughStep("open", "${res:Walkthrough.CSharpInteractive.Open.Title}", "${res:Walkthrough.CSharpInteractive.Open.Text}") {
				Action = WalkthroughAction.Command<ShowCSharpInteractiveCommand>("${res:Walkthrough.CSharpInteractive.Open.Button}"),
			},
			new WalkthroughStep("values", "${res:Walkthrough.CSharpInteractive.Values.Title}", "${res:Walkthrough.CSharpInteractive.Values.Text}"),
			new WalkthroughStep("function", "${res:Walkthrough.CSharpInteractive.Function.Title}", "${res:Walkthrough.CSharpInteractive.Function.Text}"),
			new WalkthroughStep("send", "${res:Walkthrough.CSharpInteractive.Send.Title}", "${res:Walkthrough.CSharpInteractive.Send.Text}"),
			new WalkthroughStep("commands", "${res:Walkthrough.CSharpInteractive.Commands.Title}", "${res:Walkthrough.CSharpInteractive.Commands.Text}")) {
				Order = 17, Group = WalkthroughGroup.StartHere,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};

		[Contribution]
		public static Walkthrough ImproveCode { get; } = new("improve-code", "${res:Walkthrough.Improve.Title}", "${res:Walkthrough.Improve.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Improve.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp),
			},
			new WalkthroughStep("definition", "${res:Walkthrough.Improve.Definition.Title}", "${res:Walkthrough.Improve.Definition.Text}"),
			new WalkthroughStep("references", "${res:Walkthrough.Improve.References.Title}", "${res:Walkthrough.Improve.References.Text}"),
			new WalkthroughStep("rename", "${res:Walkthrough.Improve.Rename.Title}", "${res:Walkthrough.Improve.Rename.Text}"),
			new WalkthroughStep("bulb", "${res:Walkthrough.Improve.Bulb.Title}", "${res:Walkthrough.Improve.Bulb.Text}"),
			new WalkthroughStep("format", "${res:Walkthrough.Improve.Format.Title}", "${res:Walkthrough.Improve.Format.Text}")) {
				Order = 19, Group = WalkthroughGroup.StartHere,
			};
	}
}
