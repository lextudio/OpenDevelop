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

    async Task WithMetadataAsync(Func<Task> test)
    {
        var assembly = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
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
