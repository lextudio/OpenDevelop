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

    static async Task<(string Work, string Solution, string File)> CreateProjectAsync(string? editorConfig)
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-roslynator-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(work, "project");
        Directory.CreateDirectory(Path.Combine(work, "config"));
        Directory.CreateDirectory(project);
        await File.WriteAllTextAsync(Path.Combine(project, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Library</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
        string file = Path.Combine(project, "Class1.cs");
        await File.WriteAllTextAsync(file, Source);
        if (editorConfig != null)
            await File.WriteAllTextAsync(Path.Combine(project, ".editorconfig"), editorConfig);
        string solution = Path.Combine(project, "App.slnx");
        await File.WriteAllTextAsync(solution, "<Solution>\n  <Project Path=\"App.csproj\" />\n</Solution>\n");
        return (work, solution, file);
    }

    /// <summary>The light bulb's titles at the class body's brace, polled until the predicate holds or the budget is spent.</summary>
    static async Task<string[]> BulbTitlesAsync(IsolatedIde ide, string file, Func<string[], bool> done, int seconds = 90)
    {
        int offset = Source.IndexOf('{');
        string[] titles = Array.Empty<string>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (true)
        {
            var bulb = await ide.InvokeAsync("od.editor.bulb-actions", file, offset);
            titles = bulb.TryGetProperty("actions", out var list)
                ? list.EnumerateArray().Select(a => a.GetProperty("title").GetString() ?? "").ToArray()
                : Array.Empty<string>();
            if (done(titles) || DateTime.UtcNow >= deadline)
                return titles;
            await Task.Delay(1000);
        }
    }

    [Fact]
    public async Task LightBulb_OffersARoslynatorRefactoring_AndAppliesIt()
    {
        var (work, solution, file) = await CreateProjectAsync(editorConfig: null);
        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            // The `{` on line 2: the language service needs the project loaded before it answers, so poll.
            var titles = await BulbTitlesAsync(ide, file, t => t.Contains("Comment out class"));
            Assert.Contains("Comment out class", titles);

            // Through the light bulb's own execute path: true only when the service returned edits and they were applied.
            // The list is computed again for it, and the project can be loaded again meanwhile (its restore has just finished), which
            // cancels that; then nothing was run and the answer is an error.
            JsonElement applied = default;
            await OpenDevelopAppFixture.PollUntilAsync(async () => {
                applied = await ide.InvokeAsync("od.editor.bulb-actions", file, Source.IndexOf('{'), "Comment out class");
                return applied.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(30));
            Assert.True(applied.TryGetProperty("applied", out var ran) && ran.GetBoolean(), applied.ToString());
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task EditorConfig_RoslynatorSwitches_TurnRefactoringsOffWithoutTouchingRoslyns()
    {
        // Roslynator reads its own switches from the analyzer config of the document, which the workspace takes from the project's
        // .editorconfig: roslynator_refactorings.enabled turns every refactoring off, roslynator_refactoring.<name>.enabled one
        // (the name is the refactoring's, not the menu title: "Comment out class" is comment_out_member_declaration).
        var (work, solution, file) = await CreateProjectAsync(
            "root = true\n\n[*.cs]\nroslynator_refactoring.comment_out_member_declaration.enabled = false\n");
        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            // The first answers can precede the project's .editorconfig reaching the workspace, so wait for the bulb to settle: the
            // switched-off refactoring gone while its neighbours (Roslynator's other class refactorings, Roslyn's own) remain.
            var titles = await BulbTitlesAsync(ide, file, t => t.Contains("Copy class") && !t.Contains("Comment out class"));
            Assert.Contains("Copy class", titles);
            Assert.DoesNotContain("Comment out class", titles);
            Assert.Contains(titles, t => t.StartsWith("Rename ", StringComparison.Ordinal));
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task EditorConfig_RoslynatorRefactoringsDisabledAsAWhole_KeepOnlyWhatIsReEnabled()
    {
        // roslynator_refactorings.enabled = false turns every refactoring off, and a refactoring's own key set to true turns that one back on.
        // Re-enabling one keeps this from passing vacuously: "Copy class" being offered proves Roslynator is loaded and answering, and the
        // class refactorings that were not re-enabled being absent proves the whole-refactorings key does its job.
        var (work, solution, file) = await CreateProjectAsync(
            "root = true\n\n[*.cs]\nroslynator_refactorings.enabled = false\nroslynator_refactoring.copy_member_declaration.enabled = true\n");
        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            // The first answers can precede the project's .editorconfig reaching the workspace (then all four class refactorings are offered).
            var titles = await BulbTitlesAsync(ide, file, t => t.Contains("Copy class")
                && !t.Contains("Comment out class") && !t.Contains("Remove class") && !t.Contains("Remove all members"));
            Assert.Contains("Copy class", titles);
            Assert.DoesNotContain("Comment out class", titles);
            Assert.DoesNotContain("Remove class", titles);
            Assert.DoesNotContain("Remove all members", titles);
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task ProjectReferencingAnotherVersionOfABundledPackage_IsToldToRemoveTheReference()
    {
        // OpenDevelop bundles Roslynator.CodeFixes 5.0.1; an assembly cannot be loaded in two versions, so a project that references the
        // package in 4.16.1 cannot have its copy loaded. That used to be silent; now the file carries a warning (OD0002) saying what to remove,
        // and the bundled refactorings keep working. The package is restored from nuget.org by the IDE, so the folder is trusted.
        var (work, solution, file) = await CreateProjectAsync(editorConfig: null);
        string project = Path.GetDirectoryName(solution)!;
        await File.WriteAllTextAsync(Path.Combine(project, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Library</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n" +
            "  <ItemGroup>\n    <PackageReference Include=\"Roslynator.CodeFixes\" Version=\"4.16.1\" PrivateAssets=\"all\" />\n  </ItemGroup>\n</Project>\n");
        string config = Path.Combine(work, "config");
        await File.WriteAllTextAsync(Path.Combine(config, "workspace-trust.json"),
            JsonSerializer.Serialize(new
            {
                version = 1,
                trusted = new[] { new { path = project, trustedAt = DateTime.UtcNow, source = "integration test" } },
            }, new JsonSerializerOptions { WriteIndented = true }));
        using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

            var failures = new List<JsonElement>();
            string raw = "";
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(150);
            do
            {
                var diagnostics = await ide.InvokeAsync("od.diagnostics", file);
                raw = diagnostics.ToString();
                failures = diagnostics.TryGetProperty("diagnostics", out var list)
                    ? list.EnumerateArray().Where(d => d.GetProperty("id").GetString() == "OD0002").ToList()
                    : new List<JsonElement>();
                if (failures.Count > 0 || DateTime.UtcNow >= deadline) break;
                await Task.Delay(1000);
            } while (true);
            if (failures.Count == 0) {
                // The package is restored from nuget.org by the IDE; say what its restore and build did, so a missing
                // OD0002 can be told apart from a restore that never ran or never reached the feed.
                string restore = (await ide.InvokeAsync("od.output-text", "Restore")).TryGetProperty("text", out var restoreText) ? restoreText.GetString() ?? "" : "(no Restore output)";
                string build = (await ide.InvokeAsync("od.output-text", "Build")).TryGetProperty("text", out var buildText) ? buildText.GetString() ?? "" : "(no Build output)";
                // What the IDE pushed to the language service and when: without the package's analyzers in it there is nothing to clash.
                string log = string.Join(Environment.NewLine, ide.Output.Split('\n')
                    .Where(l => l.Contains(" WARN ") || l.Contains("LanguageServiceProjectSnapshot") || l.Contains("solution-open/") || l.Contains("nalyzer")));
                Assert.Fail("no OD0002 diagnostic: " + raw + Environment.NewLine + "Restore output: " + restore + Environment.NewLine + "Build output: " + build
                    + Environment.NewLine + "IDE log: " + log);
            }
            // The package ships several assemblies (each Roslynator package carries privately renamed copies of its libraries) and they all
            // clash; they are reported together, once.
            var failure = Assert.Single(failures);
            string message = failure.GetProperty("message").GetString() ?? "";
            Assert.Contains("Roslynator", message);
            Assert.Contains("remove this project's reference", message);

            var titles = await BulbTitlesAsync(ide, file, t => t.Contains("Comment out class"));
            Assert.Contains("Comment out class", titles);
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }
}
