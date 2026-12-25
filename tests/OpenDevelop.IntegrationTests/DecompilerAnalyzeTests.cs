using System.Text.Json;

using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>ILSpy's Analyze pad and scoped search, started from a decompiled file and from the Projects pad.</summary>
[Collection("30 Add-ins and specialized fixtures")]
public sealed class DecompilerAnalyzeTests(OpenDevelopAppFixture app)
{
    [Fact]
    public Task Analyze_OfACalledMethod_ShowsWhoUsesIt() => WithDebugTestAppAsync(async (_, file) =>
    {
        // On the call in Main: the method called is meant, not Main.
        await ChooseAsync(file, "ComputeGreeting(\"World\")", "Analyze");
        JsonElement users = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            users = await app.InvokeAsync("od.ilspy.analyzer-expand", "Used By", "30");
            return users.GetProperty("success").GetBoolean() && !users.GetProperty("loading").GetBoolean() && users.GetProperty("children").GetArrayLength() > 0;
        }, TimeSpan.FromSeconds(60)), "ComputeGreeting: " + users);
        Assert.Contains(users.GetProperty("children").EnumerateArray(), child => child.GetProperty("text").GetString()!.Contains("Program.Main", StringComparison.Ordinal));
    });

    /// <summary>Clicks an item of the editor's context menu with the caret on the text.</summary>
    async Task ChooseAsync(string file, string text, string item)
    {
        var lines = await File.ReadAllLinesAsync(file, TestContext.Current.CancellationToken);
        var line = Array.FindIndex(lines, l => l.Contains(text, StringComparison.Ordinal));
        Assert.True(line >= 0, $"No {text} in {file}");
        var menu = await app.InvokeAsync("od.editor.context-menu", file, line + 1, lines[line].IndexOf(text, StringComparison.Ordinal) + 2, item);
        Assert.True(menu.GetProperty("invoked").GetBoolean(), menu.ToString());
    }

    async Task WithDebugTestAppAsync(Func<string, string, Task> test)
    {
        var assembly = Path.Combine(Path.GetDirectoryName(app.DebugTestProjectPath)!, "bin", "Debug", "net10.0", "DebugTestApp.dll");
        Assert.True(File.Exists(assembly), $"Expected the DebugTestApp fixture to already be built at {assembly} (see prerequisites)");
        await app.InvokeAsync("od.open-file", assembly);
        JsonElement opened = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () =>
        {
            opened = (await app.InvokeAsync("od.assembly-project.status")).GetProperty("assemblies").EnumerateArray()
                .FirstOrDefault(a => a.GetProperty("name").GetString()!.StartsWith("DebugTestApp", StringComparison.Ordinal));
            return opened.ValueKind == JsonValueKind.Object && opened.GetProperty("completed").GetBoolean() && opened.GetProperty("loaded").GetBoolean();
        }, TimeSpan.FromSeconds(90)), "The assembly never became a project: " + opened);
        var name = opened.GetProperty("name").GetString()!;
        try
        {
            var file = Path.Combine(opened.GetProperty("folder").GetString()!, "DebugTestApp", "Program.cs");
            await app.InvokeAsync("od.open-file", file);
            await test(name, file);
        }
        finally
        {
            await app.InvokeAsync("od.assembly-project.close", name);
        }
    }
}
