using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// What a first start on an empty configuration gives, and what of the user's choices a restart keeps. Its own IDE on its
/// own empty <c>-configdir</c> with workspace trust on (as outside test mode), started twice on the same directory; the
/// first process is stopped, not closed, so only what was already on disk survives. Checked by hand for 6.0 RC3.
/// </summary>
[Collection("98 Fresh configuration (isolated IDE)")]
public sealed class FreshConfigurationIntegrationTests
{
    [Fact]
    public async Task ILSpySettings_StayInTheConfigurationDirectory()
    {
        using var work = new IsolatedWorkspace("od-ilspy-config");
        string home = Directory.CreateDirectory(Path.Combine(work.Root, "home")).FullName;
        // On macOS and Linux also the user's own folder is another one, so that a failure does not change real settings.
        var ide = await IsolatedIde.StartAsync(work.Config, new Dictionary<string, string?> { ["CFFIXED_USER_HOME"] = home, ["XDG_CONFIG_HOME"] = home });
        try
        {
            await ide.InvokeAsync("od.open-file", typeof(Assert).Assembly.Location);
            await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.project-browser.select", "ReadOnlyProject", null, true), s => s.GetProperty("success").GetBoolean());
            var level = await ide.InvokeAsync("od.ilspy.api-visibility", "PublicOnly");
            Assert.Equal("PublicOnly", level.GetProperty("level").GetString());
            await ide.CloseAsync(); // which saves them
        }
        finally
        {
            ide.Dispose();
        }
        string settings = Path.Combine(work.Config, "ILSpy.xml");
        Assert.True(File.Exists(settings), "No " + settings);
        Assert.Contains("<ShowAPILevel>0<", await File.ReadAllTextAsync(settings, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFiles(home, "ILSpy.xml", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task FreshConfiguration_TrustsCreatedSolution_HidesMinimap_KeepsTaskListTag()
    {
        var cancel = TestContext.Current.CancellationToken;
        using var work = new IsolatedWorkspace("od-fresh-config");
        string location = Directory.CreateDirectory(Path.Combine(work.Root, "projects")).FullName;
        const string solutionName = "FreshSolution", projectName = "FreshApp";
        string solutionRoot = Path.Combine(location, solutionName);
        string solutionFile = Path.Combine(solutionRoot, solutionName + ".slnx");
        string projectDirectory = Path.Combine(solutionRoot, projectName);

        var ide = await work.StartIdeAsync();
        try
        {
            // A solution created in the IDE is trusted: its folder goes in the trust store as "created", and it opens
            // with no trust prompt (a modal prompt would keep it from opening).
            Assert.True((await ide.InvokeAsync("od.new-solution-dialog")).GetProperty("started").GetBoolean());
            await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.new-template-dialog.status"),
                s => s.GetProperty("open").GetBoolean() && s.GetProperty("kind").GetString() == "project" && s.GetProperty("templateCount").GetInt32() > 0);
            var submitted = await ide.InvokeAsync("od.new-solution-dialog.create", "Console App", projectName, location, solutionName);
            Assert.True(submitted.GetProperty("submitted").GetBoolean(), submitted.ToString());
            var status = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution.status"),
                s => s.GetProperty("path").GetString() == solutionFile, 120);
            Assert.Equal(solutionFile, status.GetProperty("path").GetString());
            string store = Path.Combine(work.Config, "workspace-trust.json");
            Assert.True(File.Exists(store), "No trust store was written in " + work.Config);
            using (var trust = JsonDocument.Parse(await File.ReadAllTextAsync(store, cancel)))
            {
                var trusted = trust.RootElement.EnumerateObject()
                    .First(p => p.Name.Equals("trusted", StringComparison.OrdinalIgnoreCase)).Value.EnumerateArray()
                    .Select(e => (Path: Property(e, "path"), Source: Property(e, "source"))).ToArray();
                Assert.Contains(trusted, e => e.Source == "created"
                    && solutionFile.StartsWith(e.Path!.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal));
            }

            // The minimap starts off, and can be enabled between the text and the vertical scroll bar.
            string longFile = Path.Combine(projectDirectory, "Long.cs");
            await File.WriteAllTextAsync(longFile,
                "static class Long\n{\n" + string.Concat(Enumerable.Range(0, 300).Select(i => $"\tstatic int F{i}() => {i};\n")) + "}\n", cancel);
            Assert.True((await ide.InvokeAsync("od.open-file", longFile)).GetProperty("opened").GetBoolean());
            var minimap = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.editor.minimap"),
                m => m.GetProperty("textBounds").ValueKind == JsonValueKind.Object);
            Assert.False(minimap.GetProperty("option").GetBoolean(), "The minimap option is on with a fresh configuration: " + minimap);
            Assert.False(minimap.GetProperty("visible").GetBoolean(), "The minimap is shown with a fresh configuration: " + minimap);
            await ide.InvokeAsync("od.editor.minimap", true);
            minimap = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.editor.minimap"),
                m => m.GetProperty("visible").GetBoolean() && m.GetProperty("verticalScrollBarBounds").ValueKind == JsonValueKind.Object);
            Assert.True(minimap.GetProperty("option").GetBoolean(), "The minimap option did not turn on: " + minimap);
            Assert.True(minimap.GetProperty("visible").GetBoolean(), "No minimap is shown: " + minimap);
            double textRight = minimap.GetProperty("textBounds").GetProperty("right").GetDouble();
            double minimapLeft = minimap.GetProperty("minimapBounds").GetProperty("left").GetDouble();
            double minimapRight = minimap.GetProperty("minimapBounds").GetProperty("right").GetDouble();
            double scrollBarLeft = minimap.GetProperty("verticalScrollBarBounds").GetProperty("left").GetDouble();
            Assert.True(textRight <= minimapLeft + 1, "The minimap overlaps the text: " + minimap);
            Assert.True(minimapRight <= scrollBarLeft + 1, "The minimap is not left of the vertical scroll bar: " + minimap);

            // A custom Task List tag, added in Tools > Options > Task List.
            var added = await ide.InvokeAsync("od.task-list.options", "REVIEW", "");
            Assert.Contains("REVIEW", added.GetProperty("stored").EnumerateArray().Select(t => t.GetString()));
            await File.WriteAllTextAsync(Path.Combine(projectDirectory, "Reviewed.cs"), "// REVIEW: check the bounds\nstatic class Reviewed { }\n", cancel);
        }
        finally
        {
            ide.Dispose();
        }

        // Started again on the same configuration: the tag is still there and is still found in the code, and the created
        // solution still opens without asking.
        using var restarted = await work.StartIdeAsync();
        var options = await restarted.InvokeAsync("od.task-list.options");
        Assert.Contains("REVIEW", options.GetProperty("stored").EnumerateArray().Select(t => t.GetString()));
        Assert.Contains("REVIEW", options.GetProperty("parserTokens").EnumerateArray().Select(t => t.GetString()));
        Assert.True((await restarted.InvokeAsync("od.open-solution", solutionFile)).GetProperty("success").GetBoolean());
        var reopened = await IsolatedWorkspace.WaitAsync(() => restarted.InvokeAsync("od.solution.status"),
            s => s.GetProperty("path").GetString() == solutionFile, 120);
        Assert.Equal(solutionFile, reopened.GetProperty("path").GetString());
        Assert.True((await restarted.InvokeAsync("od.open-file", Path.Combine(projectDirectory, "Reviewed.cs"))).GetProperty("opened").GetBoolean());
        var restoredMinimap = await IsolatedWorkspace.WaitAsync(() => restarted.InvokeAsync("od.editor.minimap"),
            m => m.GetProperty("visible").GetBoolean());
        Assert.True(restoredMinimap.GetProperty("option").GetBoolean(), "The enabled minimap option was not restored: " + restoredMinimap);
        var entries = await IsolatedWorkspace.WaitAsync(() => restarted.InvokeAsync("od.task-list.entries"),
            e => e.ToString().Contains("check the bounds", StringComparison.Ordinal), 120);
        Assert.Contains("check the bounds", entries.ToString());
    }

    static string? Property(JsonElement element, string name)
        => element.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String } v
            ? v.GetString() : null;
}
