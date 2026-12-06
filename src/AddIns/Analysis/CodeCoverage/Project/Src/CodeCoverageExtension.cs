using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.UnitTesting;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// Code coverage, written against OpenDevelop.Extensibility. It runs in the IDE's process and uses the unit testing
	/// extension's <see cref="ITestService"/> contract; its Run with Code Coverage commands join the IDE's test menus.
	/// </summary>
	[Contribution]
	public sealed class CodeCoverageExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CodeCoverage", new Version(1, 0), "Matt Ward", "CodeCoverage AddIn",
				"Code Coverage AddIn for SharpDevelop using AltCover"),
			RequiresInProcessHosting = true,
		};

		static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>The Code Coverage pad's toolbar, which <see cref="CodeCoverageControl"/> builds.</summary>
		internal static CommandPlacement PadToolBar { get; } = CommandPlacement.PadToolBar("CodeCoveragePad");
		static CommandPlacement DisplayOptions { get; } = CommandPlacement.ToolBarDropDown(PadToolBar, "CodeCoveragePadDisplayOptions",
			"${res:ICSharpCode.CodeCoverage.DisplayOptions}", "Icons.16x16.Options", order: 20, separatorBefore: true);

		const string CoverageTitle = "${res:ICSharpCode.UnitTesting.CodeCoverage}";
		const string RunIcon = "CodeCoverage.Icons.16x16.Run";

		[Contribution]
		public static HostContribution Pad { get; } = HostContribution.Pad(typeof(CodeCoveragePad), CoverageTitle,
			OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Bottom, icon: "CodeCoverage.Icons.16x16.Pad", category: "Tools", hidden: true);
		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(CodeCoverageOptionsPanel), CoverageTitle, OptionsCategory.Tools);
		[Contribution]
		public static HostContribution ProjectOptions { get; } = HostContribution.ProjectOptionsPanel(typeof(CodeCoverageProjectOptionsPanel), CoverageTitle);

		// The pad's toolbar.
		[Contribution]
		public static HostContribution ToggleCoverage { get; } = HostContribution.MenuCommand(typeof(ToggleCodeCoverageCommand),
			"${res:ICSharpCode.CodeCoverage.ToggleCodeCoverage}", PadToolBar, "CodeCoverage.Icons.16x16.File", checkBox: true, order: 10);
		[Contribution]
		public static HostContribution ShowVisitCount { get; } = HostContribution.MenuCommand(typeof(ShowVisitCountCommand),
			"${res:ICSharpCode.CodeCoverage.ShowVisitCount}", DisplayOptions, checkBox: true, order: 10);
		[Contribution]
		public static HostContribution ShowSourceCode { get; } = HostContribution.MenuCommand(typeof(ShowSourceCodeCommand),
			"${res:ICSharpCode.CodeCoverage.ShowSourceCode}", DisplayOptions, checkBox: true, order: 20);

		// Run with Code Coverage, in the IDE's test menus beside the unit testing extension's own run commands.
		[Contribution]
		public static HostContribution RunSelected { get; } = HostContribution.MenuCommand(typeof(RunTestWithCodeCoverageCommand),
			"${res:ICSharpCode.UnitTesting.RunWithCoverage}", CommandPlacement.KnownPlacements.UnitTestsContextMenu, RunIcon,
			enabledWhen: SolutionOpen, insertAfter: typeof(RunSelectedTestWithDebuggerCommand).FullName);
		[Contribution]
		public static HostContribution ToolBarRunSelected { get; } = HostContribution.MenuCommand(typeof(RunTestWithCodeCoverageCommand),
			"${res:ICSharpCode.UnitTesting.RunWithCoverage}", CommandPlacement.KnownPlacements.UnitTestsToolBar, RunIcon,
			enabledWhen: SolutionOpen, insertAfter: typeof(RunSelectedTestCommand).FullName, insertBefore: typeof(StopTestsCommand).FullName);
		[Contribution]
		public static HostContribution RunAll { get; } = HostContribution.MenuCommand(typeof(RunAllTestsWithCodeCoverageCommand),
			"${res:ICSharpCode.UnitTesting.RunAllWithCoverage}", CommandPlacement.KnownPlacements.TestMenu, RunIcon,
			enabledWhen: SolutionOpen, insertAfter: typeof(RunAllTestsInSolutionCommand).FullName, insertBefore: typeof(RunAllTestsInProjectCommand).FullName);
	}

	/// <summary>Registers the coverage lens.</summary>
	[Contribution]
	public sealed class CodeCoverageStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Code Coverage") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new RegisterCodeCoverageOpenLensProviderCommand().Run());
	}
}
