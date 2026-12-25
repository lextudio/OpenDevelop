#nullable enable
using System.Text;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>File > Open: assemblies of the global assembly cache and of a running process, picked in ILSpy's dialogs.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class OpenFromDialogTests(OpenDevelopAppFixture app)
{
    const string Menu = "/SharpDevelop/Workbench/MainMenu/File/Open";

    [Fact]
    public async Task Menu_OffersTheAssemblyCacheOnWindowsOnly_AndProcessesEverywhere()
    {
        JsonElement menu = default;
        // A command hides itself when it is loaded, which showing the menu for the first time begins.
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            menu = await app.InvokeAsync("od.menu.describe-path", Menu);
            var shown = menu.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("visible").GetBoolean())
                .Select(item => item.GetProperty("header").GetString() ?? "").ToArray();
            return shown.Any(header => header.Contains("GAC", StringComparison.Ordinal)) == OperatingSystem.IsWindows()
                && shown.Any(header => header.Contains("Running Process", StringComparison.Ordinal));
        }, TimeSpan.FromSeconds(10)), menu.ToString());
    }

    /// <summary>Choosing one of them is tested without the IDE (OpenFromProcessTests).</summary>
    [Fact]
    public async Task RunningProcesses_AreListed()
    {
        await app.InvokeAsync("od.menu.start-path", Menu, "ICSharpCode.ILSpyAddIn.Commands.OpenFromProcessCommand");
        await FillAsync(await FindAsync(e => Type(e) == "TextBox"), Environment.ProcessId.ToString());
        // This test's own process.
        await FindAsync(e => Text(e) == Environment.ProcessId.ToString() && Type(e) == "TextBlock");
        await FindAsync(e => Text(e) == "OpenDevelop.IntegrationTests" && Type(e) == "TextBlock");
        await app.TapAsync(await FindAsync(e => Type(e) == "Button" && Text(e) == "Cancel"));
        await ClosedAsync("OpenFromProcessDialog");
    }

    async Task ClosedAsync(string dialog)
        => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await app.GetUITreeAsync()).ToString().Contains(dialog, StringComparison.Ordinal), TimeSpan.FromSeconds(30)));

    static string Type(JsonElement element) => element.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "";
    static string Text(JsonElement element) => element.TryGetProperty("text", out var text) ? text.ToString() : "";

    /// <summary>The id of the first such element of the dialog, once there is one.</summary>
    async Task<string> FindAsync(Func<JsonElement, bool> wanted)
    {
        JsonElement[] elements = [];
        string? id = null;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            elements = [.. Below((await app.GetUITreeAsync()).GetProperty("elements")).Where(e => Type(e) == "OpenFromProcessDialog").Take(1).SelectMany(Below)];
            id = elements.Where(wanted).Select(e => e.GetProperty("id").GetString()).FirstOrDefault();
            return id != null;
        }, TimeSpan.FromSeconds(30)), string.Join("\n", elements.Select(e => $"{Type(e)} {Text(e)}")));
        return id!;

        static IEnumerable<JsonElement> Below(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.Array => element.EnumerateArray().SelectMany(Below),
            JsonValueKind.Object => element.TryGetProperty("children", out var children) ? Below(children).Prepend(element) : [element],
            _ => [],
        };
    }

    async Task FillAsync(string id, string text)
    {
        using var http = new HttpClient();
        using var content = new StringContent(JsonSerializer.Serialize(new { elementId = id, text }), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(app.DevFlowBaseUrl + "/api/v1/ui/actions/fill", content);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
