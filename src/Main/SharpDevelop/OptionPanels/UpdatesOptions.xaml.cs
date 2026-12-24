using System;
using ICSharpCode.Core;

using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Updates;

namespace ICSharpCode.SharpDevelop.OptionPanels
{
	partial class UpdatesOptions : OptionPanel
	{
		public UpdatesOptions()
		{
			InitializeComponent();
			IsEnabled = UpdateService.IsAvailable;
			automaticCheckBox.IsChecked = new UpdateSettings().AutomaticUpdateCheckEnabled;
		}

		public override bool SaveOptions()
		{
			new UpdateSettings().AutomaticUpdateCheckEnabled = automaticCheckBox.IsChecked == true;
			return base.SaveOptions();
		}

		async void CheckNowButton_Click(object sender, System.Windows.RoutedEventArgs e)
		{
			checkNowButton.IsEnabled = false;
			checkResultText.Text = ResourceService.GetString("UpdatesOptions.Checking");
			try {
				string downloadUrl = await UpdateService.CheckForUpdatesAsync(new UpdateSettings());
				checkResultText.Text = downloadUrl != null
					? ResourceService.GetString("UpdatesOptions.NewVersionAvailable")
					: ResourceService.GetString("UpdatesOptions.LatestVersion");
			} catch (Exception ex) {
				checkResultText.Text = ResourceService.GetString("UpdatesOptions.CheckFailed") + ex.Message;
			} finally {
				checkNowButton.IsEnabled = true;
			}
		}
	}
}
