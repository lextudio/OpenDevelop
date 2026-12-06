using System.Linq;
using System.Threading;
using System.Xml.Linq;
using ICSharpCode.SettingsEditor;
using OpenDevelop.Extensibility.Build;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The Settings editor ported to OpenDevelop.Extensibility: its document model, generator, app.config update and manifest.
public sealed class SettingsEditorExtensionTests
{
	const string SettingsXml = """
		<?xml version="1.0" encoding="utf-8"?>
		<SettingsFile xmlns="http://schemas.microsoft.com/VisualStudio/2004/01/settings" CurrentProfile="(Default)" GeneratedClassNamespace="My.App.Properties" GeneratedClassName="Settings">
		  <Profiles />
		  <Settings>
		    <Setting Name="Greeting" Type="System.String" Scope="User">
		      <Value Profile="(Default)">Hello</Value>
		    </Setting>
		    <Setting Name="Limit" Type="System.Int32" Scope="Application">
		      <Value Profile="(Default)">7</Value>
		    </Setting>
		  </Settings>
		</SettingsFile>
		""";

	[Fact]
	public async Task Model_ShowsTheSettings_AndWritesEditsBackAsText()
	{
		var model = new SettingsEditorModel { Text = SettingsXml };
		Assert.Equal("", model.Error);
		Assert.Equal(new[] { ("Greeting", "string", "User", "Hello"), ("Limit", "int", "Application", "7") },
			model.Settings.Select(s => (s.Name, s.Type, s.Scope, s.Value)).ToArray());
		Assert.Same(model.Settings[0], model.SelectedSetting);

		model.Settings[1].Value = "42";
		Assert.Contains("<Value Profile=\"(Default)\">42</Value>", model.Text);
		Assert.Contains("GeneratedClassNamespace=\"My.App.Properties\"", model.Text);

		// A value its type cannot read is refused, and the text keeps the last good one.
		model.Settings[1].Value = "many";
		Assert.NotEqual("", model.Settings[1].Error);
		Assert.Contains("<Value Profile=\"(Default)\">42</Value>", model.Text);

		await model.AddSetting.ExecuteAsync(null, CancellationToken.None);
		Assert.Equal(3, model.Settings.Count);
		Assert.Equal("Setting1", model.SelectedSetting.Name);
		Assert.Contains("Name=\"Setting1\"", model.Text);
		await model.RemoveSetting.ExecuteAsync(null, CancellationToken.None);
		Assert.Equal(2, model.Settings.Count);
		Assert.DoesNotContain("Setting1", model.Text);

		// Text the IDE loads again replaces the rows.
		model.Text = SettingsXml;
		Assert.Equal("7", model.Settings[1].Value);
		model.Text = "not xml";
		Assert.Empty(model.Settings);
		Assert.StartsWith("Not a settings file", model.Error);
	}

	[Fact]
	public async Task CustomTools_GenerateTheSettingsClass_InTheProjectsLanguage()
	{
		var csharp = await new SettingsSingleFileGenerator().GenerateAsync(
			new CustomToolInput("/p/Settings.settings", SettingsXml, "P.Default", "C#", ".cs"), CancellationToken.None);
		Assert.Equal(".Designer.cs", csharp.FileNameSuffix);
		Assert.Contains("namespace My.App.Properties", csharp.Text);
		Assert.Contains("internal sealed partial class Settings : global::System.Configuration.ApplicationSettingsBase", csharp.Text);
		Assert.Contains("public string Greeting", csharp.Text);
		Assert.Contains("public int Limit", csharp.Text);

		// The item's own CustomToolNamespace replaces the file's namespace; a public class from the public tool.
		var vb = await new PublicSettingsSingleFileGenerator().GenerateAsync(
			new CustomToolInput("/p/Settings.settings", SettingsXml, "Custom.Ns", "VB", "") { CustomToolNamespace = "Custom.Ns" }, CancellationToken.None);
		Assert.Equal(".Designer.vb", vb.FileNameSuffix);
		Assert.Contains("Namespace Custom.Ns", vb.Text);
		Assert.Matches(@"(?m)^\s*(Partial )?Public NotInheritable (Partial )?Class Settings\b", vb.Text);
	}

	[Fact]
	public void AppConfig_GetsTheSectionsAndValues()
	{
		var document = new ICSharpCode.SettingsEditor.SettingsDocument(
			System.Xml.Linq.XDocument.Parse(SettingsXml).ToXmlElement(), SettingsTypes.Instance);
		XDocument config = XDocument.Parse(AppConfigUpdater.EmptyAppConfig, LoadOptions.PreserveWhitespace);
		AppConfigUpdater.Update(config, document, document.Entries);
		string text = config.ToString();
		Assert.Contains("<section name=\"My.App.Properties.Settings\" type=\"System.Configuration.ClientSettingsSection", text);
		Assert.Contains("<userSettings>", text);
		Assert.Contains("<applicationSettings>", text);
		Assert.Contains("<setting name=\"Greeting\" serializeAs=\"String\">", text);
		Assert.Contains("<value>7</value>", text);
	}

	[Fact]
	public void Manifest_ContributesTheEditorToolsFileTypeAndTemplate()
	{
		XElement addIn = AddInManifestGenerator.Generate(typeof(SettingsExtension).Assembly).Root!;
		XElement Path(string name) => Assert.Single(addIn.Elements("Path"), p => (string?)p.Attribute("name") == name);
		Assert.Equal(typeof(SettingsDocumentEditor).FullName,
			(string?)Assert.Single(Path(AddInManifestGenerator.DisplayBindingsPath).Elements()).Attribute("class"));
		var tools = Path(AddInManifestGenerator.CustomToolsPath).Elements().ToDictionary(e => (string)e.Attribute("id")!, e => (string?)e.Attribute("defaultForNewFiles"));
		Assert.Equal("true", tools["SettingsSingleFileGenerator"]);
		Assert.Null(tools["PublicSettingsSingleFileGenerator"]);
		Assert.Equal("Templates", (string?)Assert.Single(Path(AddInManifestGenerator.TemplatesPath).Elements()).Attribute("path"));
		Assert.Equal("*.settings", (string?)Assert.Single(Path(AddInManifestGenerator.FileFilterPath).Elements()).Attribute("extensions"));
		Assert.True(System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(SettingsExtension).Assembly.Location)!,
			"Templates", "Settings", ".template.config", "template.json")));
	}
}

static class XmlConversion
{
	public static System.Xml.XmlElement ToXmlElement(this XDocument document)
	{
		var xml = new System.Xml.XmlDocument();
		xml.LoadXml(document.ToString());
		return xml.DocumentElement!;
	}
}
