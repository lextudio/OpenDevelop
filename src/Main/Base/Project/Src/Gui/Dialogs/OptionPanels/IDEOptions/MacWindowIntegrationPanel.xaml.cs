using System.Windows;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>Tools &gt; Options: the macOS deep integration (fused title bar and native menu bar).</summary>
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
			} else {
				// The setting is macOS-only; show why the check box cannot be used instead of hiding the panel.
				enableCheckBox.IsEnabled = false;
				enableCheckBox.IsChecked = false;
				unsupportedText.Visibility = Visibility.Visible;
			}
		}

		public override bool SaveOptions()
		{
			if (MacWindowIntegration.IsSupported)
				MacWindowIntegration.SetEnabled(enableCheckBox.IsChecked == true);
			return true;
		}
	}
}
