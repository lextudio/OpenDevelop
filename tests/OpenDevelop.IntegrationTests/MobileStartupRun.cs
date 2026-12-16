using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>F5 on a solution with two startup projects: a console program, which is debugged at once, and a mobile app, which joins it after its device build.</summary>
static class MobileStartupRun
{
    const string DebugMenu = "/SharpDevelop/Workbench/MainMenu/Debug";

    /// <param name="work">The folder with the app's project folder, which is named like the app.</param>
    /// <param name="endApp">Ends the app on its device, as a crash would.</param>
    /// <param name="afterAppEnded">Checks what the end of the app leaves, while the console program is still debugged.</param>
    public static async Task CheckAsync(IsolatedIde ide, string work, string app, string appSource, int appLine, Func<Task> endApp, Func<Task>? afterAppEnded = null)
    {
        string service = Directory.CreateDirectory(Path.Combine(work, "Service")).FullName;
        await File.WriteAllTextAsync(Path.Combine(service, "Service.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        string serviceSource = Path.Combine(service, "Program.cs");
        await File.WriteAllTextAsync(serviceSource, "while (true)\n{\n    System.Threading.Thread.Sleep(200);\n    int marker = 7;\n    System.GC.KeepAlive(marker);\n}\n");
        string solution = Path.Combine(work, "Both.slnx");
        await File.WriteAllTextAsync(solution, $"<Solution>\n  <Project Path=\"Service/Service.csproj\" />\n  <Project Path=\"{app}/{app}.csproj\" />\n</Solution>\n");

        var opened = await ide.InvokeAsync("od.open-solution", solution);
        Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
        var tree = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution-tree"),
            t => t.GetProperty("projects").EnumerateArray().Count(p => p.GetProperty("files").GetArrayLength() > 0) == 2, 90);
        Assert.Equal(2, tree.GetProperty("projects").GetArrayLength());
        var configured = await ide.InvokeAsync("od.solution.set-startup-projects", $"Service=Start;{app}=Start");
        Assert.True(configured.GetProperty("success").GetBoolean(), configured.ToString());
        foreach (var (file, line) in new[] { (serviceSource, 4), (appSource, appLine) })
        {
            var set = await ide.InvokeAsync("od.debug.set-breakpoint", file, line);
            Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());
        }

        static JsonElement[] Items(JsonElement pad) => pad.GetProperty("items").EnumerateArray().ToArray();
        Task<JsonElement> ProcessesAsync() => ide.InvokeAsync("od.debug.pad-snapshot", "ProcessesPad");
        async Task RunAsync(string item)
        {
            var result = await ide.InvokeAsync(TimeSpan.FromMinutes(8), "od.menu.invoke-path", DebugMenu, item);
            Assert.True(result.GetProperty("success").GetBoolean() && result.GetProperty("ran").GetBoolean(), item + ": " + result);
        }

        bool running = false;
        try
        {
            await RunAsync("Run");
            running = true;
            // A cold simulator and the first device build can take minutes.
            var pad = await IsolatedWorkspace.WaitAsync(ProcessesAsync, p => Items(p) is { Length: 2 } items && items.All(i => i.GetProperty("IsStopped").GetBoolean()), 420);
            Assert.True(Items(pad) is { Length: 2 } both && both.All(i => i.GetProperty("IsStopped").GetBoolean()),
                "Both programs should have stopped: " + pad + "\n" + (await ide.InvokeAsync("od.debug.output")));
            Assert.Contains(Items(pad), i => i.GetProperty("State").GetString()!.Contains(Path.GetFileName(appSource) + ":" + appLine, StringComparison.Ordinal));
            Assert.Contains(Items(pad), i => i.GetProperty("State").GetString()!.Contains("Program.cs:4", StringComparison.Ordinal));

            // The app ends by itself; the other program is still debugged.
            await endApp();
            pad = await IsolatedWorkspace.WaitAsync(ProcessesAsync, p => Items(p).Length == 1, 30);
            Assert.Equal("Service", Assert.Single(Items(pad)).GetProperty("Name").GetString());
            if (afterAppEnded != null)
                await afterAppEnded();

            int id = int.Parse(Items(pad)[0].GetProperty("ID").GetString()!);
            await RunAsync("Stop");
            running = false;
            Assert.False((await ide.InvokeAsync("od.debug.service-info")).GetProperty("isDebugging").GetBoolean());
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(() => {
                try { using var process = Process.GetProcessById(id); return Task.FromResult(process.HasExited); }
                catch (ArgumentException) { return Task.FromResult(true); }
            }, TimeSpan.FromSeconds(15)), "The console program still runs after Stop.");
        }
        finally
        {
            if (running)
                await ide.InvokeAsync("od.debug.stop");
        }
    }
}
