using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Roslynator's refactorings in the real light bulb. The Roslyn backend loads them from the Roslynator/ folder that
/// LanguageServices.Roslyn.csproj copies out of the Roslynator.Refactorings package
/// (doc/technotes/language-services.md, "Planned: Roslynator Refactorings and Fixes in the Roslyn Backend"); the fact asks for what the
/// light bulb offers at a class declaration (<c>od.editor.bulb-actions</c>, the real provider collection, not a direct language-service
/// query) and runs one of the actions through the editor. "Comment out class" is a Roslynator refactoring; Roslyn has none of that name.
/// The project needs no package, so nothing is restored.
/// </summary>
[Collection("96 Roslynator refactorings (isolated IDE)")]
public sealed class RoslynatorRefactoringsIntegrationTests
{
    const string Source = "class C\n{\n    void M(int x)\n    {\n    }\n}\n";

    [Fact]
    public async Task LightBulb_OffersARoslynatorRefactoring_AndAppliesIt()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-roslynator-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(work, "project");
        Directory.CreateDirectory(Path.Combine(work, "config"));
        Directory.CreateDirectory(project);
        await File.WriteAllTextAsync(Path.Combine(project, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Library</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
        string file = Path.Combine(project, "Class1.cs");
        await File.WriteAllTextAsync(file, Source);
        string solution = Path.Combine(project, "App.slnx");
        await File.WriteAllTextAsync(solution, "<Solution>\n  <Project Path=\"App.csproj\" />\n</Solution>\n");

        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            // The `{` on line 2: the language service needs the project loaded before it answers, so poll.
            int offset = Source.IndexOf('{');
            JsonElement bulb = default;
            string[] titles = Array.Empty<string>();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            do
            {
                bulb = await ide.InvokeAsync("od.editor.bulb-actions", file, offset);
                titles = bulb.TryGetProperty("actions", out var list)
                    ? list.EnumerateArray().Select(a => a.GetProperty("title").GetString() ?? "").ToArray()
                    : Array.Empty<string>();
                if (titles.Contains("Comment out class") || DateTime.UtcNow >= deadline)
                    break;
                await Task.Delay(1000);
            } while (true);
            Assert.Contains("Comment out class", titles);

            // Through the light bulb's own execute path: true only when the service returned edits and they were applied.
            var applied = await ide.InvokeAsync("od.editor.bulb-actions", file, offset, "Comment out class");
            Assert.True(applied.GetProperty("applied").GetBoolean(), applied.ToString());
        }
        finally
        {
            ide.Dispose();
            try { Directory.Delete(work, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
