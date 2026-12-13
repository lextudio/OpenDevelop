using System.Text.Json.Nodes;
using ICSharpCode.AvalonEdit.AddIn;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class CustomSyntaxThemesTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-syntax-themes-" + Guid.NewGuid().ToString("N"));

	public CustomSyntaxThemesTests() => CustomSyntaxThemes.Directory = directory;

	public void Dispose()
	{
		if (Directory.Exists(directory))
			Directory.Delete(directory, recursive: true);
	}

	static JsonObject Rule(string scope, string foreground, string? fontStyle = null)
	{
		var settings = new JsonObject { ["foreground"] = foreground };
		if (fontStyle != null)
			settings["fontStyle"] = fontStyle;
		return new JsonObject { ["scope"] = scope, ["settings"] = settings };
	}

	static (string Foreground, string Style) Colour(TextMateSharp.Themes.IRawTheme raw, string scope)
	{
		var registry = new Registry(new RegistryOptions(ThemeName.LightPlus));
		registry.SetTheme(raw);
		var theme = registry.GetTheme();
		var rule = theme.Match(new List<string> { scope }).Last();
		return (theme.GetColor(rule.foreground), rule.fontStyle.ToString());
	}

	// DarkPlus includes dark_vs; TextMateSharp would resolve only that one level and let it beat the custom rules, so
	// Flatten merges the chain itself: deepest theme first, the custom rules last.
	[Fact]
	public void Flatten_OverrideWinsOnAnEqualScope_AndInheritedDarkVsRulesSurvive()
	{
		var custom = new CustomSyntaxTheme("t", "Mine", nameof(ThemeName.DarkPlus), dark: true,
			new JsonArray(Rule("keyword.control", "#00FF00", "bold"), Rule("comment", "#FF00FF")),
			new JsonObject { ["editor.background"] = "#101010" });
		var flattened = CustomSyntaxThemes.Flatten(custom, out ThemeName baseTheme);
		Assert.Equal(ThemeName.DarkPlus, baseTheme);
		Assert.Null(flattened["include"]);
		Assert.Equal("#101010", (string?)flattened["colors"]!["editor.background"]);
		Assert.NotNull(flattened["colors"]!["editor.foreground"]); // dark_vs's, kept under the override

		var raw = CustomSyntaxThemes.ToRawTheme(flattened);
		Assert.Equal(("#00FF00", "Bold"), Colour(raw, "keyword.control")); // dark_plus also sets keyword.control
		Assert.Equal("#FF00FF", Colour(raw, "comment").Foreground);
		Assert.Equal("#CE9178", Colour(raw, "string").Foreground); // only in dark_vs
		Assert.Equal("#B5CEA8", Colour(raw, "constant.numeric").Foreground); // only in dark_vs
		Assert.Equal("#4EC9B0", Colour(raw, "entity.name.type").Foreground); // dark_plus
	}

	[Theory]
	[InlineData("NoSuchTheme", true, ThemeName.DarkPlus)]
	[InlineData("", false, ThemeName.LightPlus)]
	public void Flatten_FallsBackToTheSideDefault_ForAnUnknownBase(string baseName, bool dark, ThemeName expected)
	{
		var custom = new CustomSyntaxTheme("t", "Mine", baseName, dark, new JsonArray(), new JsonObject());
		Assert.NotNull(CustomSyntaxThemes.Flatten(custom, out ThemeName baseTheme)["tokenColors"]);
		Assert.Equal(expected, baseTheme);
	}

	[Fact]
	public void EveryBuiltInTheme_HasItsResourceFile()
	{
		foreach (ThemeName theme in Enum.GetValues<ThemeName>())
			Assert.True(CustomSyntaxThemes.HasBuiltInFile(theme), theme + " has no theme file");
	}

	[Fact]
	public void Create_NeverReplaces_RenameKeepsTheId_DeleteRemoves()
	{
		int changes = 0;
		EventHandler counted = (s, e) => changes++;
		CustomSyntaxThemes.Changed += counted;
		try {
			var first = CustomSyntaxThemes.Create("My VS Colours", "DarkPlus", true, new JsonArray(Rule("comment", "#123456")), new JsonObject());
			var second = CustomSyntaxThemes.Create("My VS Colours", "DarkPlus", true, new JsonArray(), new JsonObject());
			Assert.Equal(("my-vs-colours", "my-vs-colours-2"), (first.Id, second.Id));
			Assert.Equal("custom:my-vs-colours", first.OptionValue);
			Assert.Equal(2, CustomSyntaxThemes.List(dark: true).Count);
			Assert.Empty(CustomSyntaxThemes.List(dark: false));

			var renamed = CustomSyntaxThemes.Rename(first.Id, "Night");
			Assert.Equal(first.Id, renamed.Id);
			var reloaded = CustomSyntaxThemes.Find(first.Id)!;
			Assert.Equal(("Night", "DarkPlus", true, "#123456"),
				(reloaded.Name, reloaded.BaseTheme, reloaded.Dark, (string?)reloaded.TokenColors[0]!["settings"]!["foreground"]));

			CustomSyntaxThemes.Delete(second.Id);
			Assert.Null(CustomSyntaxThemes.Find(second.Id));
			Assert.Null(CustomSyntaxThemes.Find("../escape"));
			string outside = Path.Combine(Path.GetDirectoryName(directory)!, Path.GetFileName(directory) + "-outside.json");
			File.WriteAllText(outside, "{}");
			try {
				CustomSyntaxThemes.Delete("../" + Path.GetFileNameWithoutExtension(outside));
				Assert.True(File.Exists(outside));
			} finally {
				File.Delete(outside);
			}
			Assert.Equal(4, changes);
		} finally {
			CustomSyntaxThemes.Changed -= counted;
		}
	}

	// The user's own colour of an item beats every rule of the theme for that item's scopes, and reaches the semantic layer.
	[Fact]
	public void Overrides_WinOverTheThemeAndTheImport_AndSurviveRename()
	{
		var theme = CustomSyntaxThemes.Create("Mine", nameof(ThemeName.DarkPlus), true,
			new JsonArray(Rule("comment", "#FF00FF")), new JsonObject(),
			new JsonObject { ["class name"] = new JsonObject { ["foreground"] = "#111111" } });
		CustomSyntaxThemes.SetOverrides(theme.Id, new JsonObject {
			["Comment"] = new JsonObject { ["foreground"] = "#00AA00", ["fontStyle"] = "bold" },
			["class name"] = new JsonObject { ["foreground"] = "#222222" },
		});
		var saved = CustomSyntaxThemes.Rename(theme.Id, "Renamed");
		Assert.Equal("#00AA00", (string?)CustomSyntaxThemes.Find(theme.Id)!.Overrides["Comment"]!["foreground"]);

		var raw = CustomSyntaxThemes.ToRawTheme(CustomSyntaxThemes.Flatten(saved, out _));
		Assert.Equal(("#00AA00", "Bold"), Colour(raw, "comment"));
		Assert.Equal("#00AA00", Colour(raw, "comment.line.double-slash.cs").Foreground);
		Assert.Equal("#222222", Colour(raw, "entity.name.type.class").Foreground);
		Assert.Equal("#CE9178", Colour(raw, "string").Foreground); // untouched items keep the theme

		var semantic = saved.EffectiveSemanticTokenColors;
		Assert.Equal("#222222", (string?)semantic["class name"]!["foreground"]);
		Assert.Equal("#00AA00", (string?)semantic["comment"]!["foreground"]);
		Assert.Equal("#111111", (string?)saved.SemanticTokenColors["class name"]!["foreground"]); // the import stays as it was
	}

	[Fact]
	public void CopySource_IsTheCustomThemeInUse_OrAnEmptyThemeOnTheBuiltInOne()
	{
		var custom = CustomSyntaxThemes.Create("Mine", "LightPlus", false, new JsonArray(Rule("comment", "#123456")), new JsonObject());
		Assert.Equal(custom.Id, CustomSyntaxThemes.CopySource(custom.OptionValue + "@123", "LightPlus", false).Id);
		var builtIn = CustomSyntaxThemes.CopySource("Monokai", "Monokai", true);
		Assert.Equal(("Monokai", "Monokai", true, 0), (builtIn.Name, builtIn.BaseTheme, builtIn.Dark, builtIn.TokenColors.Count));
		Assert.Equal("LightPlus", CustomSyntaxThemes.CopySource("custom:gone", "LightPlus", false).BaseTheme);
	}

	[Fact]
	public void List_SkipsAFileThatIsNotATheme()
	{
		Directory.CreateDirectory(directory);
		File.WriteAllText(Path.Combine(directory, "broken.json"), "{ not json");
		CustomSyntaxThemes.Create("Ok", "LightPlus", false, new JsonArray(), new JsonObject());
		Assert.Equal(new[] { "Ok" }, CustomSyntaxThemes.List(dark: false).Select(t => t.Name));
	}
}
