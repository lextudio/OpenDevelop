using System;
using System.Diagnostics;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.AspNetCore.AddIn
{
	public sealed class AspNetCoreScaffoldCommand : AbstractMenuCommand
	{
		public override async void Run()
		{
			var project = ProjectService.CurrentProject;
			if (project == null) return;
			// The scaffolding tool builds the project and is run from a shell in the project folder.
			if (!WorkspaceTrust.Demand(TrustCapability.ExecuteBuild) || !WorkspaceTrust.Demand(TrustCapability.LaunchTerminal)) {
				MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
				return;
			}
			try {
				if (!await AspNetCoreScaffolding.IsInstalledAsync()) {
					MessageService.ShowMessage("The modern .NET scaffolding tool is not installed. Install it in a terminal with:\n\n" + AspNetCoreScaffolding.InstallCommand, "ASP.NET Core Scaffolding");
					return;
				}
				ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
				Process.Start(AspNetCoreScaffolding.CreateInteractiveTerminalCommand(project.Directory));
			}
			catch (Exception ex) { MessageService.ShowError("Could not start ASP.NET Core scaffolding: " + ex.Message); }
		}
	}
}
