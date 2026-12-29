#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.PackageManagement
{
	/// <summary>The walkthrough of NuGet packages.</summary>
	public static class PackageManagementWalkthrough
	{
		[Contribution]
		public static Walkthrough UsePackage { get; } = new("use-a-package", "${res:Walkthrough.File.Package.Title}", "${res:Walkthrough.Packages.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Packages.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp) | ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB),
			},
			new WalkthroughStep("add", "${res:Walkthrough.Packages.Add.Title}", "${res:Walkthrough.Packages.Add.Text}") {
				Action = WalkthroughAction.Command<ManagePackagesFolderCommand>("${res:Walkthrough.Packages.Add.Button}"),
			},
			new WalkthroughStep("look", "${res:Walkthrough.Packages.Look.Title}", "${res:Walkthrough.Packages.Look.Text}"),
			new WalkthroughStep("use", "${res:Walkthrough.Packages.Use.Title}", "${res:Walkthrough.Packages.Use.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.CSharp.Run.Title}", "${res:Walkthrough.Packages.Run.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramRuns,
			},
			new WalkthroughStep("update", "${res:Walkthrough.Packages.Update.Title}", "${res:Walkthrough.Packages.Update.Text}")) {
				Order = 20, Group = WalkthroughGroup.StartHere,
			};
	}
}
