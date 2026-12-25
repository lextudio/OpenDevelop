using ICSharpCode.ILSpyX.Settings;
using System.Xml.Linq;
using System.Composition;

using TomsToolbox.Wpf;
using ICSharpCode.ILSpy.Themes;

namespace ICSharpCode.ILSpy.Options
{
	[ExportOptionPage(Order = 20)]
	[NonShared]
	public class DisplaySettingsViewModel : ObservableObjectBase, IOptionPage
	{
		private DisplaySettings settings = new();
		private SessionSettings sessionSettings;

		public string Title => Properties.Resources.Display;

		public DisplaySettings Settings {
			get => settings;
			set => SetProperty(ref settings, value);
		}

		public SessionSettings SessionSettings {
			get => sessionSettings;
			set => SetProperty(ref sessionSettings, value);
		}

		public void Load(SettingsSnapshot snapshot)
		{
			Settings = snapshot.GetSettings<DisplaySettings>();
			SessionSettings = snapshot.GetSettings<SessionSettings>();
		}

		public void LoadDefaults()
		{
			Settings.LoadFromXml(new XElement("empty"));
#if OPOPENDEVELOP
			// The IDE's theme is ILSpy's too.
			if (ILSpyAddIn.IlSpyMainMenus.Shown)
#endif
			SessionSettings.Theme = ThemeManager.Current.DefaultTheme;
		}
	}
}
