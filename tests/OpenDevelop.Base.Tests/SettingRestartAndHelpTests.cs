using System;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// RequiresRestart and HelpUri (VS's): shown under the setting on its options page.
[Collection(ProcessWideStateCollection.Name)]
public class SettingRestartAndHelpTests
{
	public static class Declarations
	{
		[Contribution]
		public static Setting<bool> Gpu { get; } = Declare();

		static Setting<bool> Declare()
		{
			var setting = Setting.Boolean("restartTests.gpu", "Use the GPU", true);
			setting.RequiresRestart = true;
			setting.HelpUri = new Uri("https://example.com/gpu");
			return setting;
		}
	}

	[Fact]
	public void Generator_CarriesRestartAndHelp()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingRestartAndHelpTests).Assembly).Root!;
		var settings = addIn.Descendants("OptionPanel").Where(e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null)
			.SelectMany(e => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)e.Attribute("extensionSettings")!)!);
		var gpu = Assert.Single(settings, s => s.Id == "restartTests.gpu");
		Assert.True(gpu.RequiresRestart);
		Assert.Equal("https://example.com/gpu", gpu.HelpUri);
		Assert.All(settings.Where(s => !s.Id.StartsWith("restartTests.", StringComparison.Ordinal)), s => Assert.Null(s.RequiresRestart));
	}

	[Xunit.UIFactAttribute]
	public void Page_ShowsTheRestartNote_AndAWebHelpLinkOnly()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("restartTests.gpu", ExtensionSettingsPanel.BooleanKind, "Use the GPU", "True") {
				RequiresRestart = true, HelpUri = "https://example.com/gpu",
			},
			new ExtensionSettingsPanel.SettingDescription("restartTests.plain", ExtensionSettingsPanel.BooleanKind, "Plain", "True") {
				HelpUri = "file:///etc/passwd",
			},
		});
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		Assert.Equal(ExtensionSettingsPanel.RestartNote, panel.RestartNoteOf("restartTests.gpu")!.Text);
		Assert.Equal(new Uri("https://example.com/gpu"), panel.HelpLink("restartTests.gpu")!.NavigateUri);
		Assert.True(System.Windows.Controls.Grid.GetRow(panel.Editor("restartTests.gpu")) < System.Windows.Controls.Grid.GetRow(panel.RestartNoteOf("restartTests.gpu")!));
		Assert.Null(panel.RestartNoteOf("restartTests.plain"));
		Assert.Null(panel.HelpLink("restartTests.plain"));
	}
}
