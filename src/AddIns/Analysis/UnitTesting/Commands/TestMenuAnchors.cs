using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// The commands for the selected tests (<see cref="CommandPlacement.KnownPlacements.UnitTestsContextMenu"/>), which this
	/// and other extensions place there, shown in the Unit Tests pad's own context menu.
	/// </summary>
	[Contribution]
	public sealed class TestCommandsAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Selected tests") {
			Placements = [UnitTestingExtension.TestsPadMenu],
			Order = 10,
		};

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
			=> [DynamicMenuItem.CommandsAt(CommandPlacement.KnownPlacements.UnitTestsContextMenu)];
	}

	/// <summary>
	/// The Unit Tests submenu of a code entity's context menu, holding the commands for the selected tests; only for an
	/// entity that has tests.
	/// </summary>
	[Contribution]
	public sealed class EntityTestsAnchor : DynamicCommandAnchor
	{
		public override DynamicCommandAnchorConfiguration CommandConfiguration => new("Unit tests of an entity") {
			Placements = [CommandPlacement.KnownPlacements.EntityContextMenu.WithInsertPosition(insertBefore: "MenuBuilder")],
		};

		ITestService testService;

		public override async Task InitializeAsync(CancellationToken cancellationToken)
		{
			await base.InitializeAsync(cancellationToken).ConfigureAwait(false);
			testService = await Extensibility.Services().GetServiceAsync<ITestService>(cancellationToken).ConfigureAwait(false);
		}

		protected override IReadOnlyList<DynamicMenuItem> CreateMenuItems(IClientContext context)
		{
			if (testService == null || !TestableCondition.GetTests(testService.OpenSolution, SDExtensibilityHost.CallerOf(context)).Any())
				return [];
			return [new DynamicSubmenu("${res:ICSharpCode.NUnitPad.NUnitPadContent.PadName}",
				[DynamicMenuItem.CommandsAt(CommandPlacement.KnownPlacements.UnitTestsContextMenu)]) { Icon = "PadIcons.NUnitTest" }];
		}
	}
}
