using System.Diagnostics;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The IDE under a head that owns the application and its loop (HostedStartup): what a tablet or a web page does, with a head small enough
/// to run on the desktop (tests/fixtures/HostedStartupHead).
/// </summary>
public class HostedStartupTests
{
    [Fact]
    public async Task AHeadThatOwnsTheLoop_StartsTheIde_AndEndsWithItsWindow()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(OpenDevelopAppFixture.LocateOpenDevelopProject())!, "..", "..", ".."));
        string head = Path.Combine(root, "tests", "fixtures", "HostedStartupHead", "bin", "Debug", "net11.0", "HostedStartupHead.dll");
        Assert.True(File.Exists(head), $"'{head}' was not found; building this test project builds it.");
        string work = Directory.CreateTempSubdirectory("od-it-hosted-").FullName;
        try
        {
            string config = Path.Combine(work, "config"), file = Path.Combine(work, "note.txt");
            File.WriteAllText(file, "opened by the head");
            using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?>
            {
                ["DOTNET_STARTUP_HOOKS"] = head,
                ["HEAD_ROOT"] = root,
                ["HEAD_CONFIG"] = config,
                ["HEAD_FILE"] = file,
            });
            Assert.Contains("head: add-ins before the services: 0", ide.Output);
            Assert.Contains("head: core started, services registered: True", ide.Output);
            Assert.Contains("head: workbench shown, ends with OnMainWindowClose", ide.Output);

            var watch = Stopwatch.StartNew();
            string view = "";
            while (watch.Elapsed < TimeSpan.FromSeconds(30) && !view.Contains("note.txt"))
            {
                view = (await ide.InvokeAsync("od.active-view")).ToString();
                await Task.Delay(200);
            }
            Assert.Contains("note.txt", view);

            // Closing the window ends the loop, and the IDE writes its settings on the way.
            await ide.CloseAsync();
            Assert.Contains("head: loop ended", ide.Output);
            Assert.True(File.Exists(Path.Combine(config, "OpenDevelopProperties.xml")), ide.Output);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
