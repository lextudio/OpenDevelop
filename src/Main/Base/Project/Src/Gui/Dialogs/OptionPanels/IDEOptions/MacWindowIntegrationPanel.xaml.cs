using System.Windows;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>Tools &gt; Options: the macOS deep integration (fused title bar, native menu bar and translucent window).</summary>
	public partial class MacWindowIntegrationPanel : OptionPanel
	{
		public MacWindowIntegrationPanel()
		{
			InitializeComponent();
		}

		public override void LoadOptions()
		{
			base.LoadOptions();
			if (MacWindowIntegration.IsSupported) {
				unsupportedText.Visibility = Visibility.Collapsed;
				enableCheckBox.IsChecked = MacWindowIntegration.IsEnabled;
				backdropCheckBox.IsChecked = MacWindowIntegration.IsBackdropPreferred;
			} else {
				// The setting is macOS-only; show why the check box cannot be used instead of hiding the panel.
				enableCheckBox.IsEnabled = false;
				enableCheckBox.IsChecked = false;
				backdropCheckBox.IsChecked = false;
				unsupportedText.Visibility = Visibility.Visible;
			}
		}

		public override bool SaveOptions()
		{
			if (MacWindowIntegration.IsSupported) {
				// The material setting first: the integration's own change re-applies both.
				MacWindowIntegration.SetBackdropEnabled(backdropCheckBox.IsChecked == true);
				MacWindowIntegration.SetEnabled(enableCheckBox.IsChecked == true);
			}
			return true;
		}
	}
}
