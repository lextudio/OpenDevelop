using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The IDE's editor options as the IDE itself sees them when it STARTS, and how they move afterwards. The indentation settings live
/// in the editor option registry (<c>IndentationOptionsFacade</c>), and <c>CodeEditorOptions</c> is the name the IDE, the settings
/// file and the editor control keep for them. A unit test cannot show the part that matters: the stored settings loading through the
/// real <c>PropertyService</c>, and the editor control reading through the facade.
///
/// One defect only this level could find: <c>CodeEditorOptions</c> persists the whole object on every property change, and the default
/// instance handed to <c>PropertyService.Get</c> is built (its constructor changes a property) before <c>Get</c> reads the stored
/// value, so the stored settings were replaced by defaults first and never loaded. A fact here fails on any build with that defect.
///
/// Each fact starts its OWN IDE process (own <c>-configdir</c>, own DevFlow port), because the initial state under test is the settings
/// file on disk at startup; nothing here touches a real profile.
/// </summary>
[Collection("92 Editor options at startup (isolated IDE)")]
public sealed class EditorOptionsAtStartupIntegrationTests
{
    const string OptionsNamespace = "clr-namespace:ICSharpCode.AvalonEdit.AddIn.Options;assembly=ICSharpCode.AvalonEdit.AddIn";

    static async Task<(IsolatedIde Ide, string Work)> StartAsync(string codeEditorOptionsAttributes, string text = "alpha\nbeta\n")
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-editor-options-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        Directory.CreateDirectory(configDir);
        await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n" +
            "  <SerializedObject key=\"CodeEditorOptions\">\n" +
            $"    <CodeEditorOptions {codeEditorOptionsAttributes} xmlns=\"{OptionsNamespace}\" />\n" +
            "  </SerializedObject>\n</Properties>\n");

        string probe = Path.Combine(work, "probe.txt");
        await File.WriteAllTextAsync(probe, text);

        var ide = await IsolatedIde.StartAsync(configDir);
        // A plain text file gives an active editor, so the VS text view and the AvalonEdit control exist.
        var open = await ide.InvokeAsync("od.open-file", probe);
        Assert.True(open.GetProperty("opened").GetBoolean(), open.ToString());
        return (ide, work);
    }

    static async Task<JsonElement> ReadAsync(IsolatedIde ide) => await ide.InvokeAsync("od.vseditor.indentation-options");

    [Fact]
    public async Task OpenMonoDefault_UsesMapleForChinese_AndCustomFontRemainsSelected()
    {
        var (ide, work) = await StartAsync("FontFamily=\"OpenMono\"", "A中B\n");
        try {
            var report = await ide.InvokeAsync("od.active-editor.font-runs");
            Assert.True(report.GetProperty("success").GetBoolean(), report.ToString());
            Assert.Equal("OpenMono", report.GetProperty("selected").GetString());
            Assert.Equal("OpenMono, Maple Mono CN", report.GetProperty("rendered").GetString());
            var runs = report.GetProperty("runs").EnumerateArray().Select(r => Path.GetFileName(r.GetString()!)).ToArray();
            Assert.Contains(runs, name => name.StartsWith("OpenMono-", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(runs, name => name.StartsWith("MapleMono-CN-", StringComparison.OrdinalIgnoreCase));
        } finally { ide.Dispose(); TryDelete(work); }

        (ide, work) = await StartAsync("FontFamily=\"Arial\"", "A中B\n");
        try {
            var report = await ide.InvokeAsync("od.active-editor.font-runs");
            Assert.True(report.GetProperty("success").GetBoolean(), report.ToString());
            Assert.Equal("Arial", report.GetProperty("selected").GetString());
            Assert.Equal("Arial", report.GetProperty("rendered").GetString());
        } finally { ide.Dispose(); TryDelete(work); }
    }

    static async Task<JsonElement> SetAsync(IsolatedIde ide, string via, string option, string value)
        => await ide.InvokeAsync("od.vseditor.set-indentation-option", via, option, value);

    /// <summary>The four places an indentation setting can be read from must agree.</summary>
    static void AssertAllLayers(JsonElement report, bool convertTabsToSpaces, int size, bool smart)
    {
        string style = smart ? "Smart" : "Block";

        var ide = report.GetProperty("ide");
        Assert.Equal(convertTabsToSpaces, ide.GetProperty("convertTabsToSpaces").GetBoolean());
        Assert.Equal(size, ide.GetProperty("indentationSize").GetInt32());
        Assert.Equal(smart, ide.GetProperty("useSmartIndentation").GetBoolean());

        foreach (string layer in new[] { "registry", "view" })
        {
            var options = report.GetProperty(layer);
            Assert.Equal(convertTabsToSpaces, options.GetProperty("convertTabsToSpaces").GetBoolean());
            Assert.Equal(size, options.GetProperty("indentSize").GetInt32());
            Assert.Equal(size, options.GetProperty("tabSize").GetInt32());
            Assert.Equal(style, options.GetProperty("indentStyle").GetString());
        }

        var control = report.GetProperty("control");
        Assert.Equal(convertTabsToSpaces, control.GetProperty("convertTabsToSpaces").GetBoolean());
        Assert.Equal(size, control.GetProperty("indentationSize").GetInt32());
        // The editor control's options object IS the IDE's option class, so the control reads through the facade.
        Assert.True(control.GetProperty("sameObjectAsIde").GetBoolean());
    }

    [Fact]
    public async Task StoredEditorOptions_AreLoadedAndThenFollowChangesFromEitherSide()
    {
        // Every value is the opposite of the IDE's default (tabs, 4, smart indentation, font size 13, line numbers on), so a
        // default read anywhere is a failure, and a non-indentation option proves the load itself, not only the facade.
        var (ide, work) = await StartAsync(
            "ConvertTabsToSpaces=\"True\" FontFamily=\"Menlo\" FontSize=\"15\" HighlightCurrentLine=\"True\" " +
            "IndentationSize=\"2\" HighlightBrackets=\"False\" EnableQuickClassBrowser=\"False\" ShowLineNumbers=\"False\" UseSmartIndentation=\"False\"");
        try
        {
            // 1. What was stored is what every layer reads.
            var loaded = await ReadAsync(ide);
            AssertAllLayers(loaded, convertTabsToSpaces: true, size: 2, smart: false);
            Assert.Equal(15, loaded.GetProperty("ide").GetProperty("fontSize").GetDouble());
            Assert.False(loaded.GetProperty("ide").GetProperty("showLineNumbers").GetBoolean());
            Assert.False(loaded.GetProperty("ide").GetProperty("highlightBrackets").GetBoolean());
            Assert.False(loaded.GetProperty("ide").GetProperty("enableQuickClassBrowser").GetBoolean());
            Assert.Equal("  ", loaded.GetProperty("ide").GetProperty("indentationString").GetString());

            // 2. A change from the IDE side, as the Options dialog makes it: all layers follow, and so does what would be saved.
            var fromIde = await SetAsync(ide, "ide", "indentationSize", "6");
            AssertAllLayers(fromIde, convertTabsToSpaces: true, size: 6, smart: false);
            Assert.Contains("IndentationSize=\"6\"", fromIde.GetProperty("stored").GetString());

            // 3. A change from the registry side, as an extension (or the editor's own code) makes it: the IDE class, the control
            //    and what would be saved follow, with no step of its own.
            var fromRegistry = await SetAsync(ide, "registry", "convertTabsToSpaces", "false");
            AssertAllLayers(fromRegistry, convertTabsToSpaces: false, size: 6, smart: false);
            Assert.DoesNotContain("ConvertTabsToSpaces", fromRegistry.GetProperty("stored").GetString());
            Assert.Equal("\t", fromRegistry.GetProperty("ide").GetProperty("indentationString").GetString());

            fromRegistry = await SetAsync(ide, "registry", "indentStyle", "smart");
            AssertAllLayers(fromRegistry, convertTabsToSpaces: false, size: 6, smart: true);
            Assert.DoesNotContain("UseSmartIndentation", fromRegistry.GetProperty("stored").GetString());

            // 4. A value returning to its default leaves the stored form altogether.
            var back = await SetAsync(ide, "ide", "indentationSize", "4");
            AssertAllLayers(back, convertTabsToSpaces: false, size: 4, smart: true);
            Assert.DoesNotContain("IndentationSize", back.GetProperty("stored").GetString());
        }
        finally
        {
            ide.Dispose();
            TryDelete(work);
        }
    }

    [Fact]
    public async Task AnIndentationSettingNotStored_TakesTheIdesDefaultNotTheEditors()
    {
        // Only the width is stored. The IDE's own defaults are tabs and smart indentation; the editor's are spaces and block
        // indentation, and they are what an unseeded registry would give.
        var (ide, work) = await StartAsync("FontFamily=\"Menlo\" HighlightCurrentLine=\"True\" IndentationSize=\"3\"");
        try
        {
            var report = await ReadAsync(ide);

            AssertAllLayers(report, convertTabsToSpaces: false, size: 3, smart: true);
            Assert.Equal("\t", report.GetProperty("ide").GetProperty("indentationString").GetString());
            // The options that were not stored read the IDE's own defaults too.
            Assert.Equal(13, report.GetProperty("ide").GetProperty("fontSize").GetDouble());
            Assert.True(report.GetProperty("ide").GetProperty("showLineNumbers").GetBoolean());
            Assert.True(report.GetProperty("ide").GetProperty("highlightBrackets").GetBoolean());
            Assert.True(report.GetProperty("ide").GetProperty("enableQuickClassBrowser").GetBoolean());
        }
        finally
        {
            ide.Dispose();
            TryDelete(work);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheDebugConsole_OpensWithItsWordWrapButtonMatchingTheStoredOption(bool wordWrap)
    {
        // The console pad's editor takes the stored option while the pad is still being constructed, and the toolbar button reads
        // it from the pad: the pad must open, and the button must not keep what it read before the pad could answer.
        var (ide, work) = await StartAsync($"FontFamily=\"Menlo\" HighlightCurrentLine=\"True\" WordWrap=\"{wordWrap}\"");
        try
        {
            var state = await ide.InvokeAsync("od.debug.console-state");
            Assert.Equal(wordWrap, state.GetProperty("wordWrap").GetBoolean());
            Assert.Equal(wordWrap, state.GetProperty("wordWrapButtonChecked").GetBoolean());
        }
        finally
        {
            ide.Dispose();
            TryDelete(work);
        }
    }

    static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
