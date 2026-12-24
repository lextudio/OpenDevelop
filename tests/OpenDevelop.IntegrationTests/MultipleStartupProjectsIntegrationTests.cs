using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// F5 with several startup projects: every one set to Start is debugged, one set to Start without debugging runs beside them, and
/// Restart and Stop are for all of them. Its own IDE on a trusted temporary solution.
/// </summary>
[Collection("97 Multiple startup projects (isolated IDE)")]
public sealed class MultipleStartupProjectsIntegrationTests
{
    const string DebugMenu = "/SharpDevelop/Workbench/MainMenu/Debug";

    [Fact]
    public async Task EveryProjectSetToStart_IsDebugged_AndTheRunIsRestartedAndStoppedAsOne()
    {
        using var work = new IsolatedWorkspace("od-multiple-startup");
        string folder = Path.Combine(work.Root, "solution");
        string Project(string name, string program)
        {
            work.Write($"solution/{name}/{name}.csproj", """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net11.0</TargetFramework>
                  </PropertyGroup>
                </Project>
                """);
            return work.Write($"solution/{name}/Program.cs", program);
        }
        // Each says which process it is, then works until it is ended.
        string Service(string name) => Project(name, $$"""
            System.IO.File.WriteAllText({{JsonSerializer.Serialize(Path.Combine(work.Root, name + ".pid"))}}, System.Environment.ProcessId.ToString());
            while (true)
            {
                System.Threading.Thread.Sleep(200);
                int marker = 7;
                System.GC.KeepAlive(marker);
            }
            """);
        const int line = 5;
        string[] debugged = { "Orders", "Stock" };
        // The first to start ends at once: the others are debugged all the same.
        Project("Brief", "return;\n");
        string[] programs = { Service("Orders"), Service("Plain"), Service("Stock") };
        string solution = work.Write("solution/Shop.slnx",
            "<Solution>\n" + string.Concat(new[] { "Brief", "Orders", "Plain", "Stock" }.Select(n => $"  <Project Path=\"{n}/{n}.csproj\" />\n")) + "</Solution>\n");
        work.Trust(folder);

        int PidOf(string name)
        {
            try { return int.TryParse(File.ReadAllText(Path.Combine(work.Root, name + ".pid")), out int pid) ? pid : 0; }
            catch (IOException) { return 0; }
        }
        static bool IsRunning(int pid)
        {
            try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
            catch (ArgumentException) { return false; }
        }
        var started = new List<int>();

        using var ide = await work.StartIdeAsync();
        async Task RunAsync(string item)
        {
            var result = await ide.InvokeAsync("od.menu.invoke-path", DebugMenu, item);
            Assert.True(result.GetProperty("success").GetBoolean() && result.GetProperty("ran").GetBoolean(), item + ": " + result);
        }
        // Without Brief: when another project reaches its breakpoint while Brief has not ended yet, Break All pauses Brief too, and it
        // stays listed as stopped until Continue. A slow machine shows that; it is what the option asks for.
        static JsonElement[] Items(JsonElement pad) => pad.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("Name").GetString() != "Brief").ToArray();
        // Both are listed and stopped at their breakpoint, and the third runs without the debugger.
        async Task<Dictionary<string, int>> WaitForTheRunAsync(int[] before)
        {
            var pad = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.debug.pad-snapshot", "ProcessesPad"), p => {
                var items = Items(p);
                return items.Length == 2 && items.All(i => i.GetProperty("IsStopped").GetBoolean() && !before.Contains(int.Parse(i.GetProperty("ID").GetString()!)));
            }, 120);
            var all = debugged.Append("Plain").ToDictionary(n => n, PidOf);
            Assert.True(Items(pad).Length == 2 && Items(pad).All(i => i.GetProperty("IsStopped").GetBoolean()),
                "Both projects should have stopped: " + pad + "\n" + await ide.InvokeAsync("od.debug.service-info"));
            started.AddRange(all.Values);
            Assert.Equal(debugged.Select(n => all[n]).Order(), Items(pad).Select(i => int.Parse(i.GetProperty("ID").GetString()!)).Order());
            Assert.True(IsRunning(all["Plain"]), "The project without the debugger does not run.");
            Assert.DoesNotContain(all["Plain"], before);
            return all;
        }

        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution-tree"), t => t.GetProperty("projects").GetArrayLength() == 4, 120);
            var build = await ide.InvokeAsync("od.build-solution");
            Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
            var configured = await ide.InvokeAsync("od.solution.set-startup-projects", "Brief=Start;Orders=Start;Plain=StartWithoutDebugging;Stock=Start");
            Assert.True(configured.GetProperty("success").GetBoolean(), configured.ToString());
            foreach (string program in programs)
            {
                var set = await ide.InvokeAsync("od.debug.set-breakpoint", program, line);
                Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
            }

            await RunAsync("Run");
            var first = await WaitForTheRunAsync([]);

            // Restart is for the whole run, also for the project that is not debugged.
            var restart = await ide.InvokeAsync("od.debug.restart");
            Assert.True(restart.GetProperty("success").GetBoolean(), restart.ToString());
            var second = await WaitForTheRunAsync(first.Values.ToArray());
            Assert.All(first, p => Assert.False(IsRunning(p.Value), p.Key + " of the first run still runs."));

            await RunAsync("Stop");
            var info = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.debug.service-info"),
                i => !i.GetProperty("isDebugging").GetBoolean() && !second.Values.Any(IsRunning), 30);
            Assert.False(info.GetProperty("isDebugging").GetBoolean());
            Assert.All(second, p => Assert.False(IsRunning(p.Value), p.Key + " still runs after Stop."));
        }
        finally
        {
            foreach (int pid in started.Append(PidOf("Orders")).Append(PidOf("Plain")).Append(PidOf("Stock")).Where(p => p != 0).Distinct())
            {
                try { using var process = Process.GetProcessById(pid); process.Kill(); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            }
        }
    }
}
