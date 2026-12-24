using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The Error List's scope and source filters on a project with an error in each of two files, one of them open: the
/// scope narrows the rows to the open or current document, and the source to the build's or the live analysis's rows.
/// Its own IDE, because the filters are global state. Checked by hand for 6.0 RC3.
/// </summary>
[Collection("98 Error List filter (isolated IDE)")]
public sealed class ErrorListFilterIntegrationTests
{
    [Fact]
    public async Task ErrorListFilters_NarrowByScopeAndSource()
    {
        using var work = new IsolatedWorkspace("od-error-list-filter");
        string folder = Path.Combine(work.Root, "project");
        work.Write("project/Filters.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        string open = work.Write("project/Opened.cs", "static class Opened\n{\n\tstatic int Value() => \"not a number\";\n}\n");
        string closed = work.Write("project/Closed.cs", "static class Closed\n{\n\tstatic string Text() => 42;\n}\n");
        string solution = work.Write("project/Filters.slnx", "<Solution><Project Path=\"Filters.csproj\" /></Solution>");
        work.Trust(folder);

        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution.status"), s => s.GetProperty("path").GetString() == solution, 120);
        // On macOS the file is opened through the /var link, while the build reports its real /private/var path:
        // the scopes must still see one file (RC3 matched neither OpenDocuments nor CurrentDocument).
        string openedAs = OperatingSystem.IsMacOS() && open.StartsWith("/private/var/", StringComparison.Ordinal) ? open["/private".Length..] : open;
        Assert.True((await ide.InvokeAsync("od.open-file", openedAs)).GetProperty("opened").GetBoolean());
        // Another tab is in front, and nobody has looked at the Error List yet: the build that fails brings it to the front.
        await ide.InvokeAsync("od.show-pad", "Output");
        Assert.False((await ide.InvokeAsync("od.error-list")).GetProperty("isSelected").GetBoolean());
        var build = await ide.InvokeAsync("od.build-solution");
        Assert.Equal("Error", build.GetProperty("result").GetString());
        await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.error-list"), l => l.GetProperty("isSelected").GetBoolean());

        open = Path.GetFileName(open);
        closed = Path.GetFileName(closed);
        Task<JsonElement> Filter(string scope, string source) => ide.InvokeAsync("od.error-list.filter", scope, source);
        static (string Source, string File)[] Rows(JsonElement listed)
            => listed.GetProperty("listed").EnumerateArray()
                // By file name: the IDE reports the real path (/private/var/... on macOS, where the temporary folder is /var/...).
                .Select(r => (r.GetProperty("source").GetString() ?? "", Path.GetFileName(r.GetProperty("file").GetString() ?? ""))).ToArray();

        // Everything the build found: both files.
        var all = await IsolatedWorkspace.WaitAsync(() => Filter("EntireSolution", "BuildOnly"),
            l => Rows(l).Any(r => r.File == open) && Rows(l).Any(r => r.File == closed));
        Assert.All(Rows(all), r => Assert.Equal("Build", r.Source));
        Assert.Contains(Rows(all), r => r.File == open);
        Assert.Contains(Rows(all), r => r.File == closed);

        // Open documents: the closed file's error goes.
        var opened = Rows(await Filter("OpenDocuments", "BuildOnly"));
        Assert.Contains(opened, r => r.File == open);
        Assert.DoesNotContain(opened, r => r.File == closed);

        // Live analysis only: no build rows, and the open file's error is found as you type.
        var live = await IsolatedWorkspace.WaitAsync(() => Filter("EntireSolution", "LiveAnalysisOnly"),
            l => Rows(l).Any(r => r.File == open), 120);
        Assert.Contains(Rows(live), r => r.File == open);
        Assert.All(Rows(live), r => Assert.Equal("LiveAnalysis", r.Source));

        // The current document, from both sources: only the open file.
        var current = Rows(await Filter("CurrentDocument", "BuildAndLiveAnalysis"));
        Assert.NotEmpty(current);
        Assert.All(current, r => Assert.Equal(open, r.File));
    }

    /// <summary>A build without errors and warnings leaves the Output pad in front, also when the code has a TODO comment.</summary>
    [Fact]
    public async Task CleanBuild_LeavesTheErrorListInTheBack()
    {
        using var work = new IsolatedWorkspace("od-error-list-clean-build");
        string folder = Path.Combine(work.Root, "project");
        work.Write("project/Clean.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        work.Write("project/Clean.cs", "// TODO: write more\nstatic class Clean { }\n");
        string solution = work.Write("project/Clean.slnx", "<Solution><Project Path=\"Clean.csproj\" /></Solution>");
        work.Trust(folder);

        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution.status"), s => s.GetProperty("path").GetString() == solution, 120);
        await ide.InvokeAsync("od.task-list.reparse");
        Assert.Equal(1, (await ide.InvokeAsync("od.task-list.entries")).GetProperty("count").GetInt32());

        await ide.InvokeAsync("od.show-pad", "Output");
        var build = await ide.InvokeAsync("od.build-solution");
        Assert.True(build.GetProperty("result").GetString() == "Success", build.ToString());
        Assert.True((await ide.InvokeAsync("od.output-pad.status")).GetProperty("isSelected").GetBoolean(), "The Output pad is not in front after a clean build");
        Assert.False((await ide.InvokeAsync("od.error-list")).GetProperty("isSelected").GetBoolean());
    }

    /// <summary>
    /// The Error List toolbar reads Scope, Errors, Warnings, Messages, Source left to right, and stays so while the counts
    /// change (0 errors, 1 error, 0 again). RC3 drew the Errors button last: the generated manifest's item order and
    /// Source's insertafter="Messages" formed a cycle, which the AddIn tree's sort broke at Errors. The Search menu had the
    /// same kind of cycle; its stated order is checked too.
    /// </summary>
    [Fact]
    public async Task ErrorListToolbar_KeepsItsOrder_WhileCountsChange()
    {
        using var work = new IsolatedWorkspace("od-error-list-toolbar");
        string folder = Path.Combine(work.Root, "project");
        work.Write("project/Order.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        string file = work.Write("project/Order.cs", "static class Order { }\n");
        string solution = work.Write("project/Order.slnx", "<Solution><Project Path=\"Order.csproj\" /></Solution>");
        work.Trust(folder);

        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution.status"), s => s.GetProperty("path").GetString() == solution, 120);

        async Task<JsonElement> AssertOrderAsync(string state)
        {
            // Wait for a laid-out toolbar: every item has a width.
            var toolbar = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.error-list.toolbar"),
                t => t.GetProperty("success").GetBoolean() && t.GetProperty("items").GetArrayLength() > 0
                    && t.GetProperty("items").EnumerateArray().All(i => i.GetProperty("right").GetDouble() > i.GetProperty("left").GetDouble()));
            Assert.True(toolbar.GetProperty("success").GetBoolean(), state + ": " + toolbar);
            var items = toolbar.GetProperty("items").EnumerateArray()
                .Where(i => i.GetProperty("kind").GetString() != "Separator")
                .OrderBy(i => i.GetProperty("left").GetDouble())
                .ToArray();
            Assert.Equal(new[] { "Scope", "Errors", "Warnings", "Messages", "Source" }, items.Select(i => i.GetProperty("kind").GetString()).ToArray());
            // Left to right without overlap (the order above is by position, not by the toolbar's item list).
            for (int k = 1; k < items.Length; k++)
                Assert.True(items[k - 1].GetProperty("right").GetDouble() <= items[k].GetProperty("left").GetDouble() + 0.5, state + ": overlapping items " + toolbar);
            return items[1];
        }

        var errors = await AssertOrderAsync("no build yet");
        Assert.StartsWith("0", errors.GetProperty("text").GetString());

        await File.WriteAllTextAsync(file, "static class Order { static int Value() => \"not a number\"; }\n", TestContext.Current.CancellationToken);
        Assert.Equal("Error", (await ide.InvokeAsync("od.build-solution")).GetProperty("result").GetString());
        errors = await AssertOrderAsync("one error");
        Assert.StartsWith("1", errors.GetProperty("text").GetString());

        await File.WriteAllTextAsync(file, "static class Order { static int Value() => 1; }\n", TestContext.Current.CancellationToken);
        await ide.InvokeAsync("od.error-list.clear");
        Assert.Equal("Success", (await ide.InvokeAsync("od.build-solution")).GetProperty("result").GetString());
        errors = await AssertOrderAsync("errors fixed");
        Assert.StartsWith("0", errors.GetProperty("text").GetString());

        // Search menu: Go To, Goto Definition, Find references, Rename, Goto Matching Brace, as their positions state.
        var search = await ide.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Search");
        Assert.True(search.GetProperty("success").GetBoolean(), search.ToString());
        var headers = search.GetProperty("items").EnumerateArray()
            .Select(i => (i.TryGetProperty("header", out var h) ? h.GetString() : null) ?? "").ToList();
        int[] positions = new[] { "_Go To...", "_Goto Definition", "_Find references", "_Rename", "Goto _Matching Brace" }.Select(h => headers.IndexOf(h)).ToArray();
        Assert.All(positions, p => Assert.True(p >= 0, "Search menu: " + string.Join(", ", headers)));
        Assert.Equal(positions.OrderBy(p => p).ToArray(), positions);

        // Help > Web leads with the project home and then the documentation site, where the user manual lives.
        var web = await ide.InvokeAsync("od.menu.describe-path", "/SharpDevelop/Workbench/MainMenu/Help/Web");
        Assert.True(web.GetProperty("success").GetBoolean(), web.ToString());
        var links = web.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal("OpenDevelop on GitHub", links[0].GetProperty("header").GetString());
        Assert.Equal("Documentation (www.opendevelop.net)", links[1].GetProperty("header").GetString());
        Assert.True(links[1].GetProperty("enabled").GetBoolean(), web.ToString());
    }
}
