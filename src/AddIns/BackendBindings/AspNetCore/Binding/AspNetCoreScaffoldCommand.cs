using System;
using System.Diagnostics;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>An ASP.NET Core project's context menu: Add Scaffolded Item (the dotnet scaffolding tool in a terminal).</summary>
	[Contribution]
	public sealed class AspNetCoreScaffoldCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AspNetCore.AddScaffoldedItem}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = AspNetCoreExtension.AspNetCoreProject,
			InsertAfter = "Build",
			Order = 2,
		};

		public override System.Threading.Tasks.Task ExecuteCommandAsync(IClientContext context, System.Threading.CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(Run);

		static async void Run()
		{
			var project = SD.ProjectService.CurrentProject;
			if (project == null) return;
			// The scaffolding tool builds the project and is run from a shell in the project folder.
			if (!WorkspaceTrust.Demand(TrustCapability.ExecuteBuild) || !WorkspaceTrust.Demand(TrustCapability.LaunchTerminal)) {
				SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
				return;
			}
			try {
				if (!await AspNetCoreScaffolding.IsInstalledAsync()) {
					SD.MessageService.ShowMessage("The modern .NET scaffolding tool is not installed. Install it in a terminal with:\n\n" + AspNetCoreScaffolding.InstallCommand, "ASP.NET Core Scaffolding");
					return;
				}
				ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
				Process.Start(AspNetCoreScaffolding.CreateInteractiveTerminalCommand(project.Directory));
			}
			catch (Exception ex) { SD.MessageService.ShowError("Could not start ASP.NET Core scaffolding: " + ex.Message); }
		}
	}
}
