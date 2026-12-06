using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// Unit testing, written against OpenDevelop.Extensibility. It runs in the IDE's process and offers two contracts to
	/// other extensions: <see cref="ITestService"/> (the IDE's test service, which CodeCoverage and the profiler use) and
	/// <see cref="ITestFramework"/> (test frameworks, which extensions implement and this one discovers). Its commands enable
	/// themselves while tests run or not (<see cref="RunningTests"/>); the menus it shares with other extensions are the
	/// IDE's known placements for tests.
	/// </summary>
	[Contribution]
	public sealed class UnitTestingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.UnitTesting", new Version(1, 0), "Matt Ward", "Unit Testing AddIn",
				"Runs unit tests inside SharpDevelop"),
			RequiresInProcessHosting = true,
		};

		static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>The Unit Tests pad's own context menu: the commands for the selected tests, then the pad's.</summary>
		internal static CommandPlacement TestsPadMenu { get; } = CommandPlacement.ContextMenu("UnitTesting.TestsPadMenu");

		/// <summary>Analysis &gt; Test (<see cref="CommandPlacement.KnownPlacements.TestMenu"/>), created here.</summary>
		static CommandPlacement TestMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "Test",
			"${res:ICSharpCode.UnitTesting.TestMenu}", insertBefore: "Separator1");

		static CommandPlacement CommonTestCommands => CommandPlacement.KnownPlacements.UnitTestsContextMenu;
		static CommandPlacement PadToolBar => CommandPlacement.KnownPlacements.UnitTestsToolBar;

		const string RunAllLabel = "${res:NUnitPad.NUnitPadContent.RunAllTests}";
		const string StopLabel = "${res:NUnitPad.NUnitPadContent.StopTests}";
		const string RunIcon = "Icons.16x16.RunProgramIcon";
		const string StopIcon = "Icons.16x16.Debug.StopProcess";

		[Contribution]
		public static HostContribution TestService { get; } = HostContribution.ServiceContract(typeof(ITestService), typeof(SDTestService));
		[Contribution]
		public static HostContribution MtpFramework { get; } = HostContribution.ContractImplementation(typeof(ITestFramework), typeof(MtpTestFramework));
		[Contribution]
		public static HostContribution TestNodes { get; } = HostContribution.TreeNodeFactory(typeof(UnitTestNodeFactory));
		[Contribution]
		public static HostContribution Pad { get; } = HostContribution.Pad(typeof(UnitTestsPad), "${res:ICSharpCode.NUnitPad.NUnitPadContent.PadName}",
			OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Left, icon: "PadIcons.NUnitTest", category: "Tools",
			toolPane: typeof(UnitTestsPadToolPaneModel));
		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(UnitTestingOptionsPanel),
			"${res:ICSharpCode.NUnitPad.NUnitPadContent.PadName}", OptionsCategory.Tools);

		// Analysis > Test.
		[Contribution]
		public static HostContribution MenuRunAll { get; } = HostContribution.MenuCommand(typeof(RunAllTestsInSolutionCommand), RunAllLabel, TestMenu,
			"Icons.16x16.RunAllIcon", order: 10, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution MenuRunProject { get; } = HostContribution.MenuCommand(typeof(RunAllTestsInProjectCommand),
			"${res:ICSharpCode.UnitTesting.RunProjectTests}", TestMenu, RunIcon, order: 30, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution MenuStop { get; } = HostContribution.MenuCommand(typeof(StopTestsCommand), StopLabel, TestMenu, StopIcon,
			order: 40, enabledWhen: SolutionOpen);

		// The commands for the selected tests, in the pad's context menu and a code entity's Unit Tests submenu.
		[Contribution]
		public static HostContribution CommonRun { get; } = HostContribution.MenuCommand(typeof(RunSelectedTestCommand),
			"${res:NUnitPad.NUnitPadContent.RunTestsContextMenuLabel}", CommonTestCommands, RunIcon, order: 10);
		[Contribution]
		public static HostContribution CommonRunWithDebugger { get; } = HostContribution.MenuCommand(typeof(RunSelectedTestWithDebuggerCommand),
			"${res:ICSharpCode.UnitTesting.RunWithDebugger}", CommonTestCommands, "Icons.16x16.Debug.Bug", order: 20);
		[Contribution]
		public static HostContribution EntityTests { get; } = HostContribution.MenuItemBuilder(typeof(TestEntityMenuBuilder),
			CommandPlacement.KnownPlacements.EntityContextMenu, insertBefore: "MenuBuilder");

		// The pad's context menu.
		[Contribution]
		public static HostContribution PadCommands { get; } = HostContribution.MenuItemBuilder(typeof(TestCommandsMenuBuilder), TestsPadMenu, order: 10);
		[Contribution]
		public static HostContribution PadStop { get; } = HostContribution.MenuCommand(typeof(StopTestsCommand), StopLabel, TestsPadMenu, StopIcon,
			order: 20, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution PadGotoDefinition { get; } = HostContribution.MenuCommand(typeof(GotoDefinitionCommand),
			"${res:NUnitPad.NUnitPadContent.GotoDefinitionContextMenuLabel}", TestsPadMenu, order: 30);

		// The pad's toolbar.
		[Contribution]
		public static HostContribution ToolBarRunAll { get; } = HostContribution.MenuCommand(typeof(RunAllTestsInSolutionCommand), RunAllLabel, PadToolBar,
			"Icons.16x16.RunAllIcon", order: 10, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution ToolBarRun { get; } = HostContribution.MenuCommand(typeof(RunSelectedTestCommand),
			"${res:NUnitPad.NUnitPadContent.RunItem}", PadToolBar, RunIcon, order: 20, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution ToolBarStop { get; } = HostContribution.MenuCommand(typeof(StopTestsCommand), StopLabel, PadToolBar, StopIcon,
			order: 30, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution ToolBarExpandAll { get; } = HostContribution.MenuCommand(typeof(ExpandAllTestsCommand),
			"${res:MainWindow.Windows.SearchResultPanel.ExpandAll.ToolTip}", PadToolBar, "Icons.16x16.OpenCollection",
			separatorBefore: true, order: 40, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution ToolBarCollapseAll { get; } = HostContribution.MenuCommand(typeof(CollapseAllTestsCommand),
			"${res:MainWindow.Windows.SearchResultPanel.CollapseAll.ToolTip}", PadToolBar, "Icons.16x16.Collection", order: 50, enabledWhen: SolutionOpen);
		[Contribution]
		public static HostContribution ToolBarRefresh { get; } = HostContribution.MenuCommand(typeof(RefreshTestsCommand), "Refresh Tests", PadToolBar,
			"Icons.16x16.Refresh", separatorBefore: true, order: 60, enabledWhen: SolutionOpen);
	}

	/// <summary>Registers the test lens.</summary>
	[Contribution]
	public sealed class UnitTestingStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Unit Testing") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new RegisterTestOpenLensProviderCommand().Run());
	}
}
