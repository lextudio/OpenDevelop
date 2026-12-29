#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace Debugger.AddIn
{
	/// <summary>The walkthrough of what the debugger can do beyond a breakpoint and the step keys.</summary>
	public static class DebuggingWalkthrough
	{
		static ActivationConstraint Paused => ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$")
			& !ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^true$");

		[Contribution]
		public static Walkthrough AdvancedDebugging { get; } = new("advanced-debugging", "${res:Walkthrough.Debugging.Title}", "${res:Walkthrough.Debugging.Description}",
			new WalkthroughStep("prepare", "${res:Walkthrough.Debugging.Prepare.Title}", "${res:Walkthrough.Debugging.Prepare.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp),
			},
			new WalkthroughStep("condition", "${res:Walkthrough.Debugging.Condition.Title}", "${res:Walkthrough.Debugging.Condition.Text}") {
				CompletedWhen = Paused,
			},
			new WalkthroughStep("inspect", "${res:Walkthrough.Debugging.Inspect.Title}", "${res:Walkthrough.Debugging.Inspect.Text}"),
			new WalkthroughStep("step", "${res:Walkthrough.Debugging.Step.Title}", "${res:Walkthrough.Debugging.Step.Text}"),
			new WalkthroughStep("log", "${res:Walkthrough.Debugging.Log.Title}", "${res:Walkthrough.Debugging.Log.Text}"),
			new WalkthroughStep("exceptions", "${res:Walkthrough.Debugging.Exceptions.Title}", "${res:Walkthrough.Debugging.Exceptions.Text}"),
			new WalkthroughStep("threads", "${res:Walkthrough.Debugging.Threads.Title}", "${res:Walkthrough.Debugging.Threads.Text}"),
			new WalkthroughStep("hot-reload", "${res:Walkthrough.Debugging.HotReload.Title}", "${res:Walkthrough.Debugging.HotReload.Text}"),
			new WalkthroughStep("attach", "${res:Walkthrough.Debugging.Attach.Title}", "${res:Walkthrough.Debugging.Attach.Text}"),
			new WalkthroughStep("more", "${res:Walkthrough.Debugging.More.Title}", "${res:Walkthrough.Debugging.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.Debugging.More.Button}", "https://opendevelop.net/manual/debugging"),
			}) { Order = 26, Group = WalkthroughGroup.DebuggingAndTests, VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$") };
	}
}
