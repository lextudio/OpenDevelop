using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// ArraySettingItemPropertyRule (VS's): an item property's EnabledWhen, read over the same item's values and the page's settings.
[Collection(ProcessWideStateCollection.Name)]
public class ItemPropertyRuleTests
{
	public static class Declarations
	{
		[Contribution]
		public static Setting<ArraySettingItem[]> Servers { get; } = Setting.ObjectArray("itemRuleTests.servers", "Servers",
			new ArraySettingItemProperty[] {
				new ArraySettingItemProperty.Boolean("secure", "Secure", false),
				new ArraySettingItemProperty.String("certificate", "Certificate", "") {
					EnabledWhen = ArraySettingItemPropertyRule.Equal("secure", true) & ArraySettingItemPropertyRule.Equal("itemRuleTests.allow", true),
					Messages = new[] { new ArraySettingItemPropertyMessage("%ItemRuleTests.Needed%") { Severity = SettingMessageSeverity.Warning, VisibleWhen = ArraySettingItemPropertyRule.Equal("secure", true) } },
				},
			},
			Array.Empty<ArraySettingItem>());
	}

	[Fact]
	public void Rule_CombinesAndRoundTrips_ReadingItemAndSettingValues()
	{
		var rule = ArraySettingItemPropertyRule.Equal("secure", true) | ArraySettingItemPropertyRule.NotEqual("my.level", 3);
		var values = new Dictionary<string, string?> { ["secure"] = "False", ["my.level"] = "3" };
		Assert.False(rule.Evaluate(id => values.GetValueOrDefault(id), _ => null));
		values["secure"] = "True";
		Assert.True(ArraySettingItemPropertyRule.FromJson(rule.ToJson()).Evaluate(id => values.GetValueOrDefault(id), _ => null));
		Assert.Throws<ArgumentException>(() => ArraySettingItemPropertyRule.And());
	}

	[Fact]
	public void Generator_CarriesTheItemPropertyRule()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(ItemPropertyRuleTests).Assembly).Root!;
		var servers = addIn.Descendants("OptionPanel").Where(e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null)
			.SelectMany(e => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)e.Attribute("extensionSettings")!)!)
			.Single(s => s.Id == "itemRuleTests.servers");
		Assert.Null(servers.ItemProperties![0].EnabledWhen);
		Assert.Equal(Declarations.Servers.ItemProperties![1].EnabledWhen!.ToJson(), servers.ItemProperties[1].EnabledWhen);
		var message = Assert.Single(servers.ItemProperties[1].Messages!);
		Assert.Equal(("${res:ItemRuleTests.Needed}", "warning", ArraySettingItemPropertyRule.Equal("secure", true).ToJson()), (message.Text, message.Severity, message.VisibleWhen));
	}

	[Xunit.UIFactAttribute]
	public void Page_LocksTheCell_WhileTheRowsRuleFails()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("t.allow", ExtensionSettingsPanel.BooleanKind, "Allow", "True"),
			new ExtensionSettingsPanel.SettingDescription("t.servers", ExtensionSettingsPanel.ObjectArrayKind, "Servers", "[]") {
				ItemProperties = new[] {
					new ExtensionSettingsPanel.SettingDescription("secure", ExtensionSettingsPanel.BooleanKind, "Secure", "False"),
					new ExtensionSettingsPanel.SettingDescription("certificate", ExtensionSettingsPanel.StringKind, "Certificate", "") {
						EnabledWhen = (ArraySettingItemPropertyRule.Equal("secure", true) & ArraySettingItemPropertyRule.Equal("t.allow", true)).ToJson(),
						Messages = new[] {
							new ExtensionSettingsPanel.SettingMessageDescription("Needs a file.", "info", ArraySettingItemPropertyRule.Equal("secure", true).ToJson()),
							new ExtensionSettingsPanel.SettingMessageDescription("Always.", "info", null),
						},
					},
				},
			},
		});
		var stored = new Dictionary<string, string> { ["t.servers"] = """[{"secure":true,"certificate":"a"},{"secure":false,"certificate":""}]""" };
		var panel = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id), (_, _) => { }, _ => { });
		panel.LoadOptions();
		Assert.True(panel.ItemPropertyEnabled("t.servers", 0, "certificate"));
		Assert.False(panel.ItemPropertyEnabled("t.servers", 1, "certificate"));
		Assert.True(panel.ItemPropertyEnabled("t.servers", 1, "secure"));
		Assert.Equal(new[] { "Needs a file.", "Always." }, panel.ItemPropertyMessages("t.servers", 0, "certificate"));
		Assert.Equal(new[] { "Always." }, panel.ItemPropertyMessages("t.servers", 1, "certificate"));
		// The table's tooltip follows the current cell, and a cell of a property without notes clears it.
		var grid = (System.Windows.Controls.DataGrid)panel.Editor("t.servers");
		var view = (System.Data.DataView)grid.ItemsSource;
		grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(view[0], grid.Columns[1]);
		Assert.Equal("Needs a file." + Environment.NewLine + "Always.", grid.ToolTip);
		grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(view[0], grid.Columns[0]);
		Assert.Null(grid.ToolTip);
		grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(view[1], grid.Columns[1]);
		Assert.Equal("Always.", grid.ToolTip);
		((System.Windows.Controls.CheckBox)panel.Editor("t.allow")).IsChecked = false;
		Assert.False(panel.ItemPropertyEnabled("t.servers", 0, "certificate"));
	}
}
