using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.UnitTesting
{
	/// <summary>
	/// The commands for the selected tests (<see cref="CommandPlacement.KnownPlacements.UnitTestsContextMenu"/>), which this
	/// and other extensions place there, built into the Unit Tests pad's own context menu.
	/// </summary>
	public sealed class TestCommandsMenuBuilder : IMenuItemBuilder
	{
		public IEnumerable<object> BuildItems(Codon codon, object parameter)
			=> MenuService.CreateMenuItems(null, parameter, CommandPlacement.KnownPlacements.UnitTestsContextMenu.AddInTreePath).Cast<object>();
	}

	/// <summary>
	/// The Unit Tests submenu of a code entity's context menu, holding the commands for the selected tests; only for an
	/// entity that has tests.
	/// </summary>
	public sealed class TestEntityMenuBuilder : IMenuItemBuilder
	{
		public IEnumerable<object> BuildItems(Codon codon, object parameter)
		{
			ITestService testService = SD.GetService<ITestService>();
			if (testService == null || !TestableCondition.GetTests(testService.OpenSolution, parameter).Any())
				return Enumerable.Empty<object>();
			var menu = new System.Windows.Controls.MenuItem {
				Header = MenuService.ConvertLabel(StringParser.Parse("${res:ICSharpCode.NUnitPad.NUnitPadContent.PadName}")),
				Icon = new System.Windows.Controls.Image { Source = PresentationResourceService.GetBitmapSource("PadIcons.NUnitTest"), Height = 16 },
				ItemsSource = MenuService.CreateMenuItems(null, parameter, CommandPlacement.KnownPlacements.UnitTestsContextMenu.AddInTreePath),
			};
			return new object[] { menu };
		}
	}
}
