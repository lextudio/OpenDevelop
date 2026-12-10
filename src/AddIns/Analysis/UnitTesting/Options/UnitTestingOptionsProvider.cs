using System;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.UnitTesting
{
	/// <summary>Tools &gt; Options &gt; Tools &gt; Unit Tests.</summary>
	[Contribution]
	public sealed class UnitTestingOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("unitTesting",
			"${res:ICSharpCode.NUnitPad.NUnitPadContent.PadName}", KnownSettingCategories.Tools, new ExternalSetting[] {
				InProcessSettings.Boolean("labels", "${res:ICSharpCode.UnitTesting.OptionsPanel.LabelEachTest}", () => Options.Labels, value => Options.Labels = value),
				InProcessSettings.Boolean("showLogo", "${res:ICSharpCode.UnitTesting.OptionsPanel.ShowLogo}", () => !Options.NoLogo, value => Options.NoLogo = !value),
				InProcessSettings.Boolean("showProgress", "${res:ICSharpCode.UnitTesting.OptionsPanel.ShowProgress}", () => !Options.NoDots, value => Options.NoDots = !value),
				InProcessSettings.Boolean("shadowCopy", "${res:ICSharpCode.UnitTesting.OptionsPanel.ShadowCopy}", () => !Options.NoShadow, value => Options.NoShadow = !value),
				InProcessSettings.Boolean("separateThread", "${res:ICSharpCode.UnitTesting.OptionsPanel.Thread}", () => !Options.NoThread, value => Options.NoThread = !value),
				InProcessSettings.Boolean("createXmlOutputFile", "${res:ICSharpCode.UnitTesting.OptionsPanel.CreateXmlOutputFile}", () => Options.CreateXmlOutputFile, value => Options.CreateXmlOutputFile = value),
			});

		static UnitTestingOptions Options => UnitTestingOptions.Instance;
	}
}
