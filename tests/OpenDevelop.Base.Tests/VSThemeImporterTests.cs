using System.Xml.Linq;
using ICSharpCode.AvalonEdit.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class VSThemeImporterTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-vstheme-" + Guid.NewGuid().ToString("N"));

	public VSThemeImporterTests() => CustomSyntaxThemes.Directory = directory;

	public void Dispose()
	{
		if (Directory.Exists(directory))
			Directory.Delete(directory, recursive: true);
	}

	// Source is AARRGGBB; only CT_RAW colours count.
	const string Theme = """
		<Themes>
		  <Theme Name="Midnight Test" GUID="{9a1b7d3c-0000-4000-8000-000000000001}" FallbackId="{1ded0138-47ce-435e-84ef-9ec1f439b749}">
		    <Category Name="Environment" GUID="{624ed9c3-bdfd-41fa-96c3-7c824ea32e3d}">
		      <Color Name="Plain Text"><Background Type="CT_RAW" Source="FFFFFFFF" /></Color>
		    </Category>
		    <Category Name="Text Editor Text Manager Items" GUID="{58e96763-1d3b-4e05-b6ba-ff7115fd0b7b}">
		      <Color Name="Plain Text">
		        <Background Type="CT_RAW" Source="FF101010" />
		        <Foreground Type="CT_RAW" Source="FFDDDDDD" />
		      </Color>
		      <Color Name="Comment"><Foreground Type="CT_RAW" Source="FF6A9955" /></Color>
		      <Color Name="Keyword"><Foreground Type="CT_AUTOMATIC" Source="00000000" /></Color>
		      <Color Name="String"><Foreground Type="CT_RAW" Source="00CE9178" /></Color>
		    </Category>
		    <Category Name="Text Editor MEF Items" GUID="{75a05685-00a8-4ded-bae5-e7a50bfa929a}">
		      <Color Name="class name"><Foreground Type="CT_RAW" Source="FF4EC9B0" /></Color>
		    </Category>
		  </Theme>
		</Themes>
		""";

	[Fact]
	public void Read_TakesEditorCategoriesOnly_AndRawOpaqueColours()
	{
		var theme = VSThemeImporter.Read(XDocument.Parse(Theme), "file", out string? error)!;
		Assert.Null(error);
		Assert.Equal(("Midnight Test", true), (theme.Name, theme.Dark));
		Assert.Equal(("#101010", "#DDDDDD"), ((string?)theme.Colors["editor.background"], (string?)theme.Colors["editor.foreground"]));
		var rules = theme.TokenColors.ToDictionary(r => (string)r!["name"]!, r => (string?)r!["settings"]!["foreground"]);
		Assert.Equal("#6A9955", rules["Comment"]);
		Assert.False(rules.ContainsKey("Keyword")); // CT_AUTOMATIC
		Assert.False(rules.ContainsKey("String")); // alpha 0
		Assert.Equal("#4EC9B0", rules["class name"]);
		Assert.Equal("#4EC9B0", (string?)theme.SemanticTokenColors["class name"]!["foreground"]);
	}

	[Theory]
	[InlineData("{1ded0138-47ce-435e-84ef-9ec1f439b749}", true)]
	[InlineData("{de3dbbcd-f642-433c-8353-8f1df4370aba}", false)]
	[InlineData("{a4d6a176-b948-4b29-8c66-53c97a1ed7d0}", false)]
	public void Read_WithoutABackground_TakesTheSideFromTheFallbackTheme(string fallback, bool dark)
	{
		var xml = $"""<Themes><Theme Name="t" FallbackId="{fallback}"><Category Name="Text Editor Text Manager Items"><Color Name="Comment"><Foreground Type="CT_RAW" Source="FF00FF00" /></Color></Category></Theme></Themes>""";
		Assert.Equal(dark, VSThemeImporter.Read(XDocument.Parse(xml), "t", out _)!.Dark);
	}

	[Fact]
	public void Import_ByExtension_SavesANamedThemeOnTheVisualStudioBase()
	{
		Directory.CreateDirectory(directory);
		string file = Path.Combine(directory, "midnight.vstheme");
		File.WriteAllText(file, Theme);
		Assert.Equal("Midnight Test", SyntaxThemeImport.DefaultName(file));
		var theme = SyntaxThemeImport.Import(file, "", out string? error)!;
		Assert.Null(error);
		Assert.Equal(("Midnight Test", true, "VisualStudioDark"), (theme.Name, theme.Dark, theme.BaseTheme));
	}

	[Theory]
	[InlineData("<UserSettings/>")]
	[InlineData("<Themes><Theme Name=\"x\"><Category Name=\"Text Editor\"><Color Name=\"Comment\"><Foreground Type=\"CT_SYSCOLOR\" Source=\"00000008\" /></Color></Category></Theme></Themes>")]
	public void Read_RejectsAFileWithoutEditorColours(string xml)
	{
		Assert.Null(VSThemeImporter.Read(XDocument.Parse(xml), "x", out string? error));
		Assert.False(string.IsNullOrEmpty(error));
	}
}
