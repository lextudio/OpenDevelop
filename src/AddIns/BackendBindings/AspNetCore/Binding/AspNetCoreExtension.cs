using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.AspNetCore.AddIn
{
	/// <summary>
	/// launchSettings.json-aware run and debug support for ASP.NET Core projects, Razor editing and publishing, written
	/// against OpenDevelop.Extensibility. It runs in the IDE's process: its project behavior and project options panel are
	/// classes of the IDE's own model (<see cref="HostContribution"/>).
	/// </summary>
	[Contribution]
	public sealed class AspNetCoreExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AspNetCore", new Version(1, 0), "LeXtudio", "ASP.NET Core",
				"Adds launchSettings.json-aware run/debug support for ASP.NET Core projects"),
			RequiresInProcessHosting = true,
		};

		/// <summary>An SDK-style web project: the Web SDK, or a reference to an ASP.NET Core package.</summary>
		internal static ActivationConstraint AspNetCoreProject { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Project.Sdks, @"(^|;)Microsoft\.NET\.Sdk\.Web")
			| ActivationConstraint.ClientContext(ClientContextKey.Project.PackageReferences, @"(^|;)Microsoft\.AspNetCore\.");

		/// <summary>Runs and debugs ASP.NET Core projects from their launch profile.</summary>
		[Contribution]
		public static HostContribution Behavior { get; } = HostContribution.ProjectBehavior(typeof(AspNetCoreProjectBehavior), AspNetCoreProject);

		/// <summary>Project Options &gt; Launch: the launch profile.</summary>
		[Contribution]
		public static HostContribution LaunchOptions { get; } = HostContribution.ProjectOptionsPanel(typeof(AspNetCoreLaunchOptionsPanel), "${res:AspNetCore.LaunchOptions.PanelName}", AspNetCoreProject);

		/// <summary>Razor files: highlighted, and in the file dialogs.</summary>
		[Contribution]
		public static FileType RazorFiles { get; } = new("AspNetCore.Razor", "Razor Files", ".razor", ".cshtml") {
		};
	}

	/// <summary>
	/// Registers the Razor language service and its OpenLens providers at startup; loading the assembly also lets DevFlow
	/// find the <c>od.aspnetcore.*</c> actions.
	/// </summary>
	[Contribution]
	public sealed class AspNetCoreStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Start ASP.NET Core support") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var languages = Extensibility.Languages();
			await languages.ShowLanguageServiceLensesAsync("Razor", ".razor", cancellationToken);
			await languages.ShowLanguageServiceLensesAsync("RazorPages", ".cshtml", cancellationToken);
			await RegisterRazorLanguageServiceCommand.RegisterAsync(Extensibility, cancellationToken);
		}
	}
}
