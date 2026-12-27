using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Issue #24: on a project node the Project Browser offered Delete and Remove but neither did
/// anything useful, and Rename was not offered at all. Each journey works on its own copy of
/// SlnxFixture, because it changes files on disk and rewrites the .slnx. Prompts are answered
/// through od.test.queue-dialog-answer: under OD_TEST_MODE they are never shown.
/// </summary>
[Collection("20 General workbench fixture")]
public sealed class ProjectLifecycleTests : IAsyncDisposable
{
    const string Commands = "ICSharpCode.SharpDevelop.Commands.";

    readonly OpenDevelopAppFixture _app;
    readonly string _dir;
    readonly string _slnx;

    public ProjectLifecycleTests(OpenDevelopAppFixture app)
    {
        _app = app;
        _dir = Path.Combine(Path.GetTempPath(), "ProjectLifecycleTests-" + Guid.NewGuid().ToString("N"));
        CopyFixtureDirectory(Path.GetDirectoryName(app.SlnxFixturePath)!, _dir);
        _slnx = Path.Combine(_dir, Path.GetFileName(app.SlnxFixturePath));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.InvokeAsync("od.test.clear-dialog-answers");
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // The real context menu, conditions included - not just the command classes being reachable.
    [Fact]
    public async Task ProjectNode_ContextMenu_OffersRenameDeleteAndRemove()
    {
        await OpenAsync();
        var menu = await _app.InvokeAsync("od.project-browser.context-menu", "Project", "Lib");
        Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());

        var entries = Flatten(menu.GetProperty("items"))
            .Where(entry => entry.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String)
            .ToDictionary(entry => entry.GetProperty("id").GetString()!, entry => entry);

        Assert.True(entries.ContainsKey("Rename"), "The project node has no Rename entry: " + menu);
        Assert.True(entries["Rename"].GetProperty("enabled").GetBoolean(), "Rename is disabled: " + menu);
        Assert.True(entries.ContainsKey("Delete"), "The project node has no Delete entry: " + menu);
        Assert.True(entries["Delete"].GetProperty("enabled").GetBoolean(), "Delete is disabled: " + menu);
        Assert.True(entries.ContainsKey("RemoveFromSolution"), "The project node has no Remove entry: " + menu);
        Assert.True(entries["RemoveFromSolution"].GetProperty("enabled").GetBoolean(), "Remove is disabled: " + menu);
        // The project leaves the *solution*, not a project; Visual Studio's own wording for it.
        Assert.Equal("Remove from Solution", entries["RemoveFromSolution"].GetProperty("label").GetString());
        Assert.DoesNotContain(entries.Values, entry => entry.TryGetProperty("id", out var id) && id.GetString() == "RemoveFromProject");
    }

    // Renaming a project renames its file and the .slnx entry, and the project keeps loading and
    // building: a rename that only moves the file leaves a solution naming a path that is gone.
    [Fact]
    public async Task RenameProject_RenamesTheFileAndTheSolutionEntry()
    {
        await OpenAsync();
        await SelectAsync("Project", "Lib");
        await QueueAsync("input", "Lib2");
        await RunAsync("RenameProjectBrowserItemCommand");

        var projectDirectory = Path.Combine(_dir, "Lib");
        Assert.True(File.Exists(Path.Combine(projectDirectory, "Lib2.csproj")),
            "the project file was not renamed; the folder holds: "
            + string.Join(", ", Directory.GetFiles(projectDirectory).Select(Path.GetFileName)));
        Assert.False(File.Exists(Path.Combine(projectDirectory, "Lib.csproj")));
        Assert.Contains("Lib/Lib2.csproj", ProjectsIn("/src/"));
        Assert.DoesNotContain("Lib/Lib.csproj", ProjectsIn("/src/"));
        Assert.Equal("../Lib/Lib2.csproj", XDocument.Load(Path.Combine(_dir, "App", "App.csproj"))
            .Descendants("ProjectReference").Single().Attribute("Include")!.Value.Replace('\\', '/'));

        // Reopening proves the .slnx itself is valid and the project reloads under its new name.
        await OpenAsync();
        Child(Child(await SolutionNodeAsync(), "src", "SolutionFolder"), "Lib2", "Project");

        var build = await _app.InvokeAsync("od.build-solution", "Lib2", "rebuild");
        Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
        Assert.Equal("Success", build.GetProperty("result").GetString());
    }

    // An SDK-style project finds its files by wildcards: renaming a file or adding one must not write to it, an unsaved
    // document follows its file, and the tree stays as the user left it. Renamed by F2 on the tree.
    [Fact]
    public async Task RenameAndAddFile_LeaveAnSdkProjectFileAsItIs()
    {
        var library = Path.Combine(_dir, "Lib");
        var project = Path.Combine(library, "Lib.csproj");
        Directory.CreateDirectory(Path.Combine(library, "Models"));
        Directory.CreateDirectory(Path.Combine(library, "ModelsOther"));
        var state = Path.Combine(library, "Models", "State.cs");
        File.WriteAllText(state, "namespace Lib.Models; public class State { }\n");
        File.WriteAllText(Path.Combine(library, "ModelsOther", "Other.cs"), "namespace Lib; public class Other { }\n");
        var extra = Path.Combine(_dir, "Extra.cs");
        File.WriteAllText(extra, "namespace Lib; public class Extra { }\n");
        // Line endings of another system: writing the file would replace them.
        File.WriteAllText(project, File.ReadAllText(project).ReplaceLineEndings(OperatingSystem.IsWindows() ? "\n" : "\r\n"));
        await OpenAsync();
        var before = File.ReadAllBytes(project);

        await _app.InvokeAsync("od.open-file", state);
        await _app.InvokeAsync("od.editor.type-text", "using Unsaved; ");
        await SelectAsync("Folder", "Models", expand: true);
        await ClickAsync("File", "State.cs");
        await QueueAsync("input", "Status.cs");
        var pressed = await _app.InvokeAsync("od.keybindings.invoke", "F2", true);
        Assert.True(pressed.GetProperty("executed").GetBoolean(), pressed.ToString());
        Assert.True(File.Exists(Path.Combine(library, "Models", "Status.cs")));

        await AssertSelectedAsync("Status.cs");

        await SelectAsync("Folder", "ModelsOther", expand: true);
        // The parent of the renamed file, which the TreeView selects by itself when the row with the old name goes.
        await ClickAsync("Folder", "Models");
        await AssertSelectedAsync("Models");
        await QueueAsync("input", "Data");
        await RunAsync("RenameProjectBrowserItemCommand");
        Assert.True(File.Exists(Path.Combine(library, "Data", "Status.cs")));
        // The tree looks as before: the folder is still selected, and what was expanded still is.
        await AssertSelectedAsync("Data");
        var folders = (await _app.InvokeAsync("od.project-browser-state", "Lib")).GetProperty("project").GetProperty("children").EnumerateArray()
            .Where(node => node.GetProperty("kind").GetString() == "Folder").ToDictionary(node => node.GetProperty("name").GetString()!, node => node.GetProperty("expanded").GetBoolean());
        Assert.True(folders["Data"]);
        Assert.True(folders["ModelsOther"]);
        // Still open under its new name, and not saved.
        // The tab's title follows after a short delay.
        var tabs = "";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            tabs = (await _app.InvokeAsync("od.document-tabs.query")).ToString();
            if (!tabs.Contains("State.cs"))
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.False(tabs.Contains("State.cs"), tabs);
        Assert.Contains("\"Status.cs*\"", tabs);
        var renamed = Path.Combine(library, "Data", "Status.cs");
        Assert.DoesNotContain("Unsaved", File.ReadAllText(renamed));
        // The class exists once: the language service knows that the old path is gone. It learns that after a moment.
        var diagnostics = "";
        for (var attempt = 0; attempt < 60; attempt++)
        {
            diagnostics = (await _app.InvokeAsync("od.diagnostics", renamed)).ToString();
            if (diagnostics.Contains("CS0246") && !diagnostics.Contains("CS0101"))
                break;
            await Task.Delay(500, TestContext.Current.CancellationToken);
        }
        Assert.Contains("CS0246", diagnostics); // the using typed above, so the file was looked at
        Assert.DoesNotContain("CS0101", diagnostics);

        await SelectAsync("Folder", "Data");
        await QueueAsync("files", extra);
        await RunAsync("AddExistingFileProjectBrowserCommand");
        Assert.True(File.Exists(Path.Combine(library, "Data", "Extra.cs")));
        Assert.Equal(before, File.ReadAllBytes(project));
        await SelectAsync("File", "Extra.cs");
        await SelectAsync("File", "Other.cs");
    }

    // Deleting a project takes it out of the solution and removes its folder; Remove (covered by
    // SolutionFolderTests) keeps the files, which is the difference the two entries exist for.
    [Fact]
    public async Task DeleteProject_RemovesItFromTheSolutionAndTheDisk()
    {
        await OpenAsync();
        await SelectAsync("Project", "Lib");
        // The first deletion of a user asks where deleted files go (1: nowhere), the later ones only whether to delete.
        await QueueAsync("button", "1");
        await QueueAsync("question", "yes");
        await RunAsync("DeleteProjectBrowserItemCommand");
        await _app.InvokeAsync("od.test.clear-dialog-answers");

        Assert.False(Directory.Exists(Path.Combine(_dir, "Lib")),
            "the project directory is still on disk: " + string.Join(", ", Directory.GetFileSystemEntries(_dir)));
        Assert.DoesNotContain("Lib/Lib.csproj", ProjectsIn("/src/"));
        Assert.DoesNotContain(await ProjectNamesAsync(), name => name == "Lib");

        // The remaining project is untouched and the solution still opens.
        await OpenAsync();
        Assert.Contains("App", await ProjectNamesAsync());
    }

    // A file the project names but the disk does not have: both remove entries take it out of the project, and the
    // entries that need the file itself are not offered.
    [Theory]
    [InlineData("Remove")]
    [InlineData("RemoveFromProject")]
    public async Task MissingFile_LeavesTheProject(string entry)
    {
        var project = Path.Combine(_dir, "Lib", "Lib.csproj");
        File.WriteAllText(project, File.ReadAllText(project).Replace("</Project>",
            "  <ItemGroup>\n    <Compile Include=\"Gone.cs\" />\n    <Compile Include=\"AlsoGone.cs\" />\n  </ItemGroup>\n</Project>"));
        await OpenAsync();

        var menu = await _app.InvokeAsync("od.project-browser.context-menu", "MissingFile", "Gone.cs");
        Assert.True(menu.GetProperty("success").GetBoolean(), menu + "\n" + await _app.InvokeAsync("od.project-browser.solution-tree"));
        var ids = Flatten(menu.GetProperty("items"))
            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null).ToArray();

        var clicked = await _app.InvokeAsync("od.project-browser.invoke-context-menu", "MissingFile", entry, "Gone.cs");
        Assert.True(clicked.GetProperty("started").GetBoolean(), clicked.ToString());
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(
                () => Task.FromResult(IsGone()), TimeSpan.FromSeconds(10)),
            entry + " left the file in the project: " + File.ReadAllText(project) + "\nmenu: " + string.Join(", ", ids));
        Assert.Contains("AlsoGone.cs", File.ReadAllText(project));
        Assert.DoesNotContain("Rename", ids);
        Assert.DoesNotContain("Delete", ids);

        bool IsGone()
        {
            try { return !File.ReadAllText(project).Contains("\"Gone.cs\""); }
            catch (IOException) { return false; } // On Windows, while the IDE writes the file.
        }
    }

    static IEnumerable<JsonElement> Flatten(JsonElement items)
    {
        foreach (var item in items.EnumerateArray())
        {
            yield return item;
            if (item.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in Flatten(children))
                    yield return child;
            }
        }
    }

    async Task OpenAsync()
    {
        var result = await _app.ReopenSolutionAsync(_slnx);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task ClickAsync(string kind, string name)
    {
        var result = await _app.InvokeAsync("od.project-browser.click", kind, name);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    /// <summary>One node is selected, and the TreeView and what is drawn agree with the commands about which.</summary>
    async Task AssertSelectedAsync(string name)
    {
        var selection = await _app.InvokeAsync("od.project-browser.selection");
        Assert.Equal(name, selection.GetProperty("current").GetString());
        Assert.Equal(name, selection.GetProperty("treeSelects").GetString());
        Assert.Equal([name], selection.GetProperty("highlighted").EnumerateArray().Select(row => row.GetString()));
    }

    async Task SelectAsync(string kind, string? name, bool expand = false)
    {
        var result = await _app.InvokeAsync("od.project-browser.select", kind, name ?? "", expand);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task QueueAsync(string kind, params string[] values)
    {
        var result = await _app.InvokeAsync("od.test.queue-dialog-answer", kind, JsonSerializer.Serialize(values));
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task RunAsync(string command)
    {
        var result = await _app.InvokeAsync("od.menu.invoke", Commands + command);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task<JsonElement> SolutionNodeAsync()
    {
        var result = await _app.InvokeAsync("od.project-browser.solution-tree");
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        return result.GetProperty("roots")[0];
    }

    async Task<string[]> ProjectNamesAsync()
    {
        var tree = await _app.InvokeAsync("od.solution-tree");
        return tree.GetProperty("projects").EnumerateArray()
            .Select(project => project.GetProperty("name").GetString()!)
            .ToArray();
    }

    static JsonElement Child(JsonElement node, string name, string kind)
    {
        foreach (var child in node.GetProperty("children").EnumerateArray())
        {
            if (child.GetProperty("name").GetString() == name)
            {
                Assert.Equal(kind, child.GetProperty("kind").GetString());
                return child;
            }
        }
        Assert.Fail($"'{node.GetProperty("name").GetString()}' has no child '{name}': {node}");
        return default;
    }

    string[] ProjectsIn(string folder) =>
        XDocument.Load(_slnx).Root!.Elements("Folder")
            .Where(f => (string?)f.Attribute("Name") == folder)
            .SelectMany(f => f.Elements("Project"))
            .Select(e => (string)e.Attribute("Path")!)
            .ToArray();

    static void CopyFixtureDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDir, file);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (parts.Contains("bin") || parts.Contains("obj") || parts.Contains(".od"))
                continue;
            var target = Path.Combine(destDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
