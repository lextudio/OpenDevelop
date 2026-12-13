using System.Windows;

namespace ICSharpCode.SharpDevelop.Gui.OptionPanels
{
	/// <summary>Tools &gt; Options: the macOS deep integration (fused title bar, native menu bar and translucent window).</summary>
	public partial class MacWindowIntegrationPanel : OptionPanel
	{
		public MacWindowIntegrationPanel()
		{
			InitializeComponent();
			// The material can be chosen only while both check boxes above it are on.
			RoutedEventHandler update = (_, _) => UpdateMaterialPanel();
			foreach (var box in new[] { enableCheckBox, backdropCheckBox }) {
				box.Checked += update;
				box.Unchecked += update;
			}
			UpdateMaterialPanel();
		}

		void UpdateMaterialPanel()
		{
			materialPanel.IsEnabled = enableCheckBox.IsEnabled && enableCheckBox.IsChecked == true && backdropCheckBox.IsChecked == true;
		}

		public override void LoadOptions()
		{
			base.LoadOptions();
			if (MacWindowIntegration.IsSupported) {
				unsupportedText.Visibility = Visibility.Collapsed;
				enableCheckBox.IsChecked = MacWindowIntegration.IsEnabled;
				backdropCheckBox.IsChecked = MacWindowIntegration.IsBackdropPreferred;
				materialComboBox.SelectedValue = MacWindowIntegration.BackdropMaterial;
				nativeTextCheckBox.IsChecked = MacWindowIntegration.IsNativeTextEnabled;
			} else {
				// The setting is macOS-only; show why the check box cannot be used instead of hiding the panel.
				enableCheckBox.IsEnabled = false;
				enableCheckBox.IsChecked = false;
				backdropCheckBox.IsChecked = false;
				nativeTextCheckBox.IsEnabled = false;
				nativeTextCheckBox.IsChecked = false;
				unsupportedText.Visibility = Visibility.Visible;
			}
			UpdateMaterialPanel();
		}

		public override bool SaveOptions()
		{
			if (MacWindowIntegration.IsSupported) {
				// The material settings first: the integration's own change re-applies all of them.
				MacWindowIntegration.SetBackdropMaterial(materialComboBox.SelectedValue as string);
				MacWindowIntegration.SetBackdropEnabled(backdropCheckBox.IsChecked == true);
				MacWindowIntegration.SetEnabled(enableCheckBox.IsChecked == true);
				MacWindowIntegration.SetNativeTextEnabled(nativeTextCheckBox.IsChecked == true);
			}
			return true;
		}
	}
}
