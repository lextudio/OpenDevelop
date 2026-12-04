using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

// The fixture is a folder, not an MSBuild solution: exercise the real File menu commands,
// Project Browser and document-close path together in one journey.
[Collection("20 General workbench fixture")]
public sealed class JavaScriptFolderWorkspaceTests : IAsyncDisposable
{
    readonly OpenDevelopAppFixture app;
    readonly string root = Path.Combine(Path.GetTempPath(), "JavaScriptWorkspace-" + Guid.NewGuid().ToString("N"));
    const string Commands = "ICSharpCode.SharpDevelop.Project.Commands.";

    public JavaScriptFolderWorkspaceTests(OpenDevelopAppFixture app) => this.app = app;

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
        await Run("CloseJavaScriptFolder");
        Assert.False((await app.InvokeAsync("od.project-browser.node", "WorkspaceFolder", "package-project")).GetProperty("found").GetBoolean());
    }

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
        Assert.True((await ide.InvokeAsync("od.main-menu.invoke-id", "Open", "JavaScriptFolder")).GetProperty("success").GetBoolean());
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
        await Run("OpenJavaScriptFolder");
    }

    async Task Queue(string kind, string answer)
    {
        var result = await app.InvokeAsync("od.test.queue-dialog-answer", kind, JsonSerializer.Serialize(new[] { answer }));
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    async Task Run(string command)
    {
        var result = await app.InvokeAsync("od.main-menu.invoke-id", command == "OpenJavaScriptFolder" ? "Open" : "Close", "JavaScriptFolder");
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
    }

    public async ValueTask DisposeAsync()
    {
        await app.InvokeAsync("od.file.revert-all-dirty");
        await app.InvokeAsync("od.test.clear-dialog-answers");
        await app.InvokeAsync("od.menu.invoke", Commands + "CloseJavaScriptFolder");
        try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
