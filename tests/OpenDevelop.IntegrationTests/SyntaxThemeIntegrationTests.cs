using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Custom syntax themes in the editor: each import format draws its own colours, Edit colours overrides one and Reset
/// returns it, and deleting the theme in use returns the option to the built-in default. The importers' parsing has unit
/// tests (OpenDevelop.Base.Tests); this is the editor drawing the result. Its own IDE, because the Syntax Theme options
/// are global state. Checked by hand for 6.0 RC3.
/// </summary>
[Collection("98 Syntax themes (isolated IDE)")]
public sealed class SyntaxThemeIntegrationTests
{
    // Comment colours no built-in theme uses, one per format, so a match cannot come from anywhere else.
    const string VsSettingsComment = "#12AB34";
    const string VsThemeComment = "#A1B2C3";
    const string VsCodeComment = "#5E6F70";
    const string EditedComment = "#ABCDEF";

    const string VsSettings = """
        <UserSettings>
          <Category name="Environment_Group" RegisteredName="Environment_Group">
            <Category name="Environment_FontsAndColors" Category="{1EDA5DD4-927A-43a7-810E-7FD247D0DA1D}" Package="{DA9FB551-C724-11d0-AE1F-00A0C90FFFC3}" RegisteredName="Environment_FontsAndColors" PackageName="Visual Studio Environment Package">
              <FontsAndColors Version="2.0">
                <Categories>
                  <Category GUID="{A27B4E24-A735-4D1D-B8E7-9716E1E3D8E0}" FontName="Consolas" FontSize="10" CharSet="1" FontIsDefault="No">
                    <Items>
                      <Item Name="Plain Text" Foreground="0x00DCDCDC" Background="0x001E1E1E" BoldFont="No"/>
                      <Item Name="Comment" Foreground="0x0034AB12" Background="0x02000000" BoldFont="No"/>
                    </Items>
                  </Category>
                </Categories>
              </FontsAndColors>
            </Category>
          </Category>
        </UserSettings>
        """;

    const string VsTheme = """
        <Themes>
          <Theme Name="RC3 VS Theme" GUID="{9a1b7d3c-0000-4000-8000-0000000000a1}" FallbackId="{1ded0138-47ce-435e-84ef-9ec1f439b749}">
            <Category Name="Text Editor Text Manager Items" GUID="{58e96763-1d3b-4e05-b6ba-ff7115fd0b7b}">
              <Color Name="Plain Text"><Background Type="CT_RAW" Source="FF101010" /><Foreground Type="CT_RAW" Source="FFDDDDDD" /></Color>
              <Color Name="Comment"><Foreground Type="CT_RAW" Source="FFA1B2C3" /></Color>
            </Category>
          </Theme>
        </Themes>
        """;

    const string VsCode = """
        {
          "name": "RC3 VS Code Theme",
          "type": "dark",
          "colors": { "editor.background": "#101820", "editor.foreground": "#E0E0E0" },
          "tokenColors": [ { "scope": "comment", "settings": { "foreground": "#5E6F70" } } ]
        }
        """;

    [Fact]
    public async Task ImportedThemes_DrawInEditor_EditAndReset_DeleteResetsOption()
    {
        using var work = new IsolatedWorkspace("od-syntax-themes");
        string source = work.Write("Sample.cs", "// a comment\nstatic class Sample { }\n");
        using var ide = await work.StartIdeAsync();
        // The samples are dark themes, which apply while the IDE is dark (a light IDE keeps its light Syntax Theme).
        await ide.InvokeAsync("od.workbench.set-theme", "Dark");
        Assert.True((await ide.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());

        string? lastId = null;
        foreach (var (file, text, comment) in new[] {
            ("Dark.vssettings", VsSettings, VsSettingsComment),
            ("Theme.vstheme", VsTheme, VsThemeComment),
            ("Night.json", VsCode, VsCodeComment) })
        {
            // Imported and selected, as the Import button does.
            var imported = await ide.InvokeAsync("od.syntax-theme.import", work.Write(file, text), "", true);
            Assert.True(imported.GetProperty("success").GetBoolean(), file + ": " + imported);
            Assert.True(imported.GetProperty("dark").GetBoolean(), file + " was not read as a dark theme: " + imported);
            Assert.Equal(comment, await CommentColourAsync(ide, comment));
            lastId = imported.GetProperty("id").GetString();
        }

        // Edit colours gives the comment its own colour; Reset (no colour) returns the theme's.
        var edited = await ide.InvokeAsync("od.syntax-theme.set-colour", lastId!, "Comment", EditedComment, false);
        Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
        Assert.Equal(EditedComment, await CommentColourAsync(ide, EditedComment));
        var reset = await ide.InvokeAsync("od.syntax-theme.set-colour", lastId!, "Comment", "", false);
        Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());
        Assert.Equal(VsCodeComment, await CommentColourAsync(ide, VsCodeComment));

        // Deleting the theme in use returns its side's Syntax Theme option to the built-in default.
        var deleted = await ide.InvokeAsync("od.syntax-theme.delete", lastId!);
        Assert.True(deleted.GetProperty("deleted").GetBoolean(), deleted.ToString());
        var list = await ide.InvokeAsync("od.syntax-theme.list");
        Assert.Equal("DarkPlus", list.GetProperty("dark").GetString());
        Assert.DoesNotContain(list.GetProperty("themes").EnumerateArray(), t => t.GetProperty("id").GetString() == lastId);
        Assert.NotEqual(VsCodeComment, (await ide.InvokeAsync("od.syntax-theme.color-at", 3)).GetProperty("foreground").GetString());
    }

    /// <summary>The comment's colour once the editor draws <paramref name="expected"/>, or the last one it drew.</summary>
    static async Task<string?> CommentColourAsync(IsolatedIde ide, string expected)
    {
        var drawn = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.syntax-theme.color-at", 3),
            c => c.GetProperty("success").GetBoolean() && c.GetProperty("foreground").GetString() == expected, 20);
        return drawn.TryGetProperty("foreground", out var colour) ? colour.GetString() : drawn.ToString();
    }
}
