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
        Assert.True((await ide.InvokeAsync("od.open-file", open)).GetProperty("opened").GetBoolean());
        var build = await ide.InvokeAsync("od.build-solution");
        Assert.Equal("Error", build.GetProperty("result").GetString());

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
}
