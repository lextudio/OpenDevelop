using System;
using System.Windows;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Updates;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Commands
{
	[Contribution]
	public class AboutSharpDevelop : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.HelpMenu.About}") {
			Placements = [CommandPlacement.KnownPlacements.HelpMenu.WithInsertPosition(insertAfter: "Separator3").WithPriority(80)],
			ItemId = "About",
			Icon = "Icons.16x16.AboutIcon",
		};

		protected override void Run(IClientContext context)
		{
			var owner = Application.Current.MainWindow;
			var dialog = new Gui.AboutDialog
			{
				Owner = owner,
				WindowStartupLocation = WindowStartupLocation.CenterOwner
			};
			dialog.ShowDialog();
		}
	}

	/// <summary>
	/// User-initiated update check (doc/technotes/auto-update.md). Always force-checks
	/// (<see cref="UpdateService.CheckForUpdatesAsync"/>), unlike the silent weekly startup check
	/// in WorkbenchStartup. Results are shown in the status bar so checking does not interrupt the
	/// current work; an available update includes a Download button there.
	/// </summary>
	[Contribution]
	public class CheckForUpdates : MainThreadCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.HelpMenu.CheckForUpdates}") {
			Placements = [CommandPlacement.KnownPlacements.HelpMenu.WithInsertPosition(insertBefore: "Separator3", insertAfter: "Separator2").WithPriority(60)],
			ItemId = "CheckForUpdates",
			VisibleWhen = ActivationConstraint.ClientContext(ShellContextKey.UpdatesAvailable, "^true$"),
		};

		protected override async void Run(IClientContext context)
		{
			SD.StatusBar.SetMessage("${res:Updates.StatusBar.Checking}");

			string downloadUrl;
			try {
				downloadUrl = await UpdateService.CheckForUpdatesAsync(new UpdateSettings());
			} catch (Exception ex) {
				LoggingService.Debug("Update check failed: " + ex.Message);
				SD.StatusBar.SetMessage("${res:Updates.StatusBar.CheckFailed}", highlighted: true);
				return;
			}

			if (downloadUrl != null) {
				SD.StatusBar.SetMessage(
					"${res:Updates.StatusBar.UpdateAvailable}",
					highlighted: true,
					actionText: "${res:Updates.StatusBar.Download}",
					action: () => ShellOpener.Current.OpenLink(downloadUrl));
			} else {
				SD.StatusBar.SetMessage("${res:Updates.StatusBar.LatestVersion}");
			}
		}
	}
}
