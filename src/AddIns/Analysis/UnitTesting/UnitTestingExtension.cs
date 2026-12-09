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
	/// <see cref="ITestFramework"/> (test frameworks, which extensions implement and this one discovers). Its commands are
	/// VS-shaped <see cref="Command"/>s that enable themselves while tests run or not (<see cref="TestRunStateCommand"/>); the menus it shares with other extensions are the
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

		internal static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>A current project: its read-only state is known only when there is one.</summary>
		internal static ActivationConstraint ProjectCurrent { get; } = ActivationConstraint.ClientContext(ClientContextKey.Project.IsReadOnly, "^(true|false)$");

		/// <summary>The Unit Tests pad's own context menu: the commands for the selected tests, then the pad's.</summary>
		internal static CommandPlacement TestsPadMenu { get; } = CommandPlacement.ContextMenu("UnitTesting.TestsPadMenu");

		/// <summary>Analysis &gt; Test (<see cref="CommandPlacement.KnownPlacements.TestMenu"/>), created here.</summary>
		internal static CommandPlacement TestMenu { get; } = CommandPlacement.Submenu(CommandPlacement.KnownPlacements.AnalysisMenu, "Test",
			"${res:ICSharpCode.UnitTesting.TestMenu}", insertBefore: "Separator1");

		internal static CommandPlacement CommonTestCommands => CommandPlacement.KnownPlacements.UnitTestsContextMenu;
		internal static CommandPlacement PadToolBar => CommandPlacement.KnownPlacements.UnitTestsToolBar;

		internal const string RunIcon = "Icons.16x16.RunProgramIcon";

		[Contribution]
		public static BrokeredServiceConfiguration TestService { get; } = new(typeof(ITestService), typeof(SDTestService));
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

		// The commands for the selected tests in a code entity's Unit Tests submenu.
		[Contribution]
		public static HostContribution EntityTests { get; } = HostContribution.MenuItemBuilder(typeof(TestEntityMenuBuilder),
			CommandPlacement.KnownPlacements.EntityContextMenu, insertBefore: "MenuBuilder");

		// The pad's context menu: the selected tests' commands, then Stop (StopTestsCommand) and Go to Definition. Go to
		// Definition stays an IDE menu command: it enables itself from the pad's selection, which no context key describes.
		[Contribution]
		public static HostContribution PadCommands { get; } = HostContribution.MenuItemBuilder(typeof(TestCommandsMenuBuilder), TestsPadMenu, order: 10);
		[Contribution]
		public static HostContribution PadGotoDefinition { get; } = HostContribution.MenuCommand(typeof(GotoDefinitionCommand),
			"${res:NUnitPad.NUnitPadContent.GotoDefinitionContextMenuLabel}", TestsPadMenu, order: 40);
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
