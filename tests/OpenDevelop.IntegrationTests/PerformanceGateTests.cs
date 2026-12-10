// Regression gates for the fast-mode work (doc/technotes/fast-mode.md). They pin the behaviour
// behind the numbers rather than wall-clock times, which depend on the machine: an idle window
// must not keep the CPU busy (a layout clip compared by reference once kept it at ~90%), and a
// second build of an unchanged solution must skip every project (the fast up-to-date check once
// skipped a third of OpenDevelop.Mvp and a no-op build took ~150 s).

using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("20 General workbench fixture")]
public sealed class PerformanceGateTests : IAsyncDisposable
{
    readonly OpenDevelopAppFixture _app;
    readonly string _dir;
    readonly string _slnx;

    public PerformanceGateTests(OpenDevelopAppFixture app)
    {
        _app = app;
        _dir = Path.Combine(Path.GetTempPath(), "PerformanceGateTests-" + Guid.NewGuid().ToString("N"));
        CopyDirectory(Path.GetDirectoryName(app.SlnxFixturePath)!, _dir);
        _slnx = Path.Combine(_dir, Path.GetFileName(app.SlnxFixturePath));
    }

    public async ValueTask DisposeAsync()
    {
        await _app.HideIlSpyPanesAsync();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task IdleWindow_DoesNotKeepTheCpuBusy()
    {
        Assert.True((await _app.InvokeAsync("od.open-solution", _slnx)).GetProperty("success").GetBoolean());
        // Wait for this open's own completion milestones, not a fixed delay: on a slow machine the
        // Roslyn push or the project watchers can still be running after any delay picked here, and
        // that is loading, not an idle window. od.open-solution starts a fresh timeline scope, so
        // these marks cannot come from an earlier open.
        await WaitForSolutionOpenToSettleAsync(TimeSpan.FromMinutes(3));
        // The CPU time comes from the app itself: the fixture's process handle is `dotnet run`,
        // which sits idle while the real app (its child) runs.
        var before = (await _app.InvokeAsync("od.process.cpu")).GetProperty("totalProcessorTimeMs").GetDouble();
        var watch = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromSeconds(8));
        var after = (await _app.InvokeAsync("od.process.cpu")).GetProperty("totalProcessorTimeMs").GetDouble();
        var busy = (after - before) / watch.Elapsed.TotalMilliseconds;

        // Measured 3-7% of one core; the regression was ~90%. 40% leaves room for a slow machine.
        if (busy >= 0.40)
            Assert.Fail($"An idle OpenDevelop used {busy:P0} of a core over {watch.Elapsed.TotalSeconds:F1} s.{Environment.NewLine}{await BusiestThreadsAsync(TimeSpan.FromSeconds(3))}{Environment.NewLine}{await RenderActivityAsync()}");
    }

    [Fact]
    public async Task SecondBuildOfAnUnchangedSolution_SkipsEveryProject()
    {
        Assert.True((await _app.InvokeAsync("od.open-solution", _slnx)).GetProperty("success").GetBoolean());
        var first = await _app.InvokeAsync("od.build-solution");
        Assert.Equal("Success", first.GetProperty("result").GetString());

        var second = await _app.InvokeAsync("od.build-solution");
        Assert.Equal("Success", second.GetProperty("result").GetString());
        var build = (await _app.InvokeAsync("od.perf.timeline")).GetProperty("scopes").GetProperty("build")
            .EnumerateArray().Select(mark => mark.GetProperty("name").GetString()).ToList();

        Assert.Contains("project-up-to-date", build);
        Assert.DoesNotContain("project-built", build);
        Assert.DoesNotContain("built-in-one-process", build);
    }

    [Fact]
    public async Task IdleAfterAnIlSpySearch_DoesNotKeepTheCpuBusy()
    {
        // ILSpy's search pane drains results on CompositionTarget.Rendering; subscribed for good,
        // that handler kept a frame scheduled every tick. After a search has finished and its
        // results are drained, the window must be idle again.
        // Earlier tests on this shared instance leave builds and indexing behind; start from quiet
        // so what is measured afterwards is what the search left running.
        var baseline = 1.0;
        var settle = Stopwatch.StartNew();
        while (settle.Elapsed < TimeSpan.FromMinutes(3) && (baseline = await CpuOverAsync(TimeSpan.FromSeconds(4))) >= 0.40) { }
        Assert.True(baseline < 0.40, $"OpenDevelop never went idle before the search ({baseline:P0} of a core).");

        var assembly = typeof(Assert).Assembly.Location;
        Assert.True((await _app.InvokeAsync("od.ilspy.open-assembly", assembly)).GetProperty("opened").GetBoolean());
        await _app.InvokeAsync("od.ilspy.activate-pane", "Search"); // results live on the pane's view
        await _app.InvokeAsync("od.ilspy.search", "String");

        int previous = -1, stablePolls = 0;
        string lastError = "none";
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(60) && stablePolls < 2) {
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            var results = await _app.InvokeAsync("od.ilspy.search-results");
            var count = results.TryGetProperty("count", out var value) ? value.GetInt32() : 0;
            // A zero count has two very different causes: the pane was never materialized (the action then reports an
            // error) or the search really found nothing. Keep the action's own words for the failure message.
            lastError = results.TryGetProperty("error", out var error) ? error.GetString() ?? "none" : "none";
            stablePolls = count > 0 && count == previous ? stablePolls + 1 : 0;
            previous = count;
        }
        Assert.True(stablePolls >= 2, $"The search did not settle (last count {previous}, last search-results error: {lastError}).");

        // The search itself ends with a short burst (measured: ~+12 points for under 4 s); a handler
        // left subscribed shows up as a lasting rise over the pre-search baseline instead. Compare
        // with that baseline - this machine's idle floor is already ~34% of a core.
        await Task.Delay(TimeSpan.FromSeconds(4));
        var busy = await CpuOverAsync(TimeSpan.FromSeconds(8));
        if (busy >= baseline + 0.15) {
            // Only reproduced on the Linux CI runners so far (Xvfb, Mesa lavapipe). Name the threads that burn the CPU -
            // the UI thread, the GPU/compositor or llvmpipe workers, or a .NET worker - so the next failure says where.
            var threads = await BusiestThreadsAsync(TimeSpan.FromSeconds(3));
            Assert.Fail($"After an ILSpy search OpenDevelop used {busy:P0} of a core while idle (before the search: {baseline:P0}).{Environment.NewLine}{threads}{Environment.NewLine}{await RenderActivityAsync()}");
        }
    }

    /// <summary>Per-thread CPU of the IDE over <paramref name="period"/>, busiest first, from /proc (Linux only).</summary>
    async Task<string> BusiestThreadsAsync(TimeSpan period)
    {
        try {
            var pid = (await _app.InvokeAsync("od.process.cpu")).GetProperty("processId").GetInt32();
            var tasks = $"/proc/{pid}/task";
            if (!System.IO.Directory.Exists(tasks))
                return "(per-thread CPU is only available on Linux)";
            static Dictionary<string, (string Name, long Ticks)> Read(string root)
            {
                var result = new Dictionary<string, (string, long)>();
                foreach (var dir in System.IO.Directory.GetDirectories(root)) {
                    try {
                        var stat = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "stat"));
                        int open = stat.IndexOf('('), close = stat.LastIndexOf(')');
                        var fields = stat[(close + 2)..].Split(' ');
                        // fields[0] is state; utime and stime are the 14th and 15th fields of stat, i.e. [11] and [12] here.
                        result[System.IO.Path.GetFileName(dir)] = (stat[(open + 1)..close], long.Parse(fields[11]) + long.Parse(fields[12]));
                    } catch (Exception ex) when (ex is System.IO.IOException or FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException) {
                        // the thread ended between listing and reading
                    }
                }
                return result;
            }
            var before = Read(tasks);
            var watch = Stopwatch.StartNew();
            await Task.Delay(period);
            var after = Read(tasks);
            const double ticksPerSecond = 100.0; // USER_HZ on Linux
            var rows = after
                .Select(pair => (Tid: pair.Key, pair.Value.Name, Share: (pair.Value.Ticks - (before.TryGetValue(pair.Key, out var b) ? b.Ticks : 0)) / ticksPerSecond / watch.Elapsed.TotalSeconds))
                .Where(row => row.Share > 0.01)
                .OrderByDescending(row => row.Share)
                .Take(15)
                .Select(row => $"  tid {row.Tid,-7} {row.Share,6:P0}  {row.Name}");
            return $"Busiest threads of pid {pid} over {period.TotalSeconds:0}s ({after.Count} threads):{Environment.NewLine}" + string.Join(Environment.NewLine, rows);
        } catch (Exception ex) {
            return "(per-thread CPU unavailable: " + ex.Message + ")";
        }
    }

    /// <summary>What keeps the window rendering (frames, dirty visuals, Rendering subscribers, animation clocks), for a failure message.</summary>
    async Task<string> RenderActivityAsync()
    {
        try {
            return "Render activity: " + (await _app.InvokeAsync("od.render.activity", "3000")).GetRawText();
        } catch (Exception ex) {
            return "(render activity unavailable: " + ex.Message + ")";
        }
    }

    async Task<double> CpuOverAsync(TimeSpan period)
    {
        var before = (await _app.InvokeAsync("od.process.cpu")).GetProperty("totalProcessorTimeMs").GetDouble();
        var sample = Stopwatch.StartNew();
        await Task.Delay(period);
        var after = (await _app.InvokeAsync("od.process.cpu")).GetProperty("totalProcessorTimeMs").GetDouble();
        return (after - before) / sample.Elapsed.TotalMilliseconds;
    }

    // The counter-cases of the gate above: a change must never be skipped. "Built" is every project
    // of the solution the timeline does not report up to date - independent of whether the build ran
    // per project or in one MSBuild process, which later optimizations may change.

    [Fact]
    public async Task ChangedSourceFile_IsBuilt()
    {
        await BuildOnceAsync();
        AppendLine(Path.Combine(_dir, "App", "Program.cs"), "// changed");
        Assert.Equal(new[] { "App" }, await BuildAndListBuiltProjectsAsync());
    }

    [Fact]
    public async Task AddedOrRemovedGlobbedSourceFile_IsBuilt()
    {
        await BuildOnceAsync();
        var added = Path.Combine(_dir, "Lib", "AddedByGate.cs");
        File.WriteAllText(added, "namespace Lib { public static class AddedByGate { } }\n");
        Assert.Contains("Lib", await BuildAndListBuiltProjectsAsync());

        File.Delete(added);
        Assert.Contains("Lib", await BuildAndListBuiltProjectsAsync());
    }

    [Fact]
    public async Task ChangedReferencedProject_BuildsItsDependentsToo()
    {
        await BuildOnceAsync();
        AppendLine(Path.Combine(_dir, "Lib", "Class1.cs"), "// changed");
        Assert.Equal(new[] { "App", "Lib" }, await BuildAndListBuiltProjectsAsync());
    }

    async Task BuildOnceAsync()
    {
        Assert.True((await _app.InvokeAsync("od.open-solution", _slnx)).GetProperty("success").GetBoolean());
        var first = await _app.InvokeAsync("od.build-solution");
        Assert.Equal("Success", first.GetProperty("result").GetString());
    }

    async Task<string[]> BuildAndListBuiltProjectsAsync()
    {
        var result = await _app.InvokeAsync("od.build-solution");
        Assert.Equal("Success", result.GetProperty("result").GetString());
        var upToDate = (await _app.InvokeAsync("od.perf.timeline")).GetProperty("scopes").GetProperty("build")
            .EnumerateArray()
            .Where(mark => mark.GetProperty("name").GetString() == "project-up-to-date")
            .Select(mark => mark.GetProperty("detail").GetString())
            .ToHashSet();
        return new[] { "App", "Lib" }.Where(project => !upToDate.Contains(project)).ToArray();
    }

    static void AppendLine(string file, string line)
    {
        File.AppendAllText(file, Environment.NewLine + line + Environment.NewLine);
    }

    static readonly string[] SettledMilestones = { "roslyn-projects-pushed", "project-watchers-started" };

    async Task WaitForSolutionOpenToSettleAsync(TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        string[] seen = Array.Empty<string>();
        while (watch.Elapsed < timeout) {
            var timeline = await _app.InvokeAsync("od.perf.timeline");
            if (timeline.GetProperty("scopes").TryGetProperty("solution-open", out var marks)) {
                seen = marks.EnumerateArray().Select(mark => mark.GetProperty("name").GetString() ?? "").ToArray();
                if (SettledMilestones.All(seen.Contains))
                    return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500));
        }
        Assert.Fail($"The solution open did not finish within {timeout.TotalSeconds:F0} s; milestones so far: {string.Join(", ", seen)}.");
    }

    static void CopyDirectory(string source, string target)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories)) {
            var name = Path.GetFileName(directory);
            if (name is "bin" or "obj" or ".od")
                continue;
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)) {
            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or ".od"))
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
            File.Copy(file, Path.Combine(target, relative));
        }
    }
}
