using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>ILSpy's Analyze pad and scoped search, started from a decompiled file and from the Projects pad.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DecompilerAnalyzeTests(OpenDevelopAppFixture app)
{
    [Fact]
    public Task Analyze_OfACalledMethod_ShowsWhoUsesIt() => WithDebugTestAppAsync(async (_, file) =>
    {
        // On the call in Main: the method called is meant, not Main.
        await ChooseAsync(file, "ComputeGreeting(\"World\")", "Analyze");
        JsonElement users = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            users = await app.InvokeAsync("od.ilspy.analyzer-expand", "Used By", "30");
            return users.GetProperty("success").GetBoolean() && !users.GetProperty("loading").GetBoolean() && users.GetProperty("children").GetArrayLength() > 0;
        }, TimeSpan.FromSeconds(60)), "ComputeGreeting: " + users);
        Assert.Contains(users.GetProperty("children").EnumerateArray(), child => child.GetProperty("text").GetString()!.Contains("Program.Main", StringComparison.Ordinal));
    });

    [Fact]
    public Task Search_IsLimitedToTheAssemblyAndTheNamespace() => WithDebugTestAppAsync(async (name, file) =>
    {
        await ChooseAsync(file, "ComputeGreeting(string", "Scope search to this assembly");
        Assert.Equal("inassembly:DebugTestApp", await TermAsync("inassembly:"));
        var found = await app.InvokeAsync("od.ilspy.search", "ComputeGreeting inassembly:DebugTestApp");
        Assert.True(found.GetProperty("count").GetInt32() > 0, found.ToString());

        await ChooseAsync(file, "ComputeGreeting(string", "Scope search to this namespace");
        Assert.Equal("ComputeGreeting inassembly:DebugTestApp innamespace:DebugTestApp", await TermAsync("innamespace:"));

        // The same two in the Projects pad.
        await app.InvokeAsync("od.ilspy.search", "First");
        await ChooseInProjectsAsync("ReadOnlyProject", "ICSharpCode.ILSpyAddIn.Commands.SearchInAssemblyCommand", name);
        Assert.Equal("First inassembly:DebugTestApp", await TermAsync("inassembly:"));
        Assert.True((await app.InvokeAsync("od.project-browser.select", "ReadOnlyProject", name, true)).GetProperty("success").GetBoolean());
        await app.InvokeAsync("od.ilspy.search", "Second");
        await ChooseInProjectsAsync("ReadOnlyFolder", "ICSharpCode.ILSpyAddIn.Commands.SearchInNamespaceCommand", "DebugTestApp");
        Assert.Equal("Second innamespace:DebugTestApp", await TermAsync("innamespace:"));
    });

    [Fact]
    public Task MenuOfAnOpenAssembly_HasIlSpysEntries_AndItsLocalsTheirNames() => WithDebugTestAppAsync(async (name, file) =>
    {
        var menu = await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyProject", name);
        foreach (var command in new[] { "LoadDependencies", "CreateDiagram", "GeneratePdb", "SelectPdb", "OpenContainingFolder", "OpenCommandLine" })
            Assert.Contains($"ICSharpCode.ILSpyAddIn.Commands.{command}Command", menu.ToString());
        // The name is in the PDB beside the assembly only.
        Assert.Contains("string greeting = ", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        await ChooseInProjectsAsync("ReadOnlyProject", "ICSharpCode.ILSpyAddIn.Commands.LoadDependenciesCommand", name);
    });

    [Fact]
    public Task IlOfAMethod_OpensPlainAndWithItsCSharpCode() => WithDebugTestAppAsync(async (_, file) =>
    {
        foreach (var (item, name) in new[] { ("Show IL", "ComputeGreeting.il"), ("Show IL with C#", "ComputeGreeting.CSharp.il") })
        {
            await ChooseAsync(file, "ComputeGreeting(string", item);
            JsonElement view = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                view = await app.InvokeAsync("od.active-view");
                return view.ToString().Contains(name, StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(60)), $"{item} opened no {name}: {view}");
            var written = Assert.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file))!, "IL"), name, SearchOption.AllDirectories));
            var text = await File.ReadAllTextAsync(written, TestContext.Current.CancellationToken);
            Assert.Contains("IL_0000", text);
            Assert.Equal(item.EndsWith("C#", StringComparison.Ordinal), text.Contains("// \treturn ", StringComparison.Ordinal) || text.Contains("//     return ", StringComparison.Ordinal));
            await app.InvokeAsync("od.open-file", file);
        }
    });

    [Fact]
    public Task NameOfASymbol_IsCopied_AndItsDocumentationOffered() => WithDebugTestAppAsync(async (_, file) =>
    {
        // Not chosen here: it opens the browser.
        var menu = await app.InvokeAsync("od.editor.context-menu", file, 1, 1, "");
        Assert.Contains("Search Microsoft Docs...", menu.GetProperty("headers").EnumerateArray().Select(header => header.GetString()));
        if (!OperatingSystem.IsMacOS())
            return; // the clipboard is read with a tool of macOS
        var before = await RunAsync("pbpaste", null);
        try
        {
            await ChooseAsync(file, "ComputeGreeting(string", "Copy FQ Name");
            var copied = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (copied = await RunAsync("pbpaste", null)) == "DebugTestApp.Program.ComputeGreeting", TimeSpan.FromSeconds(30)), "Copied: " + copied);
        }
        finally
        {
            await RunAsync("pbcopy", before);
        }

        static async Task<string> RunAsync(string tool, string? input)
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool) { RedirectStandardInput = true, RedirectStandardOutput = true })!;
            if (input != null)
                await process.StandardInput.WriteAsync(input);
            process.StandardInput.Close();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return output;
        }
    });

    async Task<string> TermAsync(string part)
    {
        var term = "";
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            term = (await app.InvokeAsync("od.ilspy.search-term")).GetProperty("term").GetString()!.Trim();
            return term.Contains(part, StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(30)), $"The search is not limited by {part} but is '{term}'");
        return term;
    }

    /// <summary>Clicks an item of the editor's context menu with the caret on the text.</summary>
    async Task ChooseAsync(string file, string text, string item)
    {
        var lines = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
        var line = Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal));
        Assert.True(line >= 0, $"No {text} in {file}");
        var menu = await app.InvokeAsync("od.editor.context-menu", file, line + 1, lines[line].IndexOf(text, StringComparison.Ordinal) + 2, item);
        Assert.True(menu.GetProperty("invoked").GetBoolean(), menu.ToString());
    }

    async Task ChooseInProjectsAsync(string kind, string command, string name)
    {
        var started = await app.InvokeAsync("od.project-browser.invoke-context-menu", kind, command, name);
        Assert.True(started.GetProperty("started").GetBoolean(), started.ToString());
    }

    async Task WithDebugTestAppAsync(Func<string, string, Task> test)
    {
        var assembly = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
        Assert.True(File.Exists(assembly), $"Expected the DebugTestApp fixture to already be built at {assembly} (see prerequisites)");
        await app.InvokeAsync("od.open-file", assembly);
        JsonElement opened = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            opened = (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString()!.StartsWith("DebugTestApp", StringComparison.Ordinal));
            return opened.ValueKind == JsonValueKind.Object && opened.GetProperty("completed").GetBoolean() && opened.GetProperty("loaded").GetBoolean();
        }, TimeSpan.FromSeconds(90)), "The assembly never became a project: " + opened);
        var name = opened.GetProperty("name").GetString()!;
        try
        {
            var file = Path.Combine(opened.GetProperty("folder").GetString()!, "DebugTestApp", "Program.cs");
            await app.InvokeAsync("od.open-file", file);
            await test(name, file);
        }
        finally
        {
            await app.InvokeAsync("od.assembly-project.close", name);
        }
    }
}
