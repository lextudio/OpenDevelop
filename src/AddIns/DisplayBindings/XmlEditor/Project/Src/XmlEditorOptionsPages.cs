using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.XmlEditor
{
	/// <summary>Tools &gt; Options &gt; Text Editor &gt; XML.</summary>
	[Contribution]
	public sealed class XmlEditorOptionsProvider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("xmlEditor",
			"${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.Title}", KnownSettingCategories.TextEditor, new ExternalSetting[] {
				new ExternalSetting.Category("folding", "${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.FoldingGroupLabel}", new ExternalSetting[] {
					InProcessSettings.Boolean("showAttributesWhenFolded", "${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.ShowAttributesWhenFoldedLabel}", () => XmlEditorService.ShowAttributesWhenFolded, value => XmlEditorService.ShowAttributesWhenFolded = value),
				}),
				new ExternalSetting.Category("completion", "${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.XmlCompletionGroupLabel}", new ExternalSetting[] {
					InProcessSettings.Boolean("showSchemaAnnotation", "${res:ICSharpCode.XmlEditor.XmlEditorOptionsPanel.ShowSchemaAnnotationLabel}", () => XmlEditorService.ShowSchemaAnnotation, value => XmlEditorService.ShowSchemaAnnotation = value),
				}),
			}) { Order = 1 };
	}

	/// <summary>Tools &gt; Options &gt; Text Editor &gt; XML Schemas.</summary>
	[Contribution]
	public sealed class XmlSchemasOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:ICSharpCode.XmlEditor.XmlSchemasPanel.Title}") { ParentCategory = KnownSettingCategories.TextEditor, Order = 2 };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => {
				var panel = new XmlSchemasPanel();
				panel.LoadOptions();
				return panel;
			}, panel => panel.SaveOptions(), cancellationToken);
	}
}
