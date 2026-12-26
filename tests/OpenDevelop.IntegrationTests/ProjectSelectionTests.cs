using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>Several nodes selected in the Projects pad. od.project-browser.click and .right-click take the same way as the mouse, below its events.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class ProjectSelectionTests(OpenDevelopAppFixture app)
{
    [Fact]
    public Task ClicksWithModifiers_SelectSeveralNodes() => WithProjectAsync(async _ =>
    {
        // The highlight is what the user sees: every selected row has it and no other.
        await ClickAsync("A.cs", "", "A.cs");
        await ClickAsync("C.cs", "Control", "A.cs", "C.cs");
        await ClickAsync("B.cs", "Control", "A.cs", "B.cs", "C.cs");
        await ClickAsync("B.cs", "Control", "A.cs", "C.cs");
        await ClickAsync("D.cs", "", "D.cs");

        // Shift selects from the last node selected by itself, in both directions and again from there.
        await ClickAsync("B.cs", "Shift", "B.cs", "C.cs", "D.cs");
        await ClickAsync("E.cs", "Shift", "D.cs", "E.cs");

        // One of several keeps them all until the button is released, so that they can be dragged.
        Assert.Equal(["D.cs", "E.cs"], Names(await app.InvokeAsync("od.project-browser.click", "File", "D.cs", "", false)));
        await ClickAsync("D.cs", "", "D.cs");

        // The only one stays, so that there always is a current node.
        await ClickAsync("D.cs", "Control", "D.cs");
    });

    [Fact]
    public Task RightClick_KeepsASelectionItIsInAndEndsAnother() => WithProjectAsync(async _ =>
    {
        await ClickAsync("A.cs", "", "A.cs");
        await ClickAsync("B.cs", "Control", "A.cs", "B.cs");
        var menu = await app.InvokeAsync("od.project-browser.right-click", "File", "A.cs");
        Assert.Equal(["A.cs", "B.cs"], Names(menu));
        Assert.DoesNotContain("Rename", Ids(menu));

        menu = await app.InvokeAsync("od.project-browser.right-click", "File", "C.cs");
        Assert.Equal(["C.cs"], Names(menu));
        Assert.Contains("Rename", Ids(menu));
    });

    [Fact]
    public Task SelectedNodesThatGo_LeaveTheSelection() => WithProjectAsync(async folder =>
    {
        await ClickAsync("A.cs", "", "A.cs");
        await ClickAsync("B.cs", "Control", "A.cs", "B.cs");
        await ClickAsync("C.cs", "Control", "A.cs", "B.cs", "C.cs");
        File.Delete(Path.Combine(folder, "B.cs"));
        JsonElement selection = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => Names(selection = await app.InvokeAsync("od.project-browser.selection")).SequenceEqual(["A.cs", "C.cs"]), TimeSpan.FromSeconds(20)), selection.ToString());

        await app.InvokeAsync("od.close-solution");
        Assert.Empty(Names(await app.InvokeAsync("od.project-browser.selection")));
    });

    [Fact]
    public Task FileCommands_WorkOnEverySelectedFile() => WithProjectAsync(async folder =>
    {
        // Only what works on all of them is offered.
        await ClickAsync("A.cs", "", "A.cs");
        await ClickAsync("C.cs", "Shift", "A.cs", "B.cs", "C.cs");
        Assert.Equal(["Open", "ExcludeFromProject", "Cut", "Copy", "Delete", "RemoveFromProject", "CopyPath"], Ids(await app.InvokeAsync("od.project-browser.right-click", "File", "B.cs")));
        await app.InvokeAsync("od.project-browser.click", "Project", "Several", "Control");
        Assert.Equal(["CopyPath"], Ids(await app.InvokeAsync("od.project-browser.right-click", "File", "B.cs")));

        // Open.
        await SelectAsync("A.cs", "B.cs");
        await RunAsync("A.cs", "Open");
        foreach (string name in new[] { "A.cs", "B.cs" })
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await app.InvokeAsync("od.document-tabs.query")).ToString().Contains(name, StringComparison.Ordinal), TimeSpan.FromSeconds(20)), name + " is not open");

        // Excluded: out of the project, still on disk.
        string project = Path.Combine(folder, "Several.csproj");
        await RunAsync("A.cs", "ExcludeFromProject");
        await WaitForAsync(() => File.ReadAllText(project) is var text && text.Contains("Remove=\"A.cs\"", StringComparison.Ordinal) && text.Contains("Remove=\"B.cs\"", StringComparison.Ordinal), () => File.ReadAllText(project));
        Assert.True(File.Exists(Path.Combine(folder, "A.cs")) && File.Exists(Path.Combine(folder, "B.cs")));

        // A folder and a file in it: the folder is copied once, with the file.
        await app.InvokeAsync("od.project-browser.select", "Folder", "Sub", true);
        await SelectAsync("C.cs", "Inner.cs");
        await app.InvokeAsync("od.project-browser.click", "Folder", "Sub", "Control");
        await RunAsync("C.cs", "Copy");
        JsonElement paste = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (paste = await app.InvokeAsync("od.project-browser.invoke-context-menu", "Folder", "Paste", "Target")).GetProperty("started").GetBoolean(), TimeSpan.FromSeconds(10)), paste.ToString());
        await WaitForAsync(() => File.Exists(Path.Combine(folder, "Target", "C.cs")) && File.Exists(Path.Combine(folder, "Target", "Sub", "Inner.cs")), () => Tree(folder));
        Assert.False(File.Exists(Path.Combine(folder, "Target", "Inner.cs")), Tree(folder));

        // One question for both, and "no" deletes neither. The first deletion of a user asks where deleted files go (1: nowhere).
        await SelectAsync("D.cs", "E.cs");
        await app.InvokeAsync("od.test.queue-dialog-answer", "button", "[\"2\"]");
        await app.InvokeAsync("od.test.queue-dialog-answer", "question", "[\"no\"]");
        await RunAsync("D.cs", "Delete");
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.True(File.Exists(Path.Combine(folder, "D.cs")) && File.Exists(Path.Combine(folder, "E.cs")));
        await app.InvokeAsync("od.test.clear-dialog-answers");
        await app.InvokeAsync("od.test.queue-dialog-answer", "button", "[\"1\"]");
        await app.InvokeAsync("od.test.queue-dialog-answer", "question", "[\"yes\"]");
        await PressDeleteAsync();
        await WaitForAsync(() => !File.Exists(Path.Combine(folder, "D.cs")) && !File.Exists(Path.Combine(folder, "E.cs")), () => Tree(folder));
        // A project that takes every file says nothing about one that is gone.
        Assert.DoesNotContain("D.cs", File.ReadAllText(project));
        Assert.DoesNotContain("E.cs", File.ReadAllText(project));
        Assert.True(File.Exists(Path.Combine(folder, "C.cs")));

        // The last file of a folder: the folder stays, named in the project. Deleted itself, it is gone from both.
        await app.InvokeAsync("od.project-browser.click", "File", "Inner.cs");
        await app.InvokeAsync("od.test.queue-dialog-answer", "question", "[\"yes\"]");
        await PressDeleteAsync();
        await WaitForAsync(() => !File.Exists(Path.Combine(folder, "Sub", "Inner.cs")) && File.ReadAllText(project).Contains("<Folder Include=\"Sub\\\"", StringComparison.Ordinal), () => File.ReadAllText(project));
        await app.InvokeAsync("od.project-browser.click", "Folder", "Sub");
        Assert.Equal(["Sub"], Names(await app.InvokeAsync("od.project-browser.selection")));
        await app.InvokeAsync("od.test.queue-dialog-answer", "question", "[\"yes\"]");
        await PressDeleteAsync();
        await WaitForAsync(() => !Directory.Exists(Path.Combine(folder, "Sub")) && !File.ReadAllText(project).Contains("<Folder", StringComparison.Ordinal), () => File.ReadAllText(project));

        // The solution is its file.
        await app.InvokeAsync("od.project-browser.click", "Solution", "Several");
        await app.InvokeAsync("od.test.queue-dialog-answer", "input", "[\"Renamed\"]");
        var pressed = await app.InvokeAsync("od.keybindings.invoke", "F2", true);
        Assert.True(pressed.GetProperty("executed").GetBoolean(), pressed.ToString());
        await WaitForAsync(() => File.Exists(Path.Combine(folder, "Renamed.slnx")) && !File.Exists(Path.Combine(folder, "Several.slnx")), () => Tree(folder));
        Assert.True((await app.InvokeAsync("od.project-browser.click", "Solution", "Renamed")).GetProperty("success").GetBoolean());
    });

    // With the real mouse and keyboard, which the other tests go below of.
    // DevFlow holds a key down on macOS only (as in WpfStripEditingTests).
    [Fact]
    public Task MouseAndKeys_SelectSeveralNodes() => !OperatingSystem.IsMacOS() ? Task.CompletedTask : WithProjectAsync(async folder =>
    {
        await app.InvokeAsync("od.activate");
        await ClickRowAsync("A.cs");
        await WaitForSelectionAsync("A.cs");
        await HoldAsync("ctrl", () => ClickRowAsync("C.cs"));
        await WaitForSelectionAsync("A.cs", "C.cs");
        await HoldAsync("shift", () => ClickRowAsync("E.cs"));
        await WaitForSelectionAsync("C.cs", "D.cs", "E.cs");

        // Pressing on one of them keeps the others, so that all can be dragged; releasing it ends the selection.
        var (x, y) = await RowAsync("D.cs");
        Assert.True((await app.PressPointerAsync(x, y)).GetProperty("ok").GetBoolean());
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(["C.cs", "D.cs", "E.cs"], Names(await app.InvokeAsync("od.project-browser.selection")));
        await app.ReleasePointerAsync(x, y);
        await WaitForSelectionAsync("D.cs");

        // The arrow keys with Shift, over the first one and back.
        await HoldAsync("shift", async () => { await KeyAsync("up"); await KeyAsync("up"); });
        await WaitForSelectionAsync("B.cs", "C.cs", "D.cs");
        await HoldAsync("shift", async () => { foreach (string key in new[] { "down", "down", "down" }) await KeyAsync(key); });
        await WaitForSelectionAsync("D.cs", "E.cs");
        await KeyAsync("up");
        await WaitForSelectionAsync("D.cs");

        // Both are dragged: an editor opens the files dropped on it. The click on B has shown that one already.
        await app.InvokeAsync("od.open-file", Path.Combine(folder, "E.cs"));
        JsonElement line = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (line = await app.InvokeAsync("od.editor.icon-bar-line-point", 1)).TryGetProperty("x", out _), TimeSpan.FromSeconds(20)), line.ToString());
        await ClickRowAsync("B.cs");
        await HoldAsync("ctrl", () => ClickRowAsync("D.cs"));
        await WaitForSelectionAsync("B.cs", "D.cs");
        (x, y) = await RowAsync("B.cs");
        Assert.False(IsOpen(await app.InvokeAsync("od.document-tabs.query"), "D.cs"));
        Assert.True((await app.PressPointerAsync(x, y)).GetProperty("ok").GetBoolean());
        await app.DragPointerInStepsAsync(x, y, line.GetProperty("x").GetDouble() + 150, line.GetProperty("y").GetDouble());
        JsonElement tabs = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => IsOpen(tabs = await app.InvokeAsync("od.document-tabs.query"), "D.cs"), TimeSpan.FromSeconds(10)), tabs.ToString());
        Assert.True(IsOpen(tabs, "B.cs"), tabs.ToString());

        static bool IsOpen(JsonElement tabs, string name) => tabs.GetProperty("tabs").EnumerateArray().Any(tab => tab.GetProperty("title").GetString() == name);

        async Task<(double, double)> RowAsync(string name)
        {
            var row = (await app.InvokeAsync("od.project-browser.selection")).GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("name").GetString() == name);
            return (row.GetProperty("x").GetDouble(), row.GetProperty("y").GetDouble());
        }

        async Task ClickRowAsync(string name)
        {
            var (left, top) = await RowAsync(name);
            // The button is let go when the window has the press: right after the window came to the front, a release that
            // follows at once can get lost, and the next move is then a drag.
            await app.InvokeAsync("od.pointer-events", true);
            Assert.True((await app.PressPointerAsync(left, top, ensureForeground: false)).GetProperty("ok").GetBoolean());
            bool pressed = await OpenDevelopAppFixture.PollUntilAsync(async () => (await app.InvokeAsync("od.pointer-events", false)).GetProperty("count").GetInt32() > 0, TimeSpan.FromSeconds(5), initialDelayMs: 50, maxDelayMs: 200);
            await app.ReleasePointerAsync(left, top);
            JsonElement delivered = default;
            Assert.True(pressed && await OpenDevelopAppFixture.PollUntilAsync(async () => (delivered = await app.InvokeAsync("od.pointer-events", false)).GetProperty("releases").GetArrayLength() > 0, TimeSpan.FromSeconds(5), initialDelayMs: 50, maxDelayMs: 200), $"The click on {name} did not arrive: {delivered}");
            await Task.Delay(700, TestContext.Current.CancellationToken); // not a double click with the next one
        }

        async Task KeyAsync(string key)
        {
            Assert.True((await app.KeyDownAsync(key, ensureForeground: false)).GetProperty("ok").GetBoolean());
            await app.KeyUpAsync(key);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        async Task HoldAsync(string key, Func<Task> action)
        {
            Assert.True((await app.KeyDownAsync(key)).GetProperty("ok").GetBoolean());
            // A press before the application has seen the key would count as one without it.
            JsonElement held = default;
            bool seen = await OpenDevelopAppFixture.PollUntilAsync(async () => (held = await app.InvokeAsync("od.keyboard.modifiers")).GetProperty(key == "ctrl" ? "control" : key).GetBoolean(), TimeSpan.FromSeconds(3), initialDelayMs: 50, maxDelayMs: 200);
            try { Assert.True(seen, held.ToString()); await action(); }
            finally { await app.KeyUpAsync(key); }
        }

        async Task WaitForSelectionAsync(params string[] names)
        {
            JsonElement selection = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => Names(selection = await app.InvokeAsync("od.project-browser.selection")).SequenceEqual(names), TimeSpan.FromSeconds(5)),
                $"Expected {string.Join(", ", names)}: {selection}\nPointer: {await app.InvokeAsync("od.pointer-events", false)}");
        }
    });

    [Fact]
    public Task References_AreRemovedTogether() => WithProjectAsync(async folder =>
    {
        string project = Path.Combine(folder, "Several.csproj");
        string library = await NameAsync("ProjectReference"), package = await NameAsync("PackageReference");
        // An assembly is shown with its own name, or with its path while it is not there; neither is what the project file calls it.
        string assembly = await NameAsync("Reference", "xunit.v3.core"), missing = await NameAsync("Reference", Path.Combine(folder, "lib"));
        await app.InvokeAsync("od.project-browser.sticky-layout", null, true); // expands the tree
        await app.InvokeAsync("od.project-browser.select", "ProjectReference", library);
        Assert.Equal(2, Names(await app.InvokeAsync("od.project-browser.click", "PackageReference", package, "Control")).Length);
        Assert.Equal(3, Names(await app.InvokeAsync("od.project-browser.click", "Reference", assembly, "Control")).Length);
        Assert.Equal(4, Names(await app.InvokeAsync("od.project-browser.click", "Reference", missing, "Control")).Length);
        var menu = await app.InvokeAsync("od.project-browser.right-click", "PackageReference", package, "RemoveReference");
        Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
        await WaitForAsync(() => File.ReadAllText(project) is var text && !text.Contains("Library.csproj", StringComparison.Ordinal) && !text.Contains("Some.", StringComparison.Ordinal), () => File.ReadAllText(project));

        async Task<string> NameAsync(string kind, string? prefix = null)
        {
            JsonElement node = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (node = await app.InvokeAsync("od.project-browser.node", kind, prefix)).GetProperty("found").GetBoolean(), TimeSpan.FromSeconds(20)), $"No {kind} {prefix}");
            return node.GetProperty("name").GetString()!;
        }
    }, """
              <ItemGroup>
                <ProjectReference Include="..\Library\Library.csproj" />
                <PackageReference Include="Some.Package" Version="1.0.0" />
                <Reference Include="Some.Assembly"><HintPath>lib\Real.dll</HintPath></Reference>
                <Reference Include="Some.Other"><HintPath>lib\Missing.dll</HintPath></Reference>
              </ItemGroup>
        """);

    [Fact]
    public async Task TwoSelectedAssemblies_CanBeComparedAndClosed()
    {
        string first = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
        string second = typeof(Assert).Assembly.Location;
        await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Services.ProjectBrowserPad");
        await app.InvokeAsync("od.open-file", first);
        await app.InvokeAsync("od.open-file", second);
        string[] open = [];
        string saved = Path.Combine(Path.GetTempPath(), "od-solution-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (open = await OpenAsync()).Length == 2, TimeSpan.FromSeconds(60)), string.Join(", ", open));
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => Names(await app.InvokeAsync("od.project-browser.click", "ReadOnlyProject", open[0])).SequenceEqual([open[0]]), TimeSpan.FromSeconds(30)), "Cannot select " + open[0]);
            Assert.Equal(2, Names(await app.InvokeAsync("od.project-browser.click", "ReadOnlyProject", open[1], "Control")).Length);

            const string Commands = "OpenDevelop.AssemblyProjects.";
            var menu = await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyProject", open[0]);
            Assert.Equal([Commands + "CompareSelectedAssembliesCommand", Commands + "SaveSolutionCommand", Commands + "CloseAssemblyCommand"], Ids(menu));

            // The dialog's answer; then both are written as the projects of one solution.
            string solution = Path.Combine(Directory.CreateDirectory(saved).FullName, "Two.sln");
            await app.InvokeAsync("od.test.queue-dialog-answer", "files", JsonSerializer.Serialize(new[] { solution }));
            await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyProject", open[0], Commands + "SaveSolutionCommand");
            string prompts = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (prompts += (await app.InvokeAsync("od.test.suppressed-dialogs", true)).ToString()).Contains("Two.sln"), TimeSpan.FromSeconds(120)), "Nothing was said about the solution: " + prompts);
            string written = File.ReadAllText(solution);
            Assert.All(open, name => Assert.True(Directory.EnumerateFiles(saved, "*.csproj", SearchOption.AllDirectories).Any(file => name.StartsWith(Path.GetFileNameWithoutExtension(file), StringComparison.Ordinal) && written.Contains(Path.GetFileName(file))), name + " is not in " + written));

            await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyProject", open[0], Commands + "CompareSelectedAssembliesCommand");
            // The first row of the comparison: "left -> right".
            string tree = "";
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => System.Text.RegularExpressions.Regex.IsMatch(tree = (await app.GetUITreeAsync()).GetRawText(), "DebugTestApp, [^\"]* xunit.v3.assert, |xunit.v3.assert, [^\"]* DebugTestApp, "), TimeSpan.FromSeconds(60)), "No comparison is shown");

            var closing = await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyProject", open[0], Commands + "CloseAssemblyCommand");
            Assert.True(closing.GetProperty("success").GetBoolean(), closing.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await OpenAsync()).Length == 0, TimeSpan.FromSeconds(30)), "Not both are closed");
        }
        finally
        {
            await app.InvokeAsync("od.test.clear-dialog-answers");
            foreach (var name in await OpenAsync())
                await app.InvokeAsync("od.assembly-project.close", name);
            if (Directory.Exists(saved))
                Directory.Delete(saved, recursive: true);
        }

        async Task<string[]> OpenAsync()
            => (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).ToArray();
    }

    [Fact]
    public async Task SelectedTablesOfIlSpy_OpenInTabsOfTheirOwn()
    {
        await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Services.ProjectBrowserPad");
        await app.InvokeAsync("od.open-file", typeof(Assert).Assembly.Location);
        string name = "";
        try
        {
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                name = (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray().Select(a => a.GetProperty("name").GetString()!).FirstOrDefault() ?? "";
                return name.Length > 0 && await ExpandAsync("ReadOnlyProject", name) && await ExpandAsync("ReadOnlyNode", "Metadata")
                    && Names(await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", "DOS Header")).SequenceEqual(["DOS Header"]);
            }, TimeSpan.FromSeconds(60)), "No DOS Header node below " + name);
            Assert.Equal(["DOS Header", "COFF Header"], Names(await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", "COFF Header", "Control")));

            // ILSpy's own menu for both. "Decompile" is for one node.
            var menu = await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyNode", "DOS Header", "Decompile to new tab");
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            Assert.Equal(["DOS Header", "COFF Header"], Names(menu));
            // Each is a table, in a tab of its own.
            string[] tabs = [];
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (tabs = [.. (await app.InvokeAsync("od.document-tabs.query")).GetProperty("tabs").EnumerateArray().Select(t => t.GetProperty("title").GetString()!)])
                .Intersect(["DOS Header", "COFF Header"]).Count() == 2, TimeSpan.FromSeconds(20)), string.Join(", ", tabs));
            // The tab is there before the table in it is drawn.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await app.GetUITreeAsync()).GetRawText().Contains("Pointer to Symbol Table", StringComparison.Ordinal), TimeSpan.FromSeconds(10)), "The COFF header is not shown");

            // With the assembly there is nothing that works on all.
            Assert.Equal(3, Names(await app.InvokeAsync("od.project-browser.click", "ReadOnlyProject", name, "Control")).Length);
            Assert.Empty(Ids(await app.InvokeAsync("od.project-browser.right-click", "ReadOnlyProject", name)));
        }
        finally
        {
            await app.InvokeAsync("od.assembly-project.close", name);
        }

        async Task<bool> ExpandAsync(string kind, string node)
            => (await app.InvokeAsync("od.project-browser.select", kind, node, true)).GetProperty("success").GetBoolean();
    }

    async Task ClickAsync(string name, string modifiers, params string[] expected)
    {
        var selection = await app.InvokeAsync("od.project-browser.click", "File", name, modifiers);
        Assert.Equal(expected, Names(selection));
        Assert.True(selection.GetProperty("current").GetString() == name || !expected.Contains(name), selection.ToString());
        Assert.Equal(selection.GetProperty("current").GetString(), selection.GetProperty("treeSelects").GetString());
        Assert.Equal(expected, selection.GetProperty("highlighted").EnumerateArray().Select(n => n.GetString()));
    }

    async Task SelectAsync(string first, string second)
    {
        // The command before may still rebuild the tree, which ends a selection.
        JsonElement selection = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            await app.InvokeAsync("od.project-browser.click", "File", first);
            await app.InvokeAsync("od.project-browser.click", "File", second, "Control");
            return Names(selection = await app.InvokeAsync("od.project-browser.selection")).Length == 2;
        }, TimeSpan.FromSeconds(10)), selection.ToString());
    }

    async Task RunAsync(string node, string id)
    {
        var started = await app.InvokeAsync("od.project-browser.right-click", "File", node, id);
        Assert.True(started.GetProperty("success").GetBoolean(), started.ToString());
    }

    async Task PressDeleteAsync()
    {
        var pressed = await app.InvokeAsync("od.keybindings.invoke", "Delete", true);
        Assert.True(pressed.GetProperty("executed").GetBoolean(), pressed.ToString());
    }

    static async Task WaitForAsync(Func<bool> condition, Func<string> state)
        => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => Task.FromResult(condition()), TimeSpan.FromSeconds(20)), state());

    static string Tree(string folder) => string.Join("\n", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)));

    static string[] Names(JsonElement selection)
        => selection.TryGetProperty("nodes", out var nodes) ? nodes.EnumerateArray().Select(n => n.GetString()!).ToArray() : [selection.ToString()];

    static string[] Ids(JsonElement menu)
        => menu.GetProperty("items").EnumerateArray().Where(i => i.TryGetProperty("id", out _)).Select(i => i.GetProperty("id").GetString()!).ToArray();

    async Task WithProjectAsync(Func<string, Task> test, string items = "")
    {
        string folder = Path.Combine(Path.GetTempPath(), "od-several-nodes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(folder, "Sub"));
        File.WriteAllText(Path.Combine(folder, "Several.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <Compile Update="Between.cs"><Visible>false</Visible></Compile>
              </ItemGroup>
            {items}
            </Project>
            """);
        foreach (string name in new[] { "A", "B", "C", "D", "E" })
            File.WriteAllText(Path.Combine(folder, name + ".cs"), $"class {name} {{}}\n");
        // Hidden by the project: selecting from A to C must not find it.
        File.WriteAllText(Path.Combine(folder, "Between.cs"), "class Between {}\n");
        File.WriteAllText(Path.Combine(folder, "Sub", "Inner.cs"), "class Inner {}\n");
        Directory.CreateDirectory(Path.Combine(folder, "Target"));
        File.WriteAllText(Path.Combine(folder, "Target", "There.cs"), "class There {}\n");
        Directory.CreateDirectory(Path.Combine(folder, "lib"));
        File.Copy(typeof(FactAttribute).Assembly.Location, Path.Combine(folder, "lib", "Real.dll"));
        File.WriteAllText(Path.Combine(folder, "Several.slnx"), "<Solution>\n  <Project Path=\"Several.csproj\" />\n</Solution>\n");
        try
        {
            await app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Services.ProjectBrowserPad");
            Assert.True((await app.InvokeAsync("od.open-solution", Path.Combine(folder, "Several.slnx"))).GetProperty("success").GetBoolean());
            JsonElement row = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                await app.InvokeAsync("od.project-browser.select", "Solution", null, true);
                await app.InvokeAsync("od.project-browser.select", "Project", "Several", true);
                row = await app.InvokeAsync("od.project-browser.click", "File", "E.cs");
                return row.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(30)), row.ToString());
            await test(folder);
        }
        finally
        {
            await app.InvokeAsync("od.test.clear-dialog-answers");
            await app.InvokeAsync("od.close-solution");
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
        }
    }
}
