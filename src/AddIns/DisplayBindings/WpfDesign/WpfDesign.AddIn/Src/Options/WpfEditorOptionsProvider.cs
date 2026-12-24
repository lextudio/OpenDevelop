using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.WpfDesign.AddIn.Options
{
	/// <summary>Tools &gt; Options &gt; Text Editor &gt; WPF designer.</summary>
	[Contribution]
	public sealed class WpfEditorOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("wpfDesigner",
			"${res:ICSharpCode.WpfDesign.AddIn.Options.Title}", KnownSettingCategories.TextEditor, new ExternalSetting[] {
				InProcessSettings.Boolean("enableAppXamlParsing", "${res:ICSharpCode.WpfDesign.AddIn.Options.EnableAppXamlParsing}", () => WpfEditorOptions.EnableAppXamlParsing, value => WpfEditorOptions.EnableAppXamlParsing = value),
				InProcessSettings.Boolean("sampleDataForNewLists", "${res:ICSharpCode.WpfDesign.AddIn.Options.SampleDataForNewLists}", () => WpfEditorOptions.SampleDataForNewLists, value => WpfEditorOptions.SampleDataForNewLists = value),
			});
	}
}
