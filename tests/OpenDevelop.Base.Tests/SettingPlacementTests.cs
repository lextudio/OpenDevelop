using System;
using System.Linq;
using System.Windows.Controls;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace OpenDevelop.Base.Tests;

// Setting.Placements (VS's): further categories show the setting; here, a link to its editor under their headings.
public class SettingPlacementTests
{
	static readonly SettingCategory Root = new("placementTests", "Placement tests");
	static readonly SettingCategory Fonts = new("fonts", "Fonts", Root);
	static readonly SettingCategory Colors = new("colors", "Colors", Root);

	public static class Declarations
	{
		[Contribution]
		public static Setting<int> Size { get; } = With(Setting.Integer("placementTests.size", "Size", 12), s => {
			s.ParentCategory = Fonts;
			s.Placements = new[] { new SettingPlacement(Colors), new SettingPlacement("placementTests.unknown") };
		});

		[Contribution]
		public static Setting<bool> Dark { get; } = With(Setting.Boolean("placementTests.dark", "Dark", false), s => s.ParentCategory = Colors);
	}

	static T With<T>(T setting, Action<T> configure) { configure(setting); return setting; }

	[Fact]
	public void Generator_WritesThePlacementsCategoryPaths_AndDropsUnknownOnes()
	{
		XElement addIn = OpenDevelop.Extensibility.Build.AddInManifestGenerator.Generate(typeof(SettingPlacementTests).Assembly).Root!;
		var settings = addIn.Descendants("OptionPanel").Where(e => e.Attribute("extensionSettings") != null && e.Attribute("externalSettingsProvider") == null)
			.SelectMany(e => System.Text.Json.JsonSerializer.Deserialize<ExtensionSettingsPanel.SettingDescription[]>((string)e.Attribute("extensionSettings")!)!);
		var size = Assert.Single(settings, s => s.Id == "placementTests.size");
		var path = Assert.Single(size.Placements!);
		Assert.Equal(new[] { "Placement tests", "Colors" }, path);
		Assert.Null(Assert.Single(settings, s => s.Id == "placementTests.dark").Placements);
	}

	[Xunit.UIFactAttribute]
	public void Page_LinksThePlacedSetting_UnderTheOtherHeading_AndFollowsItsVisibility()
	{
		string json = System.Text.Json.JsonSerializer.Serialize(new[] {
			new ExtensionSettingsPanel.SettingDescription("size", ExtensionSettingsPanel.IntegerKind, "Size", "12") {
				Category = new[] { "Placement tests", "Fonts" }, Placements = new[] { new[] { "Placement tests", "Colors" } },
			},
			new ExtensionSettingsPanel.SettingDescription("dark", ExtensionSettingsPanel.BooleanKind, "Dark", "False") {
				Category = new[] { "Placement tests", "Colors" },
			},
		});
		var panel = new ExtensionSettingsPanel(json, _ => null, (_, _) => { }, _ => { });
		panel.LoadOptions();
		var link = Assert.Single(panel.PlacementLinks("size"));
		int Row(System.Windows.UIElement e) => Grid.GetRow(e);
		Assert.True(Row(link) > Row(panel.Editor("size")));
		Assert.True(Row(link) < Row(panel.Editor("dark")));
		Assert.Empty(panel.PlacementLinks("dark"));

		panel.Filter = "dark";
		Assert.Equal(System.Windows.Visibility.Collapsed, link.Visibility);
		panel.Filter = "";
		Assert.Equal(System.Windows.Visibility.Visible, link.Visibility);
	}
}
