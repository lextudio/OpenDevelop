using System.Text;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// .editorconfig indentation in the running IDE (doc/technotes/editorconfig.md, stage 2). A unit test cannot show what matters:
/// that each open document gets its own option layer, that the shared global options are never written, that Tools > Options
/// still drives every property a configuration leaves open, and that a document with no rule keeps the shared object.
///
/// The IDE starts with its default indentation (tabs, size 4) in its own -configdir; the documents live in a temporary
/// tree whose .editorconfig is root = true, so nothing from the real repository leaks in.
/// </summary>
[Collection("93 EditorConfig indentation (isolated IDE)")]
public sealed class EditorConfigIndentationIntegrationTests
{
    const string OptionsNamespace = "clr-namespace:ICSharpCode.AvalonEdit.AddIn.Options;assembly=ICSharpCode.AvalonEdit.AddIn";

    static async Task<JsonElement> OpenAndReadAsync(IsolatedIde ide, string path)
    {
        var open = await ide.InvokeAsync("od.open-file", path);
        Assert.True(open.GetProperty("opened").GetBoolean(), open.ToString());
        return await ide.InvokeAsync("od.vseditor.indentation-options");
    }

    static void AssertControl(JsonElement report, bool convertTabsToSpaces, int size, bool sharedWithIde)
    {
        var control = report.GetProperty("control");
        Assert.Equal(convertTabsToSpaces, control.GetProperty("convertTabsToSpaces").GetBoolean());
        Assert.Equal(size, control.GetProperty("indentationSize").GetInt32());
        Assert.Equal(sharedWithIde, control.GetProperty("sameObjectAsIde").GetBoolean());
        // The VS-API side of the same view agrees with the control.
        var view = report.GetProperty("view");
        Assert.Equal(convertTabsToSpaces, view.GetProperty("convertTabsToSpaces").GetBoolean());
        Assert.Equal(size, view.GetProperty("indentSize").GetInt32());
        Assert.Equal(size, view.GetProperty("tabSize").GetInt32());
    }

    /// <summary>The global options (the IDE class and the registry) must read these values, whichever document is active.</summary>
    static void AssertGlobal(JsonElement report, bool convertTabsToSpaces, int size)
    {
        foreach (string layer in new[] { "ide", "registry" })
        {
            var options = report.GetProperty(layer);
            Assert.Equal(convertTabsToSpaces, options.GetProperty("convertTabsToSpaces").GetBoolean());
            Assert.Equal(size, options.GetProperty(layer == "ide" ? "indentationSize" : "indentSize").GetInt32());
        }
    }

    [Fact]
    public async Task EachDocumentGetsItsOwnIndentation_AndTheGlobalOptionsAreNeverWritten()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-editorconfig-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        string repo = Path.Combine(work, "repo");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(repo);
        await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n  <SerializedObject key=\"CodeEditorOptions\">\n" +
            $"    <CodeEditorOptions FontFamily=\"Menlo\" HighlightCurrentLine=\"True\" xmlns=\"{OptionsNamespace}\" />\n" +
            "  </SerializedObject>\n</Properties>\n");
        await File.WriteAllTextAsync(Path.Combine(repo, ".editorconfig"),
            "root = true\n\n[spaces.txt]\nindent_style = space\nindent_size = 2\n\n[tabs.txt]\nindent_style = tab\ntab_width = 8\n\n" +
            "[sizeonly.txt]\nindent_size = 5\n\n[tabwidth.txt]\ntab_width = 8\n");
        foreach (string name in new[] { "spaces.txt", "tabs.txt", "sizeonly.txt", "tabwidth.txt", "plain.log" })
            await File.WriteAllTextAsync(Path.Combine(repo, name), "alpha\nbeta\n");

        var ide = await IsolatedIde.StartAsync(configDir);
        try
        {
            // 1. spaces.txt: spaces, size 2. The control has its own options object; the globals are still tabs, 4.
            var spaces = await OpenAndReadAsync(ide, Path.Combine(repo, "spaces.txt"));
            AssertControl(spaces, convertTabsToSpaces: true, size: 2, sharedWithIde: false);
            AssertGlobal(spaces, convertTabsToSpaces: false, size: 4);

            // 2. tabs.txt: tabs, one tab is 8 wide. The other document's rule did not leak, nor did it move the globals.
            var tabs = await OpenAndReadAsync(ide, Path.Combine(repo, "tabs.txt"));
            AssertControl(tabs, convertTabsToSpaces: false, size: 8, sharedWithIde: false);
            AssertGlobal(tabs, convertTabsToSpaces: false, size: 4);

            // 3. No rule matches plain.log: it keeps the shared global object, exactly as before this feature.
            var plain = await OpenAndReadAsync(ide, Path.Combine(repo, "plain.log"));
            AssertControl(plain, convertTabsToSpaces: false, size: 4, sharedWithIde: true);

            // 4. Going back to the first document: its layer is still its own (not rebuilt from another file's rule).
            var again = await OpenAndReadAsync(ide, Path.Combine(repo, "spaces.txt"));
            AssertControl(again, convertTabsToSpaces: true, size: 2, sharedWithIde: false);

            // 5. A Tools > Options change reaches what a configuration leaves open and only that. The IDE size becomes 6:
            //    plain.log follows it, tabs.txt keeps its tab_width, and sizeonly.txt (size only, style undefined) keeps 5 but
            //    takes the style from the options.
            var changed = await ide.InvokeAsync("od.vseditor.set-indentation-option", "ide", "indentationSize", "6");
            AssertGlobal(changed, convertTabsToSpaces: false, size: 6);
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "plain.log")), convertTabsToSpaces: false, size: 6, sharedWithIde: true);
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "tabs.txt")), convertTabsToSpaces: false, size: 8, sharedWithIde: false);
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "sizeonly.txt")), convertTabsToSpaces: false, size: 5, sharedWithIde: false);

            // 5b. tabwidth.txt fixes only tab_width, which matters on tabs: it is 8 now (the style is the options' tabs).
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "tabwidth.txt")), convertTabsToSpaces: false, size: 8, sharedWithIde: false);

            // 6. The style is not fixed for sizeonly.txt, so changing it in Tools > Options reaches that open document.
            await ide.InvokeAsync("od.vseditor.set-indentation-option", "ide", "convertTabsToSpaces", "true");
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "sizeonly.txt")), convertTabsToSpaces: true, size: 5, sharedWithIde: false);
            // tabwidth.txt: on spaces its tab_width has no effect any more, so the size is the options' 6 again - and the
            // view-scoped VS options followed that change (AssertControl compares them with the control).
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "tabwidth.txt")), convertTabsToSpaces: true, size: 6, sharedWithIde: false);
            // ...while spaces.txt and tabs.txt, which fix the style, do not move.
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "tabs.txt")), convertTabsToSpaces: false, size: 8, sharedWithIde: false);
            AssertControl(await OpenAndReadAsync(ide, Path.Combine(repo, "spaces.txt")), convertTabsToSpaces: true, size: 2, sharedWithIde: false);

            // 7. The commands behind Tab and Shift+Tab, run on the text area as the key bindings run them, produce the indentation
            //    each document's own effective options describe (by now the options say spaces, size 6).
            const string text = "alpha\nbeta\n";
            foreach (var (name, indentation) in new[] {
                ("spaces.txt", "  "), ("tabs.txt", "\t"), ("sizeonly.txt", "     "), ("tabwidth.txt", "      "), ("plain.log", "      ") })
            {
                await OpenAndReadAsync(ide, Path.Combine(repo, name));
                var tab = await ide.InvokeAsync("od.editor.editing-command", "TabForward", 0);
                Assert.True(tab.GetProperty("executed").GetBoolean(), name);
                Assert.Equal(indentation + text, tab.GetProperty("text").GetString());
                var back = await ide.InvokeAsync("od.editor.editing-command", "TabBackward");
                Assert.Equal(text, back.GetProperty("text").GetString());
            }
        }
        finally
        {
            ide.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static string ReadDisk(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return new UTF8Encoding(false).GetString(bytes, skip, bytes.Length - skip);
    }

    [Fact]
    public async Task Reload_PicksUpAChangedConfiguration_ForIndentationAndSave_WithoutTouchingTheText()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-editorconfig-reload-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        string repo = Path.Combine(work, "repo");
        Directory.CreateDirectory(configDir);
        Directory.CreateDirectory(repo);
        await File.WriteAllTextAsync(Path.Combine(configDir, "OpenDevelopProperties.xml"),
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n  <SerializedObject key=\"CodeEditorOptions\">\n" +
            $"    <CodeEditorOptions FontFamily=\"Menlo\" HighlightCurrentLine=\"True\" xmlns=\"{OptionsNamespace}\" />\n" +
            "  </SerializedObject>\n</Properties>\n");
        string editorConfig = Path.Combine(repo, ".editorconfig");
        string file = Path.Combine(repo, "a.txt");
        const string original = "x  \ny\n";
        await File.WriteAllTextAsync(editorConfig, "root = true\n\n[a.txt]\nindent_style = space\nindent_size = 2\n\n[c.cs]\nindent_style = space\nindent_size = 3\n");
        await File.WriteAllTextAsync(file, original);
        string csFile = Path.Combine(repo, "c.cs");
        await File.WriteAllTextAsync(csFile, "class C { }\n");

        var ide = await IsolatedIde.StartAsync(configDir);
        try
        {
            // 1. Opened under the first configuration: spaces, 2.
            AssertControl(await OpenAndReadAsync(ide, file), convertTabsToSpaces: true, size: 2, sharedWithIde: false);

            // 2. The configuration changes on disk (tabs of 8, trim on save). Nothing watches it: the open document keeps what it had.
            await File.WriteAllTextAsync(editorConfig,
                "root = true\n\n[a.txt]\nindent_style = tab\ntab_width = 8\ntrim_trailing_whitespace = true\n\n[c.cs]\nindent_style = space\nindent_size = 3\n");
            AssertControl(await OpenAndReadAsync(ide, file), convertTabsToSpaces: true, size: 2, sharedWithIde: false);

            // 3. EditorConfig: Reload applies it: the editor and the VS-side options follow, the text and the file are untouched.
            var reload = await ide.InvokeAsync("od.editorconfig.reload", file);
            Assert.True(reload.GetProperty("success").GetBoolean(), reload.ToString());
            Assert.False(reload.GetProperty("convertTabsToSpaces").GetBoolean());
            Assert.Equal(8, reload.GetProperty("indentationSize").GetInt32());
            AssertControl(await OpenAndReadAsync(ide, file), convertTabsToSpaces: false, size: 8, sharedWithIde: false);
            Assert.Equal(original, (await ide.InvokeAsync("od.file.query-vs-text-buffer", file)).GetProperty("text").GetString());
            Assert.Equal(original, ReadDisk(file));

            // 4. The reloaded save rule is what the next save uses; the buffer keeps what was typed.
            Assert.True((await ide.InvokeAsync("od.file.replace-text", file, "y", "Y")).GetProperty("success").GetBoolean());
            Assert.False((await ide.InvokeAsync("od.file.save", file)).GetProperty("isDirty").GetBoolean());
            Assert.Equal("x\nY\n", ReadDisk(file));
            Assert.Equal("x  \nY\n", (await ide.InvokeAsync("od.file.query-vs-text-buffer", file)).GetProperty("text").GetString());

            // 4b. A .cs file has language extensions attached (the light bulb), which a reload rebuilds the way a rename does: the
            //     configuration still applies afterwards, and a second reload does it again. A path that is not open reports failure.
            AssertControl(await OpenAndReadAsync(ide, csFile), convertTabsToSpaces: true, size: 3, sharedWithIde: false);
            for (int i = 0; i < 2; i++)
            {
                var csReload = await ide.InvokeAsync("od.editorconfig.reload", csFile);
                Assert.True(csReload.GetProperty("success").GetBoolean(), csReload.ToString());
                AssertControl(await OpenAndReadAsync(ide, csFile), convertTabsToSpaces: true, size: 3, sharedWithIde: false);
            }
            Assert.False((await ide.InvokeAsync("od.editorconfig.reload", Path.Combine(repo, "not-open.txt"))).GetProperty("success").GetBoolean());

            // 5. The rule disappears: after a reload the document is back on the shared global options and saves untrimmed.
            await File.WriteAllTextAsync(editorConfig, "root = true\n");
            //    This time through the Edit > Format menu item itself (od.menu.invoke-path runs its generated codon: the
            //    EditorActive condition, then the extension Command on the active document), not the DevFlow action.
            await OpenAndReadAsync(ide, file);
            var menu = await ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Edit/Format",
                "ICSharpCode.AvalonEdit.AddIn.Commands.ReloadEditorConfig");
            Assert.True(menu.GetProperty("ran").GetBoolean(), menu.ToString());
            Assert.Equal("extension", menu.GetProperty("kind").GetString());
            AssertControl(await OpenAndReadAsync(ide, file), convertTabsToSpaces: false, size: 4, sharedWithIde: true);
            Assert.True((await ide.InvokeAsync("od.file.replace-text", file, "Y", "y")).GetProperty("success").GetBoolean());
            Assert.False((await ide.InvokeAsync("od.file.save", file)).GetProperty("isDirty").GetBoolean());
            Assert.Equal("x  \ny\n", ReadDisk(file));

            // 6. The Behaviour options page loads at run time and explains that a matching .editorconfig overrides its values.
            var page = await ide.InvokeAsync("od.options.extension-page", "ICSharpCode.AvalonEdit.AddIn.Options.EditorBehaviorOptionsProvider");
            Assert.Contains(page.GetProperty("captions").EnumerateArray().Select(t => t.GetString()),
                t => t != null && t.Contains(".editorconfig") && t.Contains("overrides"));
        }
        finally
        {
            ide.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
