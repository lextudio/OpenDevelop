using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>An assembly that is open in the Projects pad, and a tab with one of its files.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DecompilerOptionsTests(OpenDevelopAppFixture app)
{
    const string Page = "OpenDevelop.AssemblyProjects.DecompilerOptionsPage";

    string Assembly => Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");

    [Fact]
    public async Task ChangedOptions_ReachTheOpenAssemblyAndItsTab()
    {
        var before = await OpenProgramAsync();
        try
        {
            Assert.Contains("using System;", await File.ReadAllTextAsync(before));
            var saved = await app.InvokeAsync("od.options.extension-page-save", Page, "usingDeclarations", "False");
            Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());

            // The same file of the assembly that is decompiled anew, in the tab of the old one.
            JsonElement view = default;
            var after = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                view = await app.InvokeAsync("od.active-view");
                after = view.TryGetProperty("fileName", out var name) ? name.GetString() ?? "" : "";
                return after != before && Path.GetFileName(after) == "Program.cs";
            }, TimeSpan.FromSeconds(60)), "The tab has the code of the old options: " + view);
            var text = await File.ReadAllTextAsync(after);
            Assert.Contains("namespace DebugTestApp", text);
            Assert.DoesNotContain("using System;", text);
            Assert.Equal(text.Length, view.GetProperty("textLength").GetInt32());
            Assert.DoesNotContain(before, (await app.InvokeAsync("od.document-tabs.query")).ToString());
            var open = (await StatusAsync()).ToString();
            Assert.DoesNotContain(Path.GetFileName(FolderOf(before)), open);
        }
        finally
        {
            await app.InvokeAsync("od.options.extension-page-save", Page, "usingDeclarations", "True");
            await CloseAsync();
        }
    }

    [Fact]
    public async Task StatusBar_SaysNothingAfterDecompiling()
    {
        await OpenProgramAsync();
        try
        {
            JsonElement progress = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                progress = await app.InvokeAsync("od.status-bar.progress");
                return string.IsNullOrEmpty(progress.GetProperty("task").GetString()) && !(await app.GetUITreeAsync()).ToString().Contains("Decompiling ");
            }, TimeSpan.FromSeconds(30)), progress.ToString());
        }
        finally
        {
            await CloseAsync();
        }
    }

    [Fact]
    public async Task FirstContextMenu_OffersTheBaseSymbols()
    {
        var file = await OpenProgramAsync();
        try
        {
            var lines = await File.ReadAllLinesAsync(file);
            var line = Array.FindIndex(lines, l => l.Contains("class Program"));
            var menu = await app.InvokeAsync("od.editor.context-menu", file, line + 1, lines[line].IndexOf("Program", StringComparison.Ordinal) + 2);
            Assert.Contains("Find base symbols", menu.GetProperty("headers").EnumerateArray().Select(h => h.GetString()));
        }
        finally
        {
            await CloseAsync();
        }
    }

    static string FolderOf(string file) => Path.GetDirectoryName(Path.GetDirectoryName(file))!;

    Task<JsonElement> StatusAsync() => app.InvokeAsync("od.assembly-project.status");

    /// <summary>Opens the assembly, waits until it is decompiled, and opens the file with its Main method.</summary>
    async Task<string> OpenProgramAsync()
    {
        await app.InvokeAsync("od.assembly-project.open", Assembly);
        JsonElement open = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            open = (await StatusAsync()).GetProperty("assemblies").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString()!.StartsWith("DebugTestApp "));
            return open.ValueKind == JsonValueKind.Object && open.GetProperty("completed").GetBoolean();
        }, TimeSpan.FromSeconds(60)), open.ToString());
        var file = Path.Combine(open.GetProperty("folder").GetString()!, "DebugTestApp", "Program.cs");
        Assert.True((await app.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean(), file);
        return file;
    }

    async Task CloseAsync()
    {
        await app.InvokeAsync("od.close-all-document-views");
        foreach (var open in (await StatusAsync()).GetProperty("assemblies").EnumerateArray().Where(a => a.GetProperty("name").GetString()!.StartsWith("DebugTestApp ")))
            await app.InvokeAsync("od.assembly-project.close", open.GetProperty("name").GetString()!);
    }
}
