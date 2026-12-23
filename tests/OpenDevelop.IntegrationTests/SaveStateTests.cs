using System.Diagnostics;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>What is left of a session when the IDE is ended without being closed: a crash, or a phone that ends the application.</summary>
public class SaveStateTests
{
    [Fact]
    public async Task AKilledIde_KeepsItsSettings_AndAfterSaveState_TheWholeSession()
    {
        string work = Directory.CreateTempSubdirectory("od-it-state-").FullName;
        try
        {
            string config = Path.Combine(work, "config"), settings = Path.Combine(config, "OpenDevelopProperties.xml");
            string solution = StartupPreviousSolutionTests.FixtureSolution();
            string source = Directory.EnumerateFiles(Path.GetDirectoryName(solution)!, "*.cs", SearchOption.AllDirectories)
                .First(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar));
            using (var ide = await IsolatedIde.StartAsync(config))
            {
                await OpenAsync(ide, solution);
                await ide.InvokeAsync("od.open-file", source);

                // Changed settings (here the list of recent projects) are written without being asked for.
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < TimeSpan.FromSeconds(90) && !Written(settings, Path.GetFileName(solution)))
                    await Task.Delay(500);
                Assert.True(Written(settings, Path.GetFileName(solution)), "The settings were not written.\n" + ide.Output);

                // The rest is written when the platform asks.
                Assert.False(Preferences(config).Any(f => Written(f, Path.GetFileName(source))));
                Assert.True((await ide.InvokeAsync("od.window.maximize")).GetProperty("success").GetBoolean());
                Assert.True((await ide.InvokeAsync("od.save-state")).GetProperty("success").GetBoolean());
                Assert.True((await ide.InvokeAsync("od.solution.status")).GetProperty("path").GetString() == solution, "Saving must not close anything.");
            } // killed here

            Assert.True(Written(settings, "<Property key=\"WindowState\">Maximized</Property>"));
            Assert.Contains(Preferences(config), f => Written(f, Path.GetFileName(source)));
            Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(config, "layouts"), "*.xml"));
            Assert.Empty(Directory.EnumerateFiles(config, "*.tmp", SearchOption.AllDirectories));

            // The next start finds the session.
            using var next = await IsolatedIde.StartAsync(config);
            await OpenAsync(next, solution);
            var opened = Stopwatch.StartNew();
            string view = "";
            while (opened.Elapsed < TimeSpan.FromSeconds(30) && !view.Contains(Path.GetFileName(source)))
            {
                view = (await next.InvokeAsync("od.active-view")).ToString();
                await Task.Delay(250);
            }
            Assert.Contains(Path.GetFileName(source), view);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task OpenAsync(IsolatedIde ide, string solution)
    {
        await ide.InvokeAsync("od.open-solution", solution);
        Assert.Equal(solution, (await ide.InvokeAsync("od.solution.status")).GetProperty("path").GetString());
    }

    static IEnumerable<string> Preferences(string config)
        => Directory.Exists(Path.Combine(config, "preferences")) ? Directory.EnumerateFiles(Path.Combine(config, "preferences"), "*.xml") : [];

    static bool Written(string file, string text) => File.Exists(file) && File.ReadAllText(file).Contains(text);
}
