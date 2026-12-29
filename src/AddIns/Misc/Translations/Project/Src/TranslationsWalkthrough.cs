#pragma warning disable ODEXT003 // Walkthroughs are OpenDevelop's own addition to the API.
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.Translations
{
	/// <summary>The walkthrough of the Translator.</summary>
	public static class TranslationsWalkthrough
	{
		[Contribution]
		public static Walkthrough TranslateProgram { get; } = new("translate-a-program", "${res:Walkthrough.Translate.Title}", "${res:Walkthrough.Translate.Description}",
			new WalkthroughStep("create", "${res:Walkthrough.CreateProgram}", "${res:Walkthrough.Translate.Create.Text}") {
				CompletedWhen = ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.CSharp) | ActivationConstraint.SolutionHasProjectCapability(ProjectCapability.VB),
			},
			new WalkthroughStep("texts", "${res:Walkthrough.Translate.Texts.Title}", "${res:Walkthrough.Translate.Texts.Text}"),
			new WalkthroughStep("language", "${res:Walkthrough.Translate.Language.Title}", "${res:Walkthrough.Translate.Language.Text}"),
			new WalkthroughStep("translate", "${res:Walkthrough.Translate.Translate.Title}", "${res:Walkthrough.Translate.Translate.Text}"),
			new WalkthroughStep("run", "${res:Walkthrough.Translate.Run.Title}", "${res:Walkthrough.Translate.Run.Text}") {
				CompletedWhen = WalkthroughConditions.ProgramRuns,
			},
			new WalkthroughStep("more", "${res:Walkthrough.CSharp.More.Title}", "${res:Walkthrough.Translate.More.Text}") {
				Action = WalkthroughAction.Open("${res:Walkthrough.OpenManual}", "https://opendevelop.net/manual/translation-projects"),
			}) {
				Order = 47, Group = WalkthroughGroup.ToolsAndExtensions,
				VisibleWhen = !ActivationConstraint.ClientContext("OpenDevelop.IsBrowser", "^true$"),
			};
	}
}
