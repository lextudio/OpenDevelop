using ICSharpCode.AvalonEdit.AddIn;
using TextMateSharp.Grammars;
using TextMateSharp.Registry;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class VSCodeThemeImporterTests : IDisposable
{
	readonly string root = Path.Combine(Path.GetTempPath(), "od-vscode-theme-" + Guid.NewGuid().ToString("N"));
	readonly string themes;

	public VSCodeThemeImporterTests()
	{
		themes = Path.Combine(root, "themes");
		Directory.CreateDirectory(themes);
		CustomSyntaxThemes.Directory = Path.Combine(root, "store");
	}

	public void Dispose() => Directory.Delete(root, recursive: true);

	string Write(string name, string json)
	{
		string file = Path.Combine(themes, name);
		File.WriteAllText(file, json);
		return file;
	}

	static string Foreground(CustomSyntaxTheme theme, string scope)
	{
		var registry = new Registry(new RegistryOptions(ThemeName.LightPlus));
		registry.SetTheme(CustomSyntaxThemes.ToRawTheme(CustomSyntaxThemes.Flatten(theme, out _)));
		var t = registry.GetTheme();
		return t.GetColor(t.Match(new List<string> { scope }).Last().foreground);
	}

	[Fact]
	public void Import_FlattensTheInclude_OwnRulesWin_AndTakesTypeAndSemanticColours()
	{
		Write("base.json", """
			{ // comments and trailing commas are allowed, as in VS Code
			  "type": "light",
			  "colors": { "editor.background": "#202020", "editor.foreground": "#EEEEEE" },
			  "tokenColors": [
			    { "scope": "comment", "settings": { "foreground": "#111111" } },
			    { "scope": "string", "settings": { "foreground": "#222222" } },
			  ]
			}
			""");
		string file = Write("night.json", """
			{
			  "name": "Night Owl Test",
			  "type": "dark",
			  "include": "./base.json",
			  "colors": { "editor.background": "#011627" },
			  "tokenColors": [ { "scope": "comment", "settings": { "foreground": "#637777", "fontStyle": "italic" } } ],
			  "semanticTokenColors": {
			    "class": "#FFCB8B",
			    "method:csharp": { "foreground": "#82AAFF", "bold": true },
			    "variable.readonly": "#FF0000",
			    "property:typescript": "#00FF00",
			    "*.declaration": { "bold": true }
			  }
			}
			""");

		var theme = SyntaxThemeImport.Import(file, "", out string? error)!;
		Assert.Null(error);
		Assert.Equal(("Night Owl Test", true, "DarkPlus"), (theme.Name, theme.Dark, theme.BaseTheme));
		Assert.Equal("Night Owl Test", SyntaxThemeImport.DefaultName(file));
		Assert.Equal(("#011627", "#EEEEEE"), ((string?)theme.Colors["editor.background"], (string?)theme.Colors["editor.foreground"]));
		Assert.Equal("#637777", Foreground(theme, "comment")); // the theme's rule beats the included one
		Assert.Equal("#222222", Foreground(theme, "string")); // inherited from the include

		Assert.Equal(new[] { "class name", "method name" }, theme.SemanticTokenColors.Select(p => p.Key).Order());
		Assert.Equal("#FFCB8B", (string?)theme.SemanticTokenColors["class name"]!["foreground"]);
		Assert.Equal(("#82AAFF", "bold"), ((string?)theme.SemanticTokenColors["method name"]!["foreground"], (string?)theme.SemanticTokenColors["method name"]!["fontStyle"]));
	}

	[Theory]
	[InlineData("""{ "colors": { "editor.background": "#FAFAFA" }, "tokenColors": [] }""", false)]
	[InlineData("""{ "colors": { "editor.background": "#1E1E1E" }, "tokenColors": [] }""", true)]
	[InlineData("""{ "type": "hcLight", "colors": { "editor.background": "#000000" } }""", false)]
	public void Read_TakesTheSideFromTypeElseTheBackground(string json, bool dark)
		=> Assert.Equal(dark, VSCodeThemeImporter.Read(Write("t.json", json), out _)!.Dark);

	[Fact]
	public void Read_FollowsATokenColorsFile()
	{
		Write("rules.json", """[ { "scope": "keyword", "settings": { "foreground": "#ABCDEF" } } ]""");
		var theme = VSCodeThemeImporter.Read(Write("t.json", """{ "type": "dark", "tokenColors": "./rules.json" }"""), out string? error)!;
		Assert.Null(error);
		Assert.Equal("#ABCDEF", (string?)theme.TokenColors[0]!["settings"]!["foreground"]);
	}

	[Theory]
	[InlineData("""{ "name": "no colours" }""")]
	[InlineData("""{ "include": "./t.json", "tokenColors": [] }""")]
	[InlineData("not json")]
	public void Read_RejectsWhatIsNotAColourTheme(string json)
	{
		Assert.Null(VSCodeThemeImporter.Read(Write("t.json", json), out string? error));
		Assert.False(string.IsNullOrEmpty(error));
	}

	[Fact]
	public void Import_RefusesAVsixForNow()
	{
		Assert.Null(SyntaxThemeImport.Import(Write("theme.vsix", "PK"), "", out string? error));
		Assert.Contains(".vsix", error);
	}
}
