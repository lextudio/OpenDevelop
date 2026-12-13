using System.Xml.Linq;
using ICSharpCode.AvalonEdit.AddIn;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class VSSettingsThemeImporterTests : IDisposable
{
	readonly string directory = Path.Combine(Path.GetTempPath(), "od-vssettings-" + Guid.NewGuid().ToString("N"));

	public VSSettingsThemeImporterTests() => CustomSyntaxThemes.Directory = directory;

	public void Dispose()
	{
		if (Directory.Exists(directory))
			Directory.Delete(directory, recursive: true);
	}

	// COLORREF is 0x00BBGGRR; a non-zero high byte means automatic.
	const string DarkSettings = """
		<UserSettings>
		  <Category name="Environment_Group" RegisteredName="Environment_Group">
		    <Category name="Environment_FontsAndColors" Category="{1EDA5DD4-927A-43a7-810E-7FD247D0DA1D}" Package="{DA9FB551-C724-11d0-AE1F-00A0C90FFFC3}" RegisteredName="Environment_FontsAndColors" PackageName="Visual Studio Environment Package">
		      <FontsAndColors Version="2.0">
		        <Categories>
		          <Category GUID="{A27B4E24-A735-4D1D-B8E7-9716E1E3D8E0}" FontName="Consolas" FontSize="10" CharSet="1" FontIsDefault="No">
		            <Items>
		              <Item Name="Plain Text" Foreground="0x00DCDCDC" Background="0x001E1E1E" BoldFont="No"/>
		              <Item Name="Comment" Foreground="0x004AA657" Background="0x02000000" BoldFont="No"/>
		              <Item Name="Keyword" Foreground="0x00D69C56" Background="0x02000000" BoldFont="Yes"/>
		              <Item Name="String" Foreground="0x02000000" Background="0x02000000" BoldFont="No"/>
		              <Item Name="class name" Foreground="0x00B0C94E" Background="0x02000000" BoldFont="No"/>
		              <Item Name="Selected Text" Foreground="0x02000000" Background="0x00994F26" BoldFont="No"/>
		            </Items>
		          </Category>
		        </Categories>
		      </FontsAndColors>
		    </Category>
		  </Category>
		</UserSettings>
		""";

	[Fact]
	public void Read_MapsItemsToScopesColoursAndClassifications()
	{
		var theme = VSSettingsThemeImporter.Read(XDocument.Parse(DarkSettings), "Mine", out string? error)!;
		Assert.Null(error);
		Assert.True(theme.Dark);
		Assert.Equal("#DCDCDC", (string?)theme.Colors["editor.foreground"]);
		Assert.Equal("#1E1E1E", (string?)theme.Colors["editor.background"]);
		Assert.Equal("#264F99", (string?)theme.Colors["editor.selectionBackground"]);

		var rules = theme.TokenColors.ToDictionary(r => (string)r!["name"]!, r => r!["settings"]!);
		Assert.Equal("#57A64A", (string?)rules["Comment"]["foreground"]);
		Assert.Equal(("#569CD6", "bold"), ((string?)rules["Keyword"]["foreground"], (string?)rules["Keyword"]["fontStyle"]));
		Assert.False(rules.ContainsKey("String")); // all automatic: the base theme's colour stays
		Assert.Equal("#4EC9B0", (string?)theme.SemanticTokenColors["class name"]!["foreground"]);
	}

	[Fact]
	public void Import_SavesANewThemeOnTheSideOfItsBackground_AndAppliesIt()
	{
		string file = Path.Combine(Path.GetTempPath(), "od-" + Guid.NewGuid().ToString("N") + ".vssettings");
		File.WriteAllText(file, DarkSettings.Replace("0x001E1E1E", "0x00FFFFFF"));
		try {
			var theme = VSSettingsThemeImporter.Import(file, "Bright", out string? error)!;
			Assert.Null(error);
			Assert.Equal(("Bright", false, "VisualStudioLight"), (theme.Name, theme.Dark, theme.BaseTheme));
			var again = VSSettingsThemeImporter.Import(file, "", out _)!;
			Assert.NotEqual(theme.Id, again.Id);
			Assert.Equal(Path.GetFileNameWithoutExtension(file), again.Name);
			Assert.Equal("#4EC9B0", (string?)CustomSyntaxThemes.Find(theme.Id)!.SemanticTokenColors["class name"]!["foreground"]);

			var flat = CustomSyntaxThemes.Flatten(theme, out _);
			Assert.Equal("#FFFFFF", (string?)flat["colors"]!["editor.background"]);
		} finally {
			File.Delete(file);
		}
	}

	[Theory]
	[InlineData("<UserSettings/>")]
	[InlineData("<UserSettings><Category GUID=\"{A27B4E24-A735-4D1D-B8E7-9716E1E3D8E0}\"><Items><Item Name=\"Comment\" Foreground=\"0x02000000\"/></Items></Category></UserSettings>")]
	public void Read_RejectsAFileWithoutEditorColours(string xml)
	{
		Assert.Null(VSSettingsThemeImporter.Read(XDocument.Parse(xml), "x", out string? error));
		Assert.NotNull(error);
	}
}
