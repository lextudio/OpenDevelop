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

    [Fact]
    public async Task OptionsOfILSpy_HoldForItsDocuments()
    {
        var assembly = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
        Assert.True((await app.InvokeAsync("od.ilspy.open-assembly", assembly)).GetProperty("opened").GetBoolean());
        Assert.Contains("namespace DebugTestApp;", await DecompileAsync());
        // Not on the IDE's own page.
        await ToggleAsync("Use file-scoped namespace declarations");
        try
        {
            Assert.DoesNotContain("namespace DebugTestApp;", await DecompileAsync());
        }
        finally
        {
            await ToggleAsync("Use file-scoped namespace declarations");
        }
        Assert.Contains("namespace DebugTestApp;", await DecompileAsync());

        async Task<string> DecompileAsync()
            => (await app.InvokeAsync("od.ilspy.decompile-type", "DebugTestApp", "DebugTestApp.Program")).GetProperty("outputSnippet").GetString()!;

        async Task ToggleAsync(string option)
        {
            await app.InvokeAsync("od.menu.start-path", "/SharpDevelop/Workbench/ToolBar/ILSpy", "ICSharpCode.ILSpyAddIn.Commands.IlSpyOptionsCommand");
            await app.TapAsync(await FindAsync(e => Type(e) == "CheckBox" && Text(e) == option, "OptionsDialog"));
            await app.TapAsync(await FindAsync(e => Type(e) == "Button" && Text(e) == "OK", "OptionsDialog"));
            await ClosedAsync("OptionsDialog");
        }
    }

    /// <summary>File > Open > File: a native library or a damaged assembly is no text, a script that has the extension is.</summary>
    [Fact]
    public async Task AFileWithoutAnAssembly_IsNotShownAsText()
    {
        string folder = Directory.CreateTempSubdirectory("od-no-assembly-").FullName;
        string damaged = Path.Combine(folder, "damaged.dll"), text = Path.Combine(folder, "text.dll");
        try
        {
            File.WriteAllBytes(damaged, File.ReadAllBytes(typeof(OpenFromDialogTests).Assembly.Location)[..5000]);
            File.WriteAllText(text, "echo this is only text");
            await app.InvokeAsync("od.test.suppressed-dialogs", true);
            var opened = await app.InvokeAsync("od.open-file", damaged);
            Assert.False(opened.GetProperty("opened").GetBoolean(), opened.ToString());
            JsonElement dialogs = default;
            Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
            {
                dialogs = (await app.InvokeAsync("od.test.suppressed-dialogs")).GetProperty("dialogs");
                return dialogs.EnumerateArray().Any(dialog => dialog.GetString()!.Contains("No .NET assembly was found in " + damaged, StringComparison.Ordinal));
            }, TimeSpan.FromSeconds(10)), dialogs.ToString());

            opened = await app.InvokeAsync("od.open-file", text);
            Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
            Assert.Contains("AvalonEdit", opened.GetProperty("viewContentType").GetString());
        }
        finally
        {
            await app.InvokeAsync("od.close-all-document-views");
            Directory.Delete(folder, true);
        }
    }

    async Task ClosedAsync(string dialog)
        => Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => !(await app.GetUITreeAsync()).ToString().Contains(dialog, StringComparison.Ordinal), TimeSpan.FromSeconds(30)));

    static string Type(JsonElement element) => element.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "";
    static string Text(JsonElement element) => element.TryGetProperty("text", out var text) ? text.ToString() : "";

    /// <summary>The id of the first such element of the dialog, once there is one.</summary>
    async Task<string> FindAsync(Func<JsonElement, bool> wanted, string dialog = "OpenFromProcessDialog")
    {
        JsonElement[] elements = [];
        string? id = null;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            elements = [.. Below((await app.GetUITreeAsync()).GetProperty("elements")).Where(e => Type(e) == dialog).Take(1).SelectMany(Below)];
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
