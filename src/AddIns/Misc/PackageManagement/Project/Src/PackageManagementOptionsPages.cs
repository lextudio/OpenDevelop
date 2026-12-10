using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.PackageManagement
{
	/// <summary>Tools &gt; Options &gt; Package Management &gt; General.</summary>
	[Contribution]
	public sealed class PackageManagementGeneralOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Dialog.Options.IDEOptions.General}") { Category = "${res:AddIns.PackageManagement.Options.Title}", Order = 1 };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new PackageManagementOptionsView();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}

	/// <summary>Tools &gt; Options &gt; Package Management &gt; Package Sources.</summary>
	[Contribution]
	public sealed class PackageSourcesOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:AddIns.PackageManagement.Options.PackageSources}") { Category = "${res:AddIns.PackageManagement.Options.Title}", Order = 2 };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new RegisteredPackageSourcesView();
				panel.LoadOptions();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}
}
