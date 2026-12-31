using System;
using System.Diagnostics;
using ICSharpCode.AspNetCore;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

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

		// On the main thread, which the awaits below come back to.
		public override System.Threading.Tasks.Task ExecuteCommandAsync(IClientContext context, System.Threading.CancellationToken cancellationToken)
			=> System.Threading.Tasks.TaskExtensions.Unwrap(SD.MainThread.InvokeAsync(() => RunAsync(context, cancellationToken)));

		async System.Threading.Tasks.Task RunAsync(IClientContext context, System.Threading.CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			// The project the menu was opened on.
			var project = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
			if (project == null) return;
			string projectDirectory = System.IO.Path.GetDirectoryName(project.Path);
			// The scaffolding tool builds the project and is run from a shell in the project folder.
			var workspaces = Extensibility.Workspaces();
			if (!await workspaces.IsTrustedForAsync(WorkspaceCapability.ExecuteBuild, cancellationToken)
			    || !await workspaces.IsTrustedForAsync(WorkspaceCapability.LaunchTerminal, cancellationToken)) {
				await shell.ShowPromptAsync(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild), PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			try {
				if (!await AspNetCoreScaffolding.IsInstalledAsync()) {
					await shell.ShowPromptAsync(StringParser.Parse("${res:AspNetCore.Scaffolding.NotInstalled}") + "\n\n" + AspNetCoreScaffolding.InstallCommand, PromptOptions.InformationConfirm with { Title = "ASP.NET Core Scaffolding" }, cancellationToken);
					return;
				}
				ICSharpCode.SharpDevelop.Commands.SaveAllFiles.SaveAll();
				Process.Start(AspNetCoreScaffolding.CreateInteractiveTerminalCommand(projectDirectory));
			}
			catch (Exception ex) { await shell.ShowPromptAsync(StringParser.Format("${res:FileBasedApp.RunError}", "dotnet scaffold", ex.Message), PromptOptions.ErrorConfirm, cancellationToken); }
		}
	}
}
