// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	// EditProjectFile moved to Src/Project/Commands/EditProjectFile.cs: it has no dependency
	// on this legacy pad's types, unlike its neighbors below, so it can be compiled even
	// though this whole file is excluded from the MVP build.

	// The four commands below used to operate on the old WinForms/ExtTreeView
	// AbstractProjectBrowserTreeNode/ProjectBrowserPad.Instance API (out of MVP scope). They now
	// go through ProjectBrowserPad's reflection bridge (Src/Gui/Pads/Stubs/ProjectBrowserPadStub.cs)
	// into the modern WPF Project Browser's IProjectBrowserController, which already implements
	// all four operations (ShowPropertiesForNode/ToggleShowAll/IsShowAllFilesEnabled/CollapseAll) -
	// see ProjectBrowserControllerBase.cs and ProjectBrowserViewModel.cs.

	[Contribution]
	public class ShowPropertiesForNode : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FormatMenu.ShowProperties}") {
			Placements = [
				CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu.WithInsertPosition(insertBefore: "Refresh", insertAfter: "PropertiesSeparator").WithPriority(90),
				CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertBefore: "OpenItems", insertAfter: "PropertiesSeparator").WithPriority(70),
				CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu.WithInsertPosition(insertBefore: "OpenItems", insertAfter: "AddSeparator").WithPriority(40).WithVisibleWhen(!ShellContextKey.Has(ShellContextKey.OwnerState, "Missing")),
				ShellPlacements.ProjectBrowserContextMenuReferenceNode.WithInsertPosition(insertBefore: "OpenProjectReference", insertAfter: "RemoveSeparator").WithPriority(20),
			],
			ItemId = "Properties",
			Icon = "Icons.16x16.PropertiesIcon",
		};

		protected override void Run(IClientContext context)
		{
			ProjectBrowserPad.ShowPropertiesForSelectedNode();
		}
	}
}
