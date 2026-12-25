using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>What the Projects pad shows below an open assembly beside its code, and what opening it shows.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DecompilerNodeTests(OpenDevelopAppFixture app)
{
    [Fact]
    public Task MetadataOfAnOpenAssembly_IsBelowItAndOpensInADocument() => WithMetadataAsync(async () =>
    {
        var panes = (await app.InvokeAsync("od.layout.tool-panes")).ToString();
        Assert.True(await SelectAsync("ReadOnlyNode", "DOS Header", expand: false), "No DOS Header node");
        var opened = await app.InvokeAsync("od.project-browser.open-selected");
        Assert.Equal("NodeViewContent", opened.GetProperty("activeView").GetString());

        // ILSpy's own panes stay away.
        Assert.Equal(panes, (await app.InvokeAsync("od.layout.tool-panes")).ToString());
    });

    [Fact]
    public Task TypesAndMembersOfAnOpenAssembly_AreBelowItsNamespaceAndOpenTheirFile() => WithMetadataAsync(async () =>
    {
        await ExpandAsync("DebugTestApp");
        await ExpandAsync("Program");
        await ExpandAsync("Base Types");
        JsonElement baseTypes = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (baseTypes = await NodeAsync("ReadOnlyNode", "Base Types")).GetProperty("childNames")
            .EnumerateArray().Any(child => child.GetString()!.EndsWith("Object", StringComparison.OrdinalIgnoreCase)), TimeSpan.FromSeconds(30)), baseTypes.ToString());

        var children = await ChildrenAsync("Program");
        string member = children.Single(name => name.StartsWith("ComputeGreeting(", StringComparison.Ordinal));
        Assert.True(await SelectAsync("ReadOnlyNode", member, expand: false));
        await app.InvokeAsync("od.project-browser.open-selected");
        JsonElement view = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (view = await app.InvokeAsync("od.active-view")).TryGetProperty("caretLineText", out var line)
            && line.GetString()?.Contains("string ComputeGreeting(") == true, TimeSpan.FromSeconds(30)), view.ToString());
        Assert.EndsWith("Program.cs", view.GetProperty("fileName").GetString());

        // ILSpy's entries for a member, and for two of them.
        var menu = (await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyNode", member)).ToString();
        Assert.Contains("Analyze", menu);
        Assert.Contains("Decompile to new tab", menu);
        Assert.Contains("Save Code", menu);
    });

    [Fact]
    public Task ClickOnAMember_MarksItsFileInSourceAndKeepsTheSelection() => WithMetadataAsync(async () =>
    {
        Assert.False((await NodeAsync("ReadOnlySource", "Source")).GetProperty("isExpanded").GetBoolean());
        await ExpandAsync("DebugTestApp");
        await ExpandAsync("Program");
        string member = (await ChildrenAsync("Program")).Single(name => name.StartsWith("ComputeGreeting(", StringComparison.Ordinal));
        var clicked = await app.InvokeAsync("od.project-browser.click", "ReadOnlyNode", member);
        Assert.False(clicked.TryGetProperty("error", out _), clicked.ToString());
        Assert.True((await NodeAsync("ReadOnlySource", "Source")).GetProperty("isExpanded").GetBoolean());
        var file = await NodeAsync("ReadOnlyFile", "Program.cs");
        Assert.True(file.GetProperty("isMarked").GetBoolean(), file.ToString());
        Assert.False(file.GetProperty("isSelected").GetBoolean(), file.ToString());
        Assert.True((await NodeAsync("ReadOnlyNode", member)).GetProperty("isSelected").GetBoolean());

        var invoked = await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyNode", "Show in Source", member);
        Assert.True(invoked.GetProperty("started").GetBoolean(), invoked.ToString());
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (file = await NodeAsync("ReadOnlyFile", "Program.cs")).GetProperty("isSelected").GetBoolean(), TimeSpan.FromSeconds(10)), file.ToString());
        var selection = await app.InvokeAsync("od.project-browser.selection");
        Assert.Equal("Program.cs", selection.GetProperty("treeSelects").GetString());
    });

    [Fact]
    public Task AnotherAssemblyAndTheActiveEditor_LeaveWhatIsExpanded() => WithMetadataAsync(async () =>
    {
        await ExpandAsync("DebugTestApp");
        await ExpandAsync("Program");
        await ChildrenAsync("Program");
        string other = typeof(Assert).Assembly.Location;
        await app.InvokeAsync("od.open-file", other);
        string? opened = null;
        try
        {
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (opened = (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray()
                .Select(assembly => assembly.GetProperty("name").GetString()!).FirstOrDefault(name => name.StartsWith("xunit", StringComparison.Ordinal))) != null
                && (await NodeAsync("ReadOnlyProject", opened)).GetProperty("found").GetBoolean(), TimeSpan.FromSeconds(60)), "The other assembly is not in the pad");
            var program = await NodeAsync("ReadOnlyNode", "Program");
            Assert.True(program.GetProperty("isExpanded").GetBoolean(), program.ToString());
            Assert.True(program.GetProperty("children").GetInt32() > 1, program.ToString());
        }
        finally
        {
            if (opened != null)
                await app.InvokeAsync("od.assembly-project.close", opened);
        }
        Assert.True((await NodeAsync("ReadOnlyNode", "Program")).GetProperty("isExpanded").GetBoolean());

        // The file of the active editor is marked, and Source stays closed.
        Assert.True(await SelectAsync("ReadOnlyNode", "Program", expand: false));
        await app.InvokeAsync("od.project-browser.open-selected");
        JsonElement file = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (file = await NodeAsync("ReadOnlyFile", "Program.cs")).GetProperty("isMarked").GetBoolean(), TimeSpan.FromSeconds(30)), file.ToString());
        Assert.False((await NodeAsync("ReadOnlySource", "Source")).GetProperty("isExpanded").GetBoolean());
    });

    // The tree toggles a node on a double click by itself.
    [Fact]
    public Task DoubleClick_OpensATypeWithoutTogglingItAndTogglesANamespace() => WithMetadataAsync(async () =>
    {
        await ExpandAsync("DebugTestApp");
        await ExpandAsync("Program");
        await DoubleClickAsync("Program");
        JsonElement view = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (view = await app.InvokeAsync("od.active-view")).TryGetProperty("fileName", out var file)
            && file.GetString()?.EndsWith("Program.cs", StringComparison.Ordinal) == true, TimeSpan.FromSeconds(30)), view.ToString());
        Assert.True((await NodeAsync("ReadOnlyNode", "Program")).GetProperty("isExpanded").GetBoolean());

        await DoubleClickAsync("DebugTestApp");
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await NodeAsync("ReadOnlyNode", "DebugTestApp")).GetProperty("isExpanded").GetBoolean(), TimeSpan.FromSeconds(10)), "The namespace is still expanded");

        async Task DoubleClickAsync(string name)
        {
            var clicked = await app.InvokeAsync("od.project-browser.double-click", "ReadOnlyNode", name);
            Assert.True(clicked.GetProperty("success").GetBoolean(), clicked.ToString());
        }
    });

    [Fact]
    public Task ApiVisibility_HidesTypesAndKeepsWhatIsExpanded() => WithMetadataAsync(async () =>
    {
        await ExpandAsync("DebugTestApp");
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Program", expand: false), TimeSpan.FromSeconds(30)));
        string before = (await app.InvokeAsync("od.ilspy.api-visibility", "")).GetProperty("level").GetString()!;
        try
        {
            await app.InvokeAsync("od.ilspy.api-visibility", "PublicOnly");
            // Program is internal.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !await SelectAsync("ReadOnlyNode", "Program", expand: false), TimeSpan.FromSeconds(30)), "Program is still shown");
            Assert.True((await NodeAsync("ReadOnlyNode", "Metadata")).GetProperty("isExpanded").GetBoolean());
        }
        finally
        {
            await app.InvokeAsync("od.ilspy.api-visibility", before);
        }
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await SelectAsync("ReadOnlyNode", "DebugTestApp", expand: true) && await SelectAsync("ReadOnlyNode", "Program", expand: false), TimeSpan.FromSeconds(30)), "Program did not come back");
    });

    Task<JsonElement> NodeAsync(string kind, string name) => app.InvokeAsync("od.project-browser.node", kind, name);

    async Task ExpandAsync(string node)
        => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", node, expand: true), TimeSpan.FromSeconds(30)), "No node " + node);

    async Task<string[]> ChildrenAsync(string node)
    {
        string[] names = [];
        await OpenDevelopAppFixture.PollUntilAsync(async () => (names = (await app.InvokeAsync("od.project-browser.node", "ReadOnlyNode", node)).GetProperty("childNames")
            .EnumerateArray().Select(child => child.GetString()!).ToArray()).Length > 1, TimeSpan.FromSeconds(30));
        return names;
    }

    [Fact]
    public Task MenuOfANode_IsIlSpysAndOpensANewTab() => WithMetadataAsync(async () =>
    {
        var menu = await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyNode", "DOS Header");
        var labels = menu.GetProperty("items").EnumerateArray().Where(i => i.TryGetProperty("label", out _)).Select(i => i.GetProperty("label").GetString()).ToArray();
        Assert.Contains("Decompile to new tab", labels);
        Assert.Contains("_Save Code...", labels);

        Assert.True(await SelectAsync("ReadOnlyNode", "DOS Header", expand: false));
        await app.InvokeAsync("od.project-browser.open-selected");
        int before = await TabsAsync();
        // The node that is shown already, then another one: a tab each.
        foreach (var (node, tabs) in new[] { ("DOS Header", before + 1), ("COFF Header", before + 2) })
        {
            var invoked = await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyNode", "Decompile to new tab", node);
            Assert.True(invoked.GetProperty("started").GetBoolean(), invoked.ToString());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await TabsAsync() == tabs, TimeSpan.FromSeconds(10)), $"{node}: {await TabsAsync()} tabs, not {tabs}");
        }
    });

    [Fact]
    public async Task SymbolFile_IsAProjectOfItsOwnAndCanBeClosed()
    {
        var symbols = Path.ChangeExtension(Assembly, ".pdb");
        await app.InvokeAsync("od.open-file", symbols);
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyProject", "DebugTestApp.pdb", expand: true), TimeSpan.FromSeconds(30)), "No project for the .pdb");
        try
        {
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await SelectAsync("ReadOnlyNode", "Tables", expand: false)
                || await SelectAsync("ReadOnlyNode", "Metadata", expand: true), TimeSpan.FromSeconds(30)), "The .pdb shows no metadata");
        }
        finally
        {
            await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyProject", "OpenDevelop.AssemblyProjects.CloseAssemblyCommand", "DebugTestApp.pdb");
        }
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !await SelectAsync("ReadOnlyProject", "DebugTestApp.pdb", expand: false), TimeSpan.FromSeconds(10)), "The .pdb did not close");
    }

    [Fact]
    public Task TargetFrameworkOfAnOpenAssembly_CanBeSetAndReset() => WithMetadataAsync(async () =>
    {
        var menu = await MenuIdsAsync("DebugTestApp");
        Assert.Contains("ICSharpCode.ILSpyAddIn.Commands.SetTargetFrameworkCommand", menu);
        Assert.Contains("ICSharpCode.ILSpyAddIn.Commands.ResetTargetFrameworkCommand", menu);
        Assert.DoesNotContain("ICSharpCode.ILSpyAddIn.Commands.ExtractAllCommand", menu);
        string before = await FolderAsync();
        try
        {
            await app.InvokeAsync("od.assembly-project.set-target-framework", Assembly, ".NETCoreApp,Version=v8.0");
            Assert.NotEqual(before, await FolderAsync());
            await ShowsFrameworkAsync(".NETCoreApp,Version=v8.0");
        }
        finally
        {
            await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyProject", "ICSharpCode.ILSpyAddIn.Commands.ResetTargetFrameworkCommand", await ProjectAsync("DebugTestApp"));
        }
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await FolderAsync() == before, TimeSpan.FromSeconds(30)), "The framework is not reset");
        await ShowsFrameworkAsync(".NETCoreApp,Version=v10.0");
    });

    // The node of the references says which framework they are looked for in.
    async Task ShowsFrameworkAsync(string framework)
    {
        string shown = "";
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            if (!await SelectAsync("ReadOnlyNode", "References", expand: false))
            {
                await SelectAsync("ReadOnlyProject", await ProjectAsync("DebugTestApp"), expand: true);
                return false;
            }
            await app.InvokeAsync("od.project-browser.open-selected");
            shown = (await app.InvokeAsync("od.ilspy.status")).ToString();
            return shown.Contains("Detected TargetFramework-Id: " + framework);
        }, TimeSpan.FromSeconds(60)), $"No {framework} in {shown}");
    }

    async Task<string> FolderAsync()
        => (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString()!.StartsWith("DebugTestApp", StringComparison.Ordinal)).GetProperty("folder").GetString()!;

    async Task<string> ProjectAsync(string start)
        => (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray()
            .Select(a => a.GetProperty("name").GetString()!).FirstOrDefault(n => n.StartsWith(start, StringComparison.Ordinal)) ?? start;

    async Task<string> MenuIdsAsync(string project)
    {
        var menu = await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyProject", await ProjectAsync(project));
        Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
        return menu.ToString();
    }

    [Fact]
    public async Task ProgramInASingleFile_ShowsWhatIsInItAndCanBeExtracted()
    {
        var folder = Directory.CreateTempSubdirectory("od-bundle-").FullName;
        var program = Path.Combine(folder, "OdSingleFile.exe");
        SingleFileBundleWriter.Write(program, (File.ReadAllBytes(Assembly), 1, "DebugTestApp.dll"), ("{ }"u8.ToArray(), 4, "OdSingleFile.runtimeconfig.json"));
        try
        {
            await app.InvokeAsync("od.open-file", program);
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => await SelectAsync("ReadOnlyNode", "OdSingleFile.runtimeconfig.json", expand: false)
                || await SelectAsync("ReadOnlyProject", "OdSingleFile.exe", expand: true) && false, TimeSpan.FromSeconds(30)), "The program does not show its files");
            Assert.Contains("ICSharpCode.ILSpyAddIn.Commands.ExtractAllCommand", await MenuIdsAsync("OdSingleFile.exe"));
            var entry = await app.InvokeAsync("od.project-browser.context-menu", "ReadOnlyNode", "OdSingleFile.runtimeconfig.json");
            Assert.Contains("Extract package entry", entry.ToString());
        }
        finally
        {
            await app.InvokeAsync("od.project-browser.invoke-context-menu", "ReadOnlyProject", "OpenDevelop.AssemblyProjects.CloseAssemblyCommand", "OdSingleFile.exe");
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task ChoosingAnAssemblyList_OpensItsAssembliesAndClosesTheOthers()
    {
        var other = typeof(Assert).Assembly.Location;
        await app.InvokeAsync("od.open-file", Assembly);
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (await OpenAsync()).Contains("DebugTestApp"), TimeSpan.FromSeconds(60)));
        string previous = (await app.InvokeAsync("od.ilspy.assembly-list", "Test list", other)).GetProperty("previous").GetString()!;
        try
        {
            string[] open = [];
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (open = await OpenAsync()).SequenceEqual(["xunit.v3.assert"]), TimeSpan.FromSeconds(60)), string.Join(", ", open));
            await app.InvokeAsync("od.ilspy.assembly-list", previous, "");
            // The list before still has the assembly that was open with it.
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => (open = await OpenAsync()).Contains("DebugTestApp") && !open.Contains("xunit.v3.assert"), TimeSpan.FromSeconds(60)), string.Join(", ", open));
            Assert.DoesNotContain("System.Private.CoreLib", open); // ILSpy fills an empty default list with assemblies of .NET
        }
        finally
        {
            await app.InvokeAsync("od.ilspy.assembly-list", previous, "");
            foreach (var assembly in (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray())
                await app.InvokeAsync("od.assembly-project.close", assembly.GetProperty("name").GetString()!);
        }

        async Task<string[]> OpenAsync()
            => (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray().Select(a => a.GetProperty("name").GetString()!.Split(' ')[0]).ToArray();
    }

    string Assembly => Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");

    async Task WithMetadataAsync(Func<Task> test)
    {
        var assembly = Assembly;
        Assert.True(File.Exists(assembly), $"Expected the DebugTestApp fixture to already be built at {assembly} (see prerequisites)");
        await app.InvokeAsync("od.open-file", assembly);
        string? name = null;
        try
        {
            JsonElement status = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                status = await app.InvokeAsync("od.assembly-project.status");
                name = status.GetProperty("assemblies").EnumerateArray().Select(a => a.GetProperty("name").GetString())
                    .FirstOrDefault(n => n!.StartsWith("DebugTestApp", StringComparison.Ordinal));
                return name != null && await SelectAsync("ReadOnlyProject", name, expand: true);
            }, TimeSpan.FromSeconds(60)), status.ToString());

            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "Metadata", expand: true), TimeSpan.FromSeconds(60)), "No Metadata node");
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => SelectAsync("ReadOnlyNode", "DOS Header", expand: false), TimeSpan.FromSeconds(10)), "No DOS Header node");
            await test();
        }
        finally
        {
            if (name != null)
                await app.InvokeAsync("od.assembly-project.close", name);
        }
    }

    async Task<int> TabsAsync()
        => (await app.InvokeAsync("od.document-tabs.query")).GetProperty("workbenchWindowCount").GetInt32();

    async Task<bool> SelectAsync(string kind, string name, bool expand)
        => (await app.InvokeAsync("od.project-browser.select", kind, name, expand)).GetProperty("success").GetBoolean();
}
