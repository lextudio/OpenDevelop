#nullable enable
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Publishing;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Publishing
{
	/// <summary>
	/// The publish wizard. The formats come from providers, also of other add-ins (<see cref="IPublishProvider"/>); this add-in has
	/// Windows, Linux, Android and the browser, the debugger add-in has Apple's systems, whose accounts and certificates it manages.
	/// </summary>
	[Contribution]
	public sealed class PublishingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.Publishing", new Version(1, 0), "LeXtudio", "Publishing",
				"Makes of a project what users can install: packages for desktops, Android and the web"),
			RequiresInProcessHosting = true,
		};
	}

	[Contribution]
	public sealed class RegisterPublishProviderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Register the publish formats") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			PublishProviders.Register(new DotNetPublishProvider());
			return Task.CompletedTask;
		}
	}

	/// <summary>The menu of a project with a program: Publish...</summary>
	[Contribution]
	public sealed class PublishProjectCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:Publishing.Command}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = ActivationConstraint.ActiveProjectBuildProperty("OutputType", "^(?i)(Win)?Exe$")
				& (ActivationConstraint.ClientContext(ClientContextKey.Project.TargetFrameworks, @"(^|;)net\d+\.\d+-(desktop|android|browser)")
					| ActivationConstraint.ActiveProjectBuildProperty("IsOpenAvalonDesktop", "^(?i)true$")
					| ActivationConstraint.ActiveProjectBuildProperty("OutputType", "^(?i)WinExe$") & ActivationConstraint.ClientContext(ClientContextKey.Project.TargetFrameworks, @"(^|;)net\d+\.\d+(;|$)")),
			InsertAfter = "Clean project",
			InsertBefore = "CombineBuildGroupSeparator",
			Order = 1,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var active = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
			await SD.MainThread.InvokeAsync(() => {
				if (active == null || SD.ProjectService.CurrentSolution?.Projects.OfType<MSBuildBasedProject>().FirstOrDefault(project => FileUtility.IsEqualFileName(project.FileName, active.Path)) is not { } project)
					return;
				// Publishing builds: it runs the project's own targets
				if (!WorkspaceTrust.IsAllowed(TrustCapability.ExecuteBuild)) {
					SD.MessageService.ShowWarning(WorkspaceTrust.DescribeDenial(TrustCapability.ExecuteBuild));
					return;
				}
				var formats = PublishProviders.GetFormats(project);
				if (formats.Count == 0) {
					SD.MessageService.ShowMessage("${res:Publishing.Error.NoFormat}");
					return;
				}
				new PublishWindow(project, formats) { Owner = SD.Workbench.MainWindow }.ShowDialog();
			});
		}
	}
}
