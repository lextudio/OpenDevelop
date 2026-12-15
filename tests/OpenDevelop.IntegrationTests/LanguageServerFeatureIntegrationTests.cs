using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// What the editor does with a language server's answers. The server is the protocol tests' fixture, with one fixed answer
/// for each feature, in place of the HTML one; the IDE is one of its own, because servers are found only at startup.
/// </summary>
[Collection("98 Language server features (isolated IDE)")]
public sealed class LanguageServerFeatureIntegrationTests
{
    const string Text = "call(one, two)\nsecond line\nthird\n";
    const string SearchMenu = "/SharpDevelop/Workbench/MainMenu/Search";

    static async Task WithEditorAsync(Func<IsolatedIde, string, Task> test)
    {
        string root = Directory.CreateTempSubdirectory("od-lsp-features-").FullName;
        try
        {
            string fixture = Path.Combine(AppContext.BaseDirectory, "LspFeatureFixture.js");
            string server = Path.Combine(root, OperatingSystem.IsWindows() ? "server.cmd" : "server");
            await File.WriteAllTextAsync(server, OperatingSystem.IsWindows() ? $"@node \"{fixture}\"\r\n" : $"#!/bin/sh\nexec node \"{fixture}\"\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(server, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            string file = Path.Combine(root, "page.html");
            await File.WriteAllTextAsync(file, Text);

            using var ide = await IsolatedIde.StartAsync(Path.Combine(root, "config"), new Dictionary<string, string?> { ["OD_HTML_LSP_BIN"] = server });
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            await test(ide, file);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    static async Task<JsonElement> WaitAsync(IsolatedIde ide, string action, Func<JsonElement, bool> condition, params object[] args)
    {
        JsonElement state = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => condition(state = await ide.InvokeAsync(action, args)), TimeSpan.FromSeconds(40)),
            $"{action} never had the expected state: {state}");
        return state;
    }

    static string[] Strings(JsonElement state, string name)
        => state.GetProperty(name) is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];

    static async Task<string> TypeAsync(IsolatedIde ide, string text, int offset = -1)
        => (await ide.InvokeAsync("od.editor.type-text", text, offset)).GetProperty("lineText").GetString()!;

    [Fact]
    public Task DecorationsFoldingAndParameterHelp() => WithEditorAsync(async (ide, file) =>
    {
        var state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "links").Length == 2 && s.GetProperty("foldings").GetArrayLength() == 2);
        Assert.Equal(new[] { "second", "third" }, Strings(state, "links"));
        Assert.Equal(new[] { "first:", "second:" }, Strings(state, "hints"));
        Assert.Equal(new[] { (1, 3), (2, 3) }, state.GetProperty("foldings").EnumerateArray().Select(f => (f.GetProperty("start").GetInt32(), f.GetProperty("end").GetInt32())));

        await TypeAsync(ide, "", 2);
        await WaitAsync(ide, "od.editor.language-server", s => s.GetProperty("highlights").GetInt32() == 2);
        Assert.Contains("FlowDocument", (await ide.InvokeAsync("od.editor.tooltip", 16)).ToString());

        Assert.Equal("call((one, two)", await TypeAsync(ide, "(", 4));
        state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "signatures").Length == 3);
        Assert.Equal(new[] { "call()", "call(o, one)", "call(x, yy)" }, Strings(state, "signatures"));
        Assert.Equal((1, "one"), (state.GetProperty("selectedSignature").GetInt32(), state.GetProperty("activeParameter").GetString()));
    });

    [Fact]
    public Task CompletionReplacesTheServersRangeAndImports() => WithEditorAsync(async (ide, file) =>
    {
        await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "links").Length == 2);
        // The server's own trigger character opens the list, in the server's order, with its preselected item.
        await TypeAsync(ide, "$", Text.Length);
        var list = await WaitAsync(ide, "od.editor.completion-status",
            s => s.GetProperty("open").GetBoolean() && s.GetProperty("selected").ValueKind == JsonValueKind.String);
        Assert.True(list.GetProperty("selected").GetString() == "$call", list.ToString()); // the filter text of "first"

        // The snippet replaces the server's range, which includes the '$', and ';' goes over its placeholder.
        string line = await TypeAsync(ide, ";");
        Assert.Equal("first(;)", line);
        // On top, the import, and in front of it what formatting on ';' adds.
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString() == ";4import", "", 0);
    });

    [Fact]
    public Task NavigationCommands() => WithEditorAsync(async (ide, file) =>
    {
        await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "links").Length == 2);
        await TypeAsync(ide, "", 2);
        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "GotoTypeDefinition");
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString() == "third", "");
        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "GotoImplementation");
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString() == "second line", "");
        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "FindCallers");
        await WaitAsync(ide, "od.search.last-results", s => s.ToString().Contains("page.html", StringComparison.Ordinal));
        Assert.Contains("mySymbol", (await ide.InvokeAsync("od.lsp.feature", file, "symbols", 1, 1, "my")).ToString());
    });
}
