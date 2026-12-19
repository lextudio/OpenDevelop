using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

// The fixture is a folder, not an MSBuild solution: exercise the real File menu commands,
// Project Browser and document-close path together in one journey.
[Collection("20 General workbench fixture")]
public sealed class FolderWorkspaceTests : IAsyncDisposable
{
    readonly OpenDevelopAppFixture app;
    readonly string root = Path.Combine(Path.GetTempPath(), "FolderWorkspace-" + Guid.NewGuid().ToString("N"));
    const string Commands = "ICSharpCode.SharpDevelop.Project.Commands.";

    public FolderWorkspaceTests(OpenDevelopAppFixture app) => this.app = app;

    [Fact]
    public async Task FolderMenu_OpensFiles_CancelledSwitchPreservesWorkspace_AndSolutionReplacesIt()
    {
        var first = Path.Combine(root, "package-project");
        var second = Path.Combine(root, "typescript-project");
        var source = Path.Combine(first, "src", "index.ts");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        Directory.CreateDirectory(Path.Combine(first, "node_modules", "hidden"));
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "package.json"), "{}");
        File.WriteAllText(source, "const value = 1;\n");
        File.WriteAllText(Path.Combine(first, "node_modules", "hidden", "ignored.js"), "");
        File.WriteAllText(Path.Combine(second, "tsconfig.json"), "{}");
        File.WriteAllText(Path.Combine(second, "main.ts"), "export {};\n");

        var openedSolution = await app.ReopenSolutionAsync(app.SlnxFixturePath);
        Assert.True(openedSolution.GetProperty("success").GetBoolean(), openedSolution.ToString());
        Assert.True((await app.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());
        await app.InvokeAsync("od.file.edit-text", source, "// unsaved loose file\n");
        await Queue("save-changes", "cancel");
        await OpenFolder(first);
        Assert.True((await app.InvokeAsync("od.file.is-dirty", source)).GetProperty("isDirty").GetBoolean());
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "package-project")).GetProperty("found").GetBoolean());
        await app.InvokeAsync("od.file.revert-all-dirty");
        await OpenFolder(first);
        Assert.True((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "package-project")).GetProperty("found").GetBoolean());
        Assert.True((await app.InvokeAsync("od.project-browser.node", "WorkspaceFile", "index.ts")).GetProperty("found").GetBoolean());
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFile", "ignored.js")).GetProperty("found").GetBoolean());
        Assert.True((await app.InvokeAsync("od.project-browser.select", "WorkspaceFile", "index.ts")).GetProperty("success").GetBoolean());
        await app.InvokeAsync("od.project-browser.open-selected");
        Assert.Contains((await app.InvokeAsync("od.open-files")).GetProperty("files").EnumerateArray(),
            f => f.GetProperty("file").GetString() == source);
        await app.InvokeAsync("od.file.edit-text", source, "// dirty\n");
        await Queue("save-changes", "cancel");
        await OpenFolder(second);
        Assert.True((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "package-project")).GetProperty("found").GetBoolean());
        Assert.True((await app.InvokeAsync("od.file.is-dirty", source)).GetProperty("isDirty").GetBoolean());

        await app.InvokeAsync("od.file.revert-all-dirty");
        await OpenFolder(second);
        Assert.True((await app.InvokeAsync("od.project-browser.node", "WorkspaceFile", "main.ts")).GetProperty("found").GetBoolean());
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFile", "index.ts")).GetProperty("found").GetBoolean());
        openedSolution = await app.ReopenSolutionAsync(app.SlnxFixturePath);
        Assert.True(openedSolution.GetProperty("success").GetBoolean(), openedSolution.ToString());
        Assert.True((await app.InvokeAsync("od.project-browser.node", "Solution")).GetProperty("found").GetBoolean());
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "typescript-project")).GetProperty("found").GetBoolean());

        await OpenFolder(first);
        await Run("CloseFolderWorkspace");
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "package-project")).GetProperty("found").GetBoolean());
    }

    /// <summary>Like Solution Explorer, the Projects pad says it shows a folder and switches between the folder and its solutions.</summary>
    [Fact]
    public async Task ProjectsPadToolbar_ShowsTheFolderView_AndSwitchesToTheSolutionAndBack()
    {
        string folder = Path.Combine(root, "web-app");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "package.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "index.js"), "console.log(1);\n");
        File.WriteAllText(Path.Combine(folder, "WebApp.slnx"), "<Solution>\n</Solution>\n");

        await OpenFolder(folder);
        var toolbar = await app.InvokeAsync("od.project-browser.toolbar");
        Assert.True(toolbar.GetProperty("success").GetBoolean(), toolbar.ToString());
        Assert.True(toolbar.GetProperty("folderView").GetBoolean(), toolbar.ToString());
        Assert.Equal("Projects - Folder View", toolbar.GetProperty("title").GetString());
        Assert.Equal("Folder View", toolbar.GetProperty("currentView").GetString());
        Assert.False(toolbar.GetProperty("showAllFilesVisible").GetBoolean(), toolbar.ToString());
        Assert.True(toolbar.GetProperty("switchViewsVisible").GetBoolean() && toolbar.GetProperty("switchViewsEnabled").GetBoolean(), toolbar.ToString());
        Assert.Equal(["Folder View*", "WebApp.slnx"], Views(toolbar));

        var switched = await app.InvokeAsync("od.project-browser.switch-view", "WebApp.slnx");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());
        toolbar = await app.InvokeAsync("od.project-browser.toolbar");
        Assert.False(toolbar.GetProperty("folderView").GetBoolean(), toolbar.ToString());
        Assert.Equal("Projects", toolbar.GetProperty("title").GetString());
        Assert.Equal("WebApp.slnx", toolbar.GetProperty("currentView").GetString());
        Assert.True(toolbar.GetProperty("showAllFilesVisible").GetBoolean(), toolbar.ToString());
        Assert.Equal(["WebApp.slnx*", "Folder View"], Views(toolbar));

        switched = await app.InvokeAsync("od.project-browser.switch-view", "Folder View");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());
        Assert.True((await app.InvokeAsync("od.project-browser.node", "WorkspaceFile", "index.js")).GetProperty("found").GetBoolean());
        Assert.Equal("Projects - Folder View", (await app.InvokeAsync("od.project-browser.toolbar")).GetProperty("title").GetString());

        static string[] Views(JsonElement toolbar) => toolbar.GetProperty("views").EnumerateArray()
            .Select(view => view.GetProperty("label").GetString() + (view.GetProperty("current").GetBoolean() ? "*" : "")).ToArray();
    }

    /// <summary>
    /// A folder with a package.json and no project file gets a .nodeproj from Switch Views, opens as that project, and is
    /// one switch away from its Folder View again.
    /// </summary>
    [Fact]
    public async Task SwitchViews_CreatesANodeprojForAPackageFolder_AndOpensItAsAProject()
    {
        string folder = Path.Combine(root, "node-lib");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"node-lib\", \"scripts\": { \"start\": \"node index.js\" } }\n");
        File.WriteAllText(Path.Combine(folder, "index.js"), "console.log(1);\n");

        await OpenFolder(folder);
        Assert.Equal(["Folder View*", "Create node-lib.nodeproj"], Views(await app.InvokeAsync("od.project-browser.toolbar")));
        var switched = await app.InvokeAsync("od.project-browser.switch-view", "Create node-lib.nodeproj");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());
        Assert.False(switched.GetProperty("folderView").GetBoolean(), switched.ToString());
        string nodeproj = Path.Combine(folder, "node-lib.nodeproj");
        Assert.Equal("<Project Sdk=\"OpenDevelop.Node.Sdk\" />\n", File.ReadAllText(nodeproj));
        // The project loaded through its SDK (an MSBuild project of the open solution).
        var properties = await app.InvokeAsync("od.project.properties", "node-lib", "MSBuildProjectFullPath");
        Assert.True(properties.GetProperty("success").GetBoolean(), properties.ToString());
        Assert.Contains("node-lib.nodeproj", properties.ToString());

        // Opening the lone project saved its solution, which is now the project's view.
        switched = await app.InvokeAsync("od.project-browser.switch-view", "Folder View");
        Assert.True(switched.GetProperty("success").GetBoolean() && switched.GetProperty("folderView").GetBoolean(), switched.ToString());
        Assert.Equal(["Folder View*", "node-lib.sln"], Views(await app.InvokeAsync("od.project-browser.toolbar")));
    }

    static string[] Views(JsonElement toolbar) => toolbar.GetProperty("views").EnumerateArray()
        .Select(view => view.GetProperty("label").GetString() + (view.GetProperty("current").GetBoolean() ? "*" : "")).ToArray();

    [Fact]
    public async Task OpeningRestrictedFolder_ClosesLooseEditorAndDeniesSemanticAndTerminalOperations()
    {
        string folder = Path.Combine(root, "restricted");
        string config = Path.Combine(root, "config");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(config);
        string source = Path.Combine(folder, "index.ts");
        File.WriteAllText(Path.Combine(folder, "package.json"), "{}");
        File.WriteAllText(source, "const message = 'hello';\n");
        using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
        Assert.True((await ide.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());
        Assert.True((await ide.InvokeAsync("od.test.queue-dialog-answer", "folder", JsonSerializer.Serialize(new[] { folder }))).GetProperty("success").GetBoolean());
        Assert.True((await ide.InvokeAsync("od.main-menu.invoke-id", "Open", "FolderWorkspace")).GetProperty("success").GetBoolean());
        Assert.DoesNotContain((await ide.InvokeAsync("od.open-files")).GetProperty("files").EnumerateArray(), f => f.GetProperty("file").GetString() == source);
        Assert.True((await ide.InvokeAsync("od.open-file", source)).GetProperty("opened").GetBoolean());
        var completions = await ide.InvokeAsync("od.completions", source, 1, 1);
        Assert.Equal("no language service for file", completions.GetProperty("error").GetString());
        Assert.True((await ide.InvokeAsync("od.project-browser.open-terminal", "WorkspaceFile", "index.ts")).GetProperty("success").GetBoolean());
        var status = await ide.InvokeAsync("od.status-bar.message");
        Assert.Contains("Restricted", status.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    async Task OpenFolder(string folder)
    {
        await Queue("folder", folder);
        await Run("OpenFolderWorkspace");
    }

    async Task Queue(string kind, string answer)
    {
        var result = await app.InvokeAsync("od.test.queue-dialog-answer", kind, JsonSerializer.Serialize(new[] { answer }));
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task Run(string command)
    {
        var result = await app.InvokeAsync("od.main-menu.invoke-id", command == "OpenFolderWorkspace" ? "Open" : "Close", "FolderWorkspace");
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        await app.InvokeAsync("od.file.revert-all-dirty");
        await app.InvokeAsync("od.test.clear-dialog-answers");
        await app.InvokeAsync("od.menu.invoke", Commands + "CloseFolderWorkspace");
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
