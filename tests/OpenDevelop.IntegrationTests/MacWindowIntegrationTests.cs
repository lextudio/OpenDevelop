using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The macOS deep integration (fused title bar and native menu bar) in a real IDE of its own: on by default,
/// switched off and back on through the real Tools &gt; Options panel exactly as the dialog does, with the window
/// following live, plus the stored-False startup case. macOS only - the options panel is disabled everywhere
/// else and the window never changes.
/// </summary>
public class MacWindowIntegrationTests
{
    static async Task<JsonElement> StateAsync(IsolatedIde ide, string? enabled = null)
    {
        var result = enabled is null
            ? await ide.InvokeAsync("od.mac-window-integration")
            : await ide.InvokeAsync("od.mac-window-integration", enabled);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        return result.GetProperty("state");
    }

    [Fact]
    public async Task TheOption_IsOnByDefault_AndTheWindowFollowsItLive()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The macOS window integration is macOS-only.");
        string work = Directory.CreateTempSubdirectory("od-it-mac-window-").FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(Directory.CreateDirectory(Path.Combine(work, "config")).FullName);

            // On by default on macOS: the fused title bar with its drawn title and AppKit's menu bar.
            var initial = await StateAsync(ide);
            Assert.True(initial.GetProperty("supported").GetBoolean());
            Assert.True(initial.GetProperty("enabled").GetBoolean());
            Assert.True(initial.GetProperty("fused").GetBoolean());
            Assert.True(initial.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.False(initial.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.True(initial.GetProperty("fusedTitleVisible").GetBoolean());
            Assert.Equal("OpenDevelop", initial.GetProperty("fusedTitleText").GetString());
            Assert.Equal(28d, initial.GetProperty("stripHeight").GetDouble());
            // The strip starts after the traffic lights.
            Assert.True(initial.GetProperty("stripLeftInset").GetDouble() > 0);
            Assert.Equal(initial.GetProperty("captionInsetsLeft").GetDouble(), initial.GetProperty("stripLeftInset").GetDouble());

            // Turning it off restores the system title bar and the in-window menu.
            var off = await StateAsync(ide, "false");
            Assert.False(off.GetProperty("enabled").GetBoolean());
            Assert.False(off.GetProperty("fused").GetBoolean());
            Assert.False(off.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.True(off.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.False(off.GetProperty("fusedTitleVisible").GetBoolean());
            Assert.Equal(JsonValueKind.Null, off.GetProperty("stripHeight").ValueKind);
            Assert.Equal(0d, off.GetProperty("stripLeftInset").GetDouble());

            // Turning it back on fuses the window again without a restart.
            var on = await StateAsync(ide, "true");
            Assert.True(on.GetProperty("fused").GetBoolean());
            Assert.True(on.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.False(on.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.True(on.GetProperty("fusedTitleVisible").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static string[] Brushes(JsonElement state, string name)
    {
        var brushes = state.GetProperty(name).EnumerateArray().Select(b => b.GetString()!).ToArray();
        Assert.NotEmpty(brushes);
        return brushes;
    }

    [Fact]
    public async Task TheDockingFrameAndSplitters_AreClearOnlyWhileTheMaterialShows()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The macOS window integration is macOS-only.");
        const string clear = "#00FFFFFF";
        string work = Directory.CreateTempSubdirectory("od-it-mac-window-glass-").FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(Directory.CreateDirectory(Path.Combine(work, "config")).FullName);
            var initial = await StateAsync(ide);
            Assert.SkipUnless(initial.GetProperty("glassActive").GetBoolean(), "This host shows no window material.");

            // The default material is the nearest to Windows Mica Alt, and the host shows what was asked for.
            Assert.Equal("MicaAlt", initial.GetProperty("backdropRequested").GetString());
            Assert.Equal("MicaAlt", initial.GetProperty("actualBackdrop").GetString());

            // Another material from the option's list replaces it without a restart.
            foreach (string material in new[] { "Acrylic", "ThinAcrylic", "Mica", "MicaAlt" })
            {
                var changed = (await ide.InvokeAsync("od.mac-window-integration", "", "", material)).GetProperty("state");
                Assert.Equal(material, changed.GetProperty("backdropRequested").GetString());
                Assert.Equal(material, changed.GetProperty("actualBackdrop").GetString());
                Assert.True(changed.GetProperty("glassActive").GetBoolean());
            }

            // A theme change replaces the theme's brushes; the cleared ones must stay in front of them.
            foreach (string theme in new[] { "Dark", "Blue", "Light" })
            {
                await ide.InvokeAsync("od.workbench.set-theme", theme);
                var state = await StateAsync(ide);
                Assert.Equal(new[] { clear }, Brushes(state, "dockingFrameBackgrounds"));
                Assert.Equal(new[] { clear }, Brushes(state, "splitterBackgrounds"));
                Assert.DoesNotContain(clear, Brushes(state, "paneBackgrounds"));
            }

            // Without the material the theme's solid brushes come back.
            var off = await StateAsync(ide, "false");
            Assert.False(off.GetProperty("glassActive").GetBoolean());
            Assert.DoesNotContain(clear, Brushes(off, "dockingFrameBackgrounds"));
            Assert.DoesNotContain(clear, Brushes(off, "splitterBackgrounds"));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task AnExplicitlyDisabledOption_IsHonouredAtStartup()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The macOS window integration is macOS-only.");
        string work = Directory.CreateTempSubdirectory("od-it-mac-window-start-").FullName;
        try
        {
            string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
            File.WriteAllText(Path.Combine(config, "OpenDevelopProperties.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n  <Property key=\"CoreProperties.MacWindowIntegration\">False</Property>\n</Properties>\n");

            using var ide = await IsolatedIde.StartAsync(config);
            var state = await StateAsync(ide);
            // The default is on, so a stored False is the only way this test proves the property wins.
            Assert.False(state.GetProperty("enabled").GetBoolean());
            Assert.False(state.GetProperty("fused").GetBoolean());
            Assert.False(state.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.True(state.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.False(state.GetProperty("fusedTitleVisible").GetBoolean());
            Assert.Equal(JsonValueKind.Null, state.GetProperty("stripHeight").ValueKind);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
