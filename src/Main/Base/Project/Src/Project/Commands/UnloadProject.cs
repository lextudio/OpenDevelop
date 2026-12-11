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

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Project.Commands
{
	[Contribution]
	public class UnloadProject : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.UnloadProject}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithInsertPosition(insertAfter: "Separator3").WithPriority(1110)],
			ItemId = "UnloadProject",
			EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "LoadedProject"),
		};

		protected override void Run(IClientContext context)
		{
			var project = SD.ProjectService.CurrentProject;
			if (project != null)
				SD.ProjectService.UnloadProject(project);
		}
	}

	[Contribution]
	public class ReloadProject : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ProjectComponent.ContextMenu.ReloadProject}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu.WithPriority(1120)],
			ItemId = "ReloadProject",
			EnabledWhen = ShellContextKey.Has(ShellContextKey.OwnerState, "UnavailableProject"),
		};

		protected override void Run(IClientContext context)
		{
			var project = SD.ProjectService.CurrentProject;
			if (project != null)
				SD.ProjectService.ReloadProject(project);
		}
	}
}
