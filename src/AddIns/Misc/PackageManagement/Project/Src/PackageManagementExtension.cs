using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.PackageManagement.Scripting;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// NuGet package management, written against OpenDevelop.Extensibility. It runs in the IDE's process: its dialogs,
	/// console pad and options panels are the IDE's own controls.
	/// </summary>
	[Contribution]
	public sealed class PackageManagementExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.PackageManagement", new Version(1, 0), "Matt Ward", "Package Management", "NuGet Package Management"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The commands that change a project apply to a writable one.</summary>
		internal static ActivationConstraint ProjectIsWritable { get; } = ActivationConstraint.ClientContext(ClientContextKey.Project.IsReadOnly, "^false$");
		internal static ActivationConstraint SolutionIsWritable { get; } = ActivationConstraint.ClientContext(ClientContextKey.Solution.IsReadOnly, "^false$");

		const string OptionsGroup = "${res:AddIns.PackageManagement.Options.Title}";

		[Contribution]
		public static HostContribution GeneralOptions { get; } = HostContribution.OptionsPanel(typeof(PackageManagementOptionsView), "${res:Dialog.Options.IDEOptions.General}", OptionsGroup);
		[Contribution]
		public static HostContribution PackageSources { get; } = HostContribution.OptionsPanel(typeof(RegisteredPackageSourcesView), "${res:AddIns.PackageManagement.Options.PackageSources}", OptionsGroup);

		[Contribution]
		public static HostContribution Console { get; } = HostContribution.Pad(typeof(PackageManagementConsolePad), "${res:AddIns.PackageManagement.ConsolePad.Title}",
			OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Bottom, icon: "PadIcons.Output", hidden: true);

		/// <summary>Installs the packages a project template names, after it created its projects.</summary>
		[Contribution]
		public static HostContribution InstallTemplatePackages { get; } = HostContribution.ProjectTemplateCommand(typeof(InstallProjectTemplatePackagesCommand),
			"/AddIns/PackageManagement/TemplateCommands/InstallPackages");

		/// <summary>Offers to install a missing NuGet package for an unresolved name.</summary>
		[Contribution]
		public static HostContribution MissingPackageActions { get; } = HostContribution.TextEditorExtension(typeof(MissingPackageContextActionsExtension), ".cs", ".vb");

		internal static Task ManagePackagesAsync() => SD.MainThread.InvokeAsync(() => new ManagePackagesCommand().Run());

		internal static Task RestorePackagesAsync() => SD.MainThread.InvokeAsync(() => new RestorePackagesCommand().Run());
	}

	/// <summary>Manage Packages for a project: its context menu, its References folder and the Project menu.</summary>
	[Contribution]
	public sealed class ManageProjectPackagesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.ManagePackages}") {
			Placements = [
				CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu,
				CommandPlacement.KnownPlacements.SolutionExplorerReferenceFolderContextMenu,
				CommandPlacement.KnownPlacements.ProjectMenu,
			],
			InsertAfter = "AddWebReference",
			InsertBefore = "AddSeparator",
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.ManagePackagesAsync();
	}

	/// <summary>Restore Packages for a project.</summary>
	[Contribution]
	public sealed class RestoreProjectPackagesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.RestorePackages}") {
			Placements = [
				CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu,
				CommandPlacement.KnownPlacements.SolutionExplorerReferenceFolderContextMenu,
				CommandPlacement.KnownPlacements.ProjectMenu,
			],
			InsertAfter = "AddWebReference",
			InsertBefore = "AddSeparator",
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.RestorePackagesAsync();
	}

	/// <summary>Manage Packages in the context menu of a project's Packages folder.</summary>
	[Contribution]
	public sealed class ManagePackagesFolderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.ManagePackages}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerPackagesFolderContextMenu],
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.ManagePackagesAsync();
	}

	/// <summary>Restore Packages in the context menu of a project's Packages folder.</summary>
	[Contribution]
	public sealed class RestorePackagesFolderCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.RestorePackages}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerPackagesFolderContextMenu],
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.RestorePackagesAsync();
	}

	/// <summary>Update, on a package reference: the package manager, showing that package's updates.</summary>
	[Contribution]
	public sealed class UpdatePackageCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:PackageManagement.Update}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerPackageReferenceContextMenu],
			InsertBefore = typeof(ManagePackageReferenceCommand).FullName,
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => UpdatePackageReferenceCommand.Run(SDExtensibilityHost.CallerOf(context)));
	}

	/// <summary>Manage Packages, on a package reference.</summary>
	[Contribution]
	public sealed class ManagePackageReferenceCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.ManagePackages}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerPackageReferenceContextMenu],
			InsertBefore = "RemoveReference",
			EnabledWhen = PackageManagementExtension.ProjectIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.ManagePackagesAsync();
	}

	/// <summary>Manage Packages for the solution.</summary>
	[Contribution]
	public sealed class ManageSolutionPackagesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.ManagePackages}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu],
			InsertAfter = "CombineAddMenu",
			InsertBefore = "AddSeparator",
			EnabledWhen = PackageManagementExtension.SolutionIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.ManagePackagesAsync();
	}

	/// <summary>Restore Packages for the solution.</summary>
	[Contribution]
	public sealed class RestoreSolutionPackagesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.PackageManagement.Menu.RestorePackages}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu],
			InsertAfter = "CombineAddMenu",
			InsertBefore = "AddSeparator",
			EnabledWhen = PackageManagementExtension.SolutionIsWritable,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> PackageManagementExtension.RestorePackagesAsync();
	}

	/// <summary>
	/// Does nothing but load PackageManagement.dll at startup: DevFlow finds the od.nuget.* actions only in assemblies already loaded when
	/// it looks for them, and this one otherwise loads when something of it is first used.
	/// </summary>
	[Contribution]
	public sealed class PackageManagementStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Package Management") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Task.CompletedTask;
	}
}
