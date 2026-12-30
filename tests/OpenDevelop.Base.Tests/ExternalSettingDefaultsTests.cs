using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Hosting;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The defaults an external setting declares, and the options page's "Reset to defaults".
public class ExternalSettingDefaultsTests
{
	[Contribution]
	public sealed class DefaultedSettings : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("defaulted", "Defaulted", null, new ExternalSetting[] {
			new ExternalSetting.Boolean("braces", "Braces") { DefaultValue = false },
			new ExternalSetting.Integer("width", "Width") { DefaultValue = 4 },
			new ExternalSetting.String("name", "Name") { DefaultValue = "given" },
			new ExternalSetting.StringArray("words", "Words") { DefaultValue = new[] { "a", "b" } },
			new ExternalSetting.String("kept", "Kept"),
		});
	}

	static string PageJson()
		=> (string)OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ExternalSettingDefaultsTests).Assembly).Root!
			.Descendants("OptionPanel").Single(p => (string)p.Attribute("id") == typeof(DefaultedSettings).FullName).Attribute("extensionSettings")!;

	[Fact]
	public void OnlyADeclaredDefaultIsDescribed()
	{
		Assert.False(new ExternalSetting.Boolean("braces", "Braces").HasDefaultValue);
		var settings = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>(PageJson())!;
		Assert.Equal(new[] { "False", "4", "given", "[\"a\",\"b\"]", null }, settings.Select(s => s.DeclaredDefault));
	}

	[UIFact]
	public async Task ResetPutsTheDefaultsIntoTheEditorsAndSavingStoresThem()
	{
		var store = new Dictionary<string, string> { ["braces"] = "True", ["width"] = "8", ["name"] = "mine", ["words"] = "[\"z\"]", ["kept"] = "own" };
		var written = new Dictionary<string, string>();
		var panel = new ExtensionSettingsPanel(PageJson(), id => store[id], changed => {
			foreach (var pair in changed)
				written[pair.Key] = pair.Value;
			return Task.FromResult(Array.Empty<string>());
		}, message => Assert.Fail(message));
		panel.LoadOptions();
		Assert.Single(panel.PageButtons);

		panel.ResetToDefaults();

		Assert.False(((CheckBox)panel.Editor("braces")).IsChecked);
		Assert.Equal("4", ((TextBox)panel.Editor("width")).Text);
		Assert.Equal("own", ((TextBox)panel.Editor("kept")).Text);
		Assert.Empty(written);
		Assert.True(await panel.SaveOptionsAsync());
		Assert.Equal(new[] { "braces", "name", "width", "words" }, written.Keys.OrderBy(k => k));
		Assert.Equal("given", written["name"]);
	}
}
