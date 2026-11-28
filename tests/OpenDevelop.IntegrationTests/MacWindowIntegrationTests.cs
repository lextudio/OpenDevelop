using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The macOS deep integration (fused title bar and native menu bar) in a real IDE of its own: off by default,
/// switched on and off through the real Tools &gt; Options panel exactly as the dialog does, with the window
/// following live. macOS only - the options panel is disabled everywhere else and the window never changes.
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
    public async Task TheOption_IsOffByDefault_AndTheWindowFollowsItLive()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The macOS window integration is macOS-only.");
        string work = Directory.CreateTempSubdirectory("od-it-mac-window-").FullName;
        try
        {
            using var ide = await IsolatedIde.StartAsync(Directory.CreateDirectory(Path.Combine(work, "config")).FullName);

            // Off by default: the system title bar and the in-window menu.
            var initial = await StateAsync(ide);
            Assert.True(initial.GetProperty("supported").GetBoolean());
            Assert.False(initial.GetProperty("enabled").GetBoolean());
            Assert.False(initial.GetProperty("fused").GetBoolean());
            Assert.False(initial.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.True(initial.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.False(initial.GetProperty("fusedTitleVisible").GetBoolean());

            // Ticking the option fuses the title bar, hands the menu to AppKit and draws the title in the strip.
            var on = await StateAsync(ide, "true");
            Assert.True(on.GetProperty("enabled").GetBoolean());
            Assert.True(on.GetProperty("fused").GetBoolean());
            Assert.True(on.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.False(on.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.True(on.GetProperty("fusedTitleVisible").GetBoolean());
            Assert.Equal("OpenDevelop", on.GetProperty("fusedTitleText").GetString());
            Assert.Equal(28d, on.GetProperty("stripHeight").GetDouble());
            // The strip starts after the traffic lights.
            Assert.True(on.GetProperty("stripLeftInset").GetDouble() > 0);
            Assert.Equal(on.GetProperty("captionInsetsLeft").GetDouble(), on.GetProperty("stripLeftInset").GetDouble());

            // Unticking restores everything.
            var off = await StateAsync(ide, "false");
            Assert.False(off.GetProperty("enabled").GetBoolean());
            Assert.False(off.GetProperty("fused").GetBoolean());
            Assert.False(off.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.True(off.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.False(off.GetProperty("fusedTitleVisible").GetBoolean());
            Assert.Equal(JsonValueKind.Null, off.GetProperty("stripHeight").ValueKind);
            Assert.Equal(0d, off.GetProperty("stripLeftInset").GetDouble());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task AnEnabledOption_IsAppliedAtStartup()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "The macOS window integration is macOS-only.");
        string work = Directory.CreateTempSubdirectory("od-it-mac-window-start-").FullName;
        try
        {
            string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
            File.WriteAllText(Path.Combine(config, "OpenDevelopProperties.xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Properties>\n  <Property key=\"CoreProperties.MacWindowIntegration\">True</Property>\n</Properties>\n");

            using var ide = await IsolatedIde.StartAsync(config);
            var state = await StateAsync(ide);
            Assert.True(state.GetProperty("fused").GetBoolean());
            Assert.True(state.GetProperty("nativeMenuBarActive").GetBoolean());
            Assert.False(state.GetProperty("inWindowMenuVisible").GetBoolean());
            Assert.True(state.GetProperty("fusedTitleVisible").GetBoolean());
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
