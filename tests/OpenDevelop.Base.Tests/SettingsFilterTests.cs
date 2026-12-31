using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// VS's SearchKeywords and Tags: the settings page's filter finds a setting by them, as by its name and description.
public class SettingsFilterTests
{
	[Contribution]
	public static Setting<bool> Fast { get; } = WithKeywords(Setting.Boolean("filterTests.fast", "Fast mode", false));

	static Setting<bool> WithKeywords(Setting<bool> setting)
	{
		setting.SearchKeywords = new[] { "speed", " " };
		setting.Tags = new[] { SettingTag.Performance };
		return setting;
	}

	[Fact]
	public void Generator_WritesTheKeywordsAndTags()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingsFilterTests).Assembly).Root!;
		var setting = addIn.Descendants("OptionPanel")
			.Select(e => (string?)e.Attribute("extensionSettings"))
			.Where(json => json != null)
			.SelectMany(json => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>(json!)!)
			.Single(s => s.Id == "filterTests.fast");
		Assert.Equal(new[] { "speed" }, setting.SearchKeywords);
		Assert.Equal(new[] { "performance" }, setting.Tags);
	}

	[Contribution]
	public sealed class Provider : ExternalSettingsProvider
	{
		public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("filterTests", "Filter tests", null, new ExternalSetting[] {
			new ExternalSetting.Boolean("wrap", "Wrap") {
				GetValue = (id, ct) => System.Threading.Tasks.Task.FromResult<ExternalSettingOperationResult<bool>>(true),
				SetValue = (value, id, ct) => System.Threading.Tasks.Task.FromResult(ExternalSettingOperationResult.Success()),
				SearchKeywords = new[] { "lines" },
				Tags = new[] { SettingTag.Accessibility },
			},
			new ExternalSetting.Category("layout", "Layout", new ExternalSetting[] {
				new ExternalSetting.Boolean("indent", "Indent") {
					GetValue = (id, ct) => System.Threading.Tasks.Task.FromResult<ExternalSettingOperationResult<bool>>(true),
					SetValue = (value, id, ct) => System.Threading.Tasks.Task.FromResult(ExternalSettingOperationResult.Success()),
				},
			}) { SearchKeywords = new[] { "whitespace" } },
		}) { Tags = new[] { SettingTag.Performance } };
	}

	public static SettingCategory Editing { get; } = new("filterTestsEditing", "Editing") { SearchKeywords = new[] { "typing" }, Tags = new[] { SettingTag.Accessibility } };

	[Contribution]
	public static Setting<bool> Smart { get; } = InEditing(Setting.Boolean("filterTests.smart", "Smart", true));

	static Setting<bool> InEditing(Setting<bool> setting)
	{
		setting.ParentCategory = Editing;
		return setting;
	}

	[Fact]
	public void Generator_WritesTheCategoryAndProviderTerms()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingsFilterTests).Assembly).Root!;
		var all = addIn.Descendants("OptionPanel").Select(e => (string?)e.Attribute("extensionSettings")).Where(json => json != null)
			.SelectMany(json => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>(json!)!).ToList();
		Assert.Equal(new[] { "typing", "accessibility" }, all.Single(s => s.Id == "filterTests.smart").CategoryTerms);
		XElement page = addIn.Descendants("OptionPanel").Single(e => (string?)e.Attribute("externalSettingsProvider") == typeof(Provider).FullName);
		var external = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!;
		var indent = external.Single(s => s.Id == "indent");
		Assert.Equal(new[] { "whitespace", "performance" }, indent.CategoryTerms);
		Assert.Equal(new[] { "performance" }, external.Single(s => s.Id == "wrap").CategoryTerms);
		Assert.Equal(new[] { true, true, true, false }, new[] { "whites", "Layout", "perf", "slow" }.Select(f => ExtensionSettingsPanel.Matches(indent, f)).ToArray());
	}

	[Fact]
	public void Generator_WritesAnExternalSettingsKeywordsAndTags()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingsFilterTests).Assembly).Root!;
		XElement page = addIn.Descendants("OptionPanel").Single(e => (string?)e.Attribute("externalSettingsProvider") == typeof(Provider).FullName);
		var setting = System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)page.Attribute("extensionSettings")!)!.Single(s => s.Id == "wrap");
		Assert.Equal(new[] { "lines" }, setting.SearchKeywords);
		Assert.Equal(new[] { "accessibility" }, setting.Tags);
	}

	[Fact]
	public void Matches_LooksAtNameIdDescriptionKeywordsAndTags()
	{
		var setting = new ExtensionSettingsPanel.SettingDescription("a.fast", ExtensionSettingsPanel.BooleanKind, "Fast mode", "False") {
			Description = "Skips checks", SearchKeywords = new[] { "speed" }, Tags = new[] { "performance" },
		};
		Assert.Equal(new[] { true, true, true, true, true, true, true, false },
			new[] { "", "  ", "FAST", "a.f", "checks", "Speed", "perf", "slow" }.Select(f => ExtensionSettingsPanel.Matches(setting, f)).ToArray());
	}

	[Fact]
	public void Matches_LooksAtATablesColumnNamesAndTags()
	{
		var table = new ExtensionSettingsPanel.SettingDescription("a.rules", ExtensionSettingsPanel.ObjectArrayKind, "Rules", "[]") {
			ItemProperties = new[] { new ExtensionSettingsPanel.SettingDescription("pattern", ExtensionSettingsPanel.StringKind, "Pattern", "") { Tags = new[] { "performance" } } },
		};
		Assert.Equal(new[] { true, true, false }, new[] { "patt", "perf", "slow" }.Select(f => ExtensionSettingsPanel.Matches(table, f)).ToArray());
	}

	[Contribution]
	public static Setting<ArraySettingItem[]> Rules { get; } = Setting.ObjectArray("filterTests.rules", "Rules",
		new ArraySettingItemProperty[] { new ArraySettingItemProperty.String("pattern", "Pattern", "") { Tags = new[] { SettingTag.Performance } } },
		System.Array.Empty<ArraySettingItem>());

	[Fact]
	public void Generator_WritesAnItemPropertysTags()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingsFilterTests).Assembly).Root!;
		var setting = addIn.Descendants("OptionPanel")
			.Select(e => (string?)e.Attribute("extensionSettings")).Where(json => json != null)
			.SelectMany(json => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>(json!)!)
			.Single(s => s.Id == "filterTests.rules");
		Assert.Equal(new[] { "performance" }, Assert.Single(setting.ItemProperties!).Tags);
	}

	[Xunit.UIFactAttribute]
	public void TheFilter_HidesTheHeadingsOfHiddenSettings()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("a.step", ExtensionSettingsPanel.BooleanKind, "Step", "False") { Category = new[] { "Stepping" } },
			new ExtensionSettingsPanel.SettingDescription("a.pause", ExtensionSettingsPanel.BooleanKind, "Pause", "False") { Category = new[] { "Exceptions" } },
		});
		var panel = new ExtensionSettingsPanel(json, _ => null!, (_, _) => { }, _ => { });
		panel.LoadOptions();
		string Headings() => string.Join(",", panel.Captions.OfType<System.Windows.Controls.TextBlock>().Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text));
		Assert.Equal("Stepping,Exceptions", Headings());
		panel.Filter = "pause";
		Assert.Equal("Exceptions", Headings());
		panel.Filter = "nothing";
		Assert.Equal("", Headings());
		panel.Filter = "";
		Assert.Equal("Stepping,Exceptions", Headings());
	}

	[Fact]
	public void TheFilter_LeavesNoGapForHiddenSettings()
		=> WpfTestChild.Run("-method", "*SettingsFilterTests.TheFilter_LeavesNoGapForHiddenSettings_Child");

	[Xunit.UIFactAttribute]
	public void TheFilter_LeavesNoGapForHiddenSettings_Child()
	{
		if (System.Environment.GetEnvironmentVariable("LIBREWPF_WPF_CHILD") != "1")
			Assert.Skip("Run only by TheFilter_LeavesNoGapForHiddenSettings in a fresh process.");
		var panel = new ExtensionSettingsPanel(System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 40).Select(i =>
			new ExtensionSettingsPanel.SettingDescription("a.s" + i, ExtensionSettingsPanel.BooleanKind, i == 39 ? "Last" : "Other", "False"))), _ => null!, (_, _) => { }, _ => { });
		panel.LoadOptions();
		panel.Filter = "last";
		// As in the Options dialog: rounded layout, and more height than the page needs.
		var host = new System.Windows.Controls.ContentControl { UseLayoutRounding = true, Content = panel.Control };
		host.Measure(new Size(500, 400));
		host.Arrange(new Rect(0, 0, 500, 400));
		host.UpdateLayout();
		var last = panel.Editor("a.s39");
		var grid = (System.Windows.Controls.Grid)last.Parent;
		Assert.True(last.ActualHeight > 0);
		Assert.All(grid.RowDefinitions.SkipLast(1), row => Assert.Equal(0, row.ActualHeight));
	}

	[Xunit.UIFactAttribute]
	public void TheFilter_HidesSettingsThatDoNotMatch_AndKeepsTheirRules()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("a.fast", ExtensionSettingsPanel.BooleanKind, "Fast mode", "False") { SearchKeywords = new[] { "speed" } },
			new ExtensionSettingsPanel.SettingDescription("a.level", ExtensionSettingsPanel.IntegerKind, "Level", "1") {
				VisibleWhen = SettingRule.Equal("a.fast", true).ToJson(),
			},
		});
		var stored = new Dictionary<string, string> { ["a.fast"] = "True" };
		var panel = new ExtensionSettingsPanel(json, id => stored.GetValueOrDefault(id)!, (id, value) => stored[id] = value, _ => { });
		panel.LoadOptions();
		bool Shown(string id) => panel.Editor(id).Visibility == Visibility.Visible;
		Assert.Equal((true, true), (Shown("a.fast"), Shown("a.level")));
		panel.Filter = "speed";
		Assert.Equal((true, false), (Shown("a.fast"), Shown("a.level")));
		panel.Filter = "lev";
		Assert.Equal((false, true), (Shown("a.fast"), Shown("a.level")));
		((System.Windows.Controls.CheckBox)panel.Editor("a.fast")).IsChecked = false; // the rule still hides it
		Assert.False(Shown("a.level"));
		panel.Filter = "";
		Assert.Equal((true, false), (Shown("a.fast"), Shown("a.level")));
	}
}
