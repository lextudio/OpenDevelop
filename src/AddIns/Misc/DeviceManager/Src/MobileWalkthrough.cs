#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.DeviceManager
{
	/// <summary>The walkthrough of a first app for Android or iOS. It is here because an emulator or a simulator is its first need.</summary>
	public static class MobileWalkthrough
	{
		// An app of .NET MAUI has several target frameworks.
		static ActivationConstraint MobileProject => ActivationConstraint.SolutionHasProjectBuildProperty("TargetFramework", "-(android|ios)")
			| ActivationConstraint.SolutionHasProjectBuildProperty("TargetFrameworks", "-(android|ios)");

		static ActivationConstraint IsDebugging => ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$");

		[Contribution]
		public static Walkthrough FirstMobileApp { get; } = new("first-mobile-app", "${res:Walkthrough.Mobile.Title}", "${res:Walkthrough.Mobile.Description}",
			new WalkthroughStep("workload", "${res:Walkthrough.Mobile.Workload.Title}", "${res:Walkthrough.Mobile.Workload.Text}"),
			new WalkthroughStep("tools", "${res:Walkthrough.Mobile.Tools.Title}", "${res:Walkthrough.Mobile.Tools.Text}"),
			new WalkthroughStep("device", "${res:Walkthrough.Mobile.Device.Title}", "${res:Walkthrough.Mobile.Device.Text}") {
				Action = WalkthroughAction.Command<ShowDeviceManagerCommand>("${res:Walkthrough.Mobile.Device.Button}"),
			},
			new WalkthroughStep("create", "${res:Walkthrough.Mobile.Create.Title}", "${res:Walkthrough.Mobile.Create.Text}") {
				CompletedWhen = MobileProject,
			},
			new WalkthroughStep("target", "${res:Walkthrough.Mobile.Target.Title}", "${res:Walkthrough.Mobile.Target.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.Mobile.Run.Title}", "${res:Walkthrough.Mobile.Run.Text}") {
				CompletedWhen = MobileProject & IsDebugging,
			},
			new WalkthroughStep("breakpoint", "${res:Walkthrough.Mobile.Breakpoint.Title}", "${res:Walkthrough.Mobile.Breakpoint.Text}") {
				CompletedWhen = MobileProject & IsDebugging & !ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^true$"),
			},
			new WalkthroughStep("change", "${res:Walkthrough.Mobile.Change.Title}", "${res:Walkthrough.Mobile.Change.Text}"),
			new WalkthroughStep("phone", "${res:Walkthrough.Mobile.Phone.Title}", "${res:Walkthrough.Mobile.Phone.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.Mobile.Phone.Button}", "https://opendevelop.net/manual/ios-apps"),
			}) { Order = 28, Group = WalkthroughGroup.Applications, VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$") };
	}
}
