using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// StyleCop.Analyzers (the Roslyn analyzers of DotNetAnalyzers/StyleCopAnalyzers) in a real IDE. OpenDevelop has no StyleCop
/// feature of its own: the project's package reference puts the analyzer assemblies into the Roslyn workspace, and what these
/// facts ask is whether the path works - restore, analyzer discovery, diagnostics for an open file, stylecop.json - and what the
/// workspace trust setting does to it (a restricted workspace has no language service at all). .editorconfig severities, .globalconfig
/// and the project's NoWarn / WarningsAsErrors properties are covered too: the Roslyn workspace receives them without a build
/// (doc/technotes/language-services.md, "Analyzers in the Roslyn Backend").
///
/// Each fact starts its own IDE and a throwaway project that needs the package from nuget.org (restored by the IDE's build).
/// The test IDE runs with workspace trust OFF unless a fact sets OD_WORKSPACE_TRUST=1, which is the product's default: with trust
/// on, a workspace is either restricted (nothing trusted yet) or trusted (its folder is in the trust store of the IDE's config
/// directory). The facts cover trust off, trust on and restricted, and trust on and trusted.
/// </summary>
[Collection("95 StyleCop analyzers (isolated IDE)")]
public sealed class StyleCopAnalyzersIntegrationTests
{
    const string StyleCopVersion = "1.3.180";

    const string ClassWithViolations =
        "using System;\n\nnamespace App\n{\n    public class lowerCase\n    {\n        private int unused;\n\n        public void M() { Console.WriteLine(1); }\n    }\n}\n";

    static async Task<(string Solution, string File)> CreateProjectAsync(string root, string? stylecopJson = null, string? editorConfig = null)
    {
        string dir = Path.Combine(root, "project");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "App.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Library</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n" +
            "    <Nullable>enable</Nullable>\n  </PropertyGroup>\n  <ItemGroup>\n" +
            $"    <PackageReference Include=\"StyleCop.Analyzers\" Version=\"{StyleCopVersion}\" PrivateAssets=\"all\" />\n" +
            (stylecopJson != null ? "    <AdditionalFiles Include=\"stylecop.json\" />\n" : "") +
            "  </ItemGroup>\n</Project>\n");
        if (stylecopJson != null)
            await File.WriteAllTextAsync(Path.Combine(dir, "stylecop.json"), stylecopJson);
        if (editorConfig != null)
            await File.WriteAllTextAsync(Path.Combine(dir, ".editorconfig"), editorConfig);
        string file = Path.Combine(dir, "Class1.cs");
        await File.WriteAllTextAsync(file, ClassWithViolations);
        string solution = Path.Combine(dir, "App.slnx");
        await File.WriteAllTextAsync(solution, "<Solution>\n  <Project Path=\"App.csproj\" />\n</Solution>\n");
        return (solution, file);
    }

    static async Task OpenAndBuildAsync(IsolatedIde ide, string solution)
    {
        var open = await ide.InvokeAsync("od.open-solution", solution);
        Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
        JsonElement tree = default;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            tree = await ide.InvokeAsync("od.solution-tree");
            if (tree.GetProperty("projects").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "App" && p.GetProperty("files").GetArrayLength() > 0))
                break;
            await Task.Delay(500);
        }
        // The build restores the package from nuget.org and compiles with the analyzers.
        var build = await ide.InvokeAsync("od.build-solution", "App", "rebuild");
        Assert.True(build.GetProperty("result").GetString() == "Success", build.ToString());
    }

    /// <summary>The diagnostic ids reported for a file, polled until the predicate holds or the budget is spent.</summary>
    static async Task<(string[] Ids, string Raw)> DiagnosticsAsync(IsolatedIde ide, string file, Func<string[], bool> done, int seconds = 90)
    {
        JsonElement last = default;
        string[] ids = Array.Empty<string>();
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (true)
        {
            last = await ide.InvokeAsync("od.diagnostics", file);
            ids = last.TryGetProperty("diagnostics", out var list)
                ? list.EnumerateArray().Select(d => d.GetProperty("id").GetString() ?? "").ToArray()
                : Array.Empty<string>();
            if (done(ids) || DateTime.UtcNow >= deadline)
                return (ids, last.ToString());
            await Task.Delay(1000);
        }
    }

    static async Task<JsonElement> ErrorTagsAsync(IsolatedIde ide, Func<JsonElement, bool> done, int seconds = 20)
    {
        JsonElement last = default;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        do
        {
            last = await ide.InvokeAsync("od.editor.error-tags");
            if (done(last) || DateTime.UtcNow >= deadline)
                return last;
            await Task.Delay(500);
        } while (true);
    }

    /// <summary>Marks a folder as trusted in the trust store of an IDE's own config directory (what choosing "Trust" writes).</summary>
    static async Task TrustFolderAsync(string configDir, string folder)
    {
        Directory.CreateDirectory(configDir);
        await File.WriteAllTextAsync(Path.Combine(configDir, "workspace-trust.json"),
            JsonSerializer.Serialize(new
            {
                version = 1,
                trusted = new[] { new { path = folder, trustedAt = DateTime.UtcNow, source = "integration test" } },
            }, new JsonSerializerOptions { WriteIndented = true }));
    }

    static async Task<IsolatedIde> StartTrustedIdeAsync(string configDir, string solution)
    {
        await TrustFolderAsync(configDir, Path.GetDirectoryName(solution)!);
        return await IsolatedIde.StartAsync(configDir,
            new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
    }

    static string[] StyleCopIds(string[] ids) => ids.Where(x => x.StartsWith("SA", StringComparison.Ordinal)).Distinct().OrderBy(x => x).ToArray();

    [Fact]
    public async Task StyleCopAnalyzers_ReferencedByAProject_ReportDiagnosticsForAnOpenFile()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            await OpenAndBuildAsync(ide, solution);
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Length >= 6);
            // (The unused field gives the compiler itself a diagnostic, CS0169, so the restricted-workspace fact can tell "no analyzers" from "no analysis at all".)
            // A using directive outside the namespace (SA1200, the default wants it inside), a lower-case class name (SA1300), no file header (SA1633), no documentation
            // (SA1600), the file name not matching the type (SA1649), a one-line method body (SA1502).
            Assert.True(new[] { "SA1200", "SA1300", "SA1502", "SA1600", "SA1633", "SA1649" }.All(StyleCopIds(ids).Contains),
                "StyleCop ids: " + string.Join(",", StyleCopIds(ids)) + "\n" + raw);
            var errorTags = await ErrorTagsAsync(ide, result => result.GetProperty("tags").EnumerateArray().Any(tag =>
                (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal)));
            Assert.True(errorTags.GetProperty("active").GetBoolean(), errorTags.ToString());
            Assert.Contains(errorTags.GetProperty("tags").EnumerateArray(), tag =>
                tag.GetProperty("errorType").GetString() == "warning"
                && (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal));
            // The adjacent light-bulb menu is the language-service action provider; analyzer
            // fixes/suppressions that Roslyn exposes at a diagnostic span therefore appear in the
            // same popup rather than needing a StyleCop-specific UI path.
            var bulb = await ide.InvokeAsync("od.editor.bulb-actions", file, 84);
            Assert.True(bulb.GetProperty("success").GetBoolean(), bulb.ToString());
            Assert.Contains("ICSharpCode.SharpDevelop.LanguageServices.CodeActions",
                bulb.GetProperty("providers").EnumerateArray().Select(p => p.GetString()));
            // At their default severity, which an .editorconfig would have to change.
            var report = await ide.InvokeAsync("od.diagnostics", file);
            Assert.All(report.GetProperty("diagnostics").EnumerateArray().Where(d => d.GetProperty("id").GetString()!.StartsWith("SA")),
                d => Assert.Equal("Warning", d.GetProperty("severity").GetString()));
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task StyleCopJson_ChangesWhatARuleConsidersCorrect()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        // The default wants using directives INSIDE the namespace (SA1200 fires for the sample); this asks for outside.
        var (solution, file) = await CreateProjectAsync(work, stylecopJson:
            "{\n  \"$schema\": \"https://raw.githubusercontent.com/DotNetAnalyzers/StyleCopAnalyzers/master/StyleCop.Analyzers/StyleCop.Analyzers/Settings/stylecop.schema.json\",\n" +
            "  \"settings\": { \"orderingRules\": { \"usingDirectivesPlacement\": \"outsideNamespace\" } }\n}\n");
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            await OpenAndBuildAsync(ide, solution);
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Contains("SA1300"));
            await Task.Delay(3000);
            ids = (await DiagnosticsAsync(ide, file, _ => true)).Ids;
            Assert.Contains("SA1300", StyleCopIds(ids));      // the analyzers are running...
            Assert.DoesNotContain("SA1200", StyleCopIds(ids)); // ...and stylecop.json (an AdditionalFiles item) reached them
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task RestrictedWorkspace_HasNoLanguageService_SoNoAnalyzerRuns()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        try
        {
            // Trusted workspaces enable all language-service capabilities: restore, so the package assets are on disk, and see the diagnostics: the
            // analyzers' and the compiler's own (CS0169, the unused field).
            using (var trusted = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution))
            {
                await OpenAndBuildAsync(trusted, solution);
                Assert.True((await trusted.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
                var (ids, raw) = await DiagnosticsAsync(trusted, file, i => StyleCopIds(i).Length >= 6 && i.Contains("CS0169"));
                Assert.True(StyleCopIds(ids).Length >= 6, raw);
                Assert.Contains("CS0169", ids);
            }

            // The same restored project with workspace trust on and nothing trusted yet. The restricted state denies the whole
            // semantic-analysis capability (TrustCapability.SemanticAnalysis: completion, diagnostics, navigation), not only the
            // loading of analyzers, so there is no language service for the file and no diagnostic of any kind, the compiler's
            // included. (LoadAnalyzers is a second gate behind that one; both open and close with the same trust state.)
            using var restricted = await IsolatedIde.StartAsync(Path.Combine(work, "config-restricted"),
                new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
            var open = await restricted.InvokeAsync("od.open-solution", solution);
            Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
            var restrictedMenu = await restricted.InvokeAsync("od.project-browser.context-menu", "Project", "App");
            var restoreItem = restrictedMenu.GetProperty("items").EnumerateArray().Single(item =>
                item.TryGetProperty("id", out var id) && id.GetString() == "RestoreProject");
            Assert.False(restoreItem.GetProperty("enabled").GetBoolean());
            Assert.True((await restricted.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            await Task.Delay(8000); // a late start of the language service would show by now
            var report = await restricted.InvokeAsync("od.diagnostics", file);
            Assert.Equal(0, report.GetProperty("count").GetInt32());
            Assert.Contains("no language service", report.GetProperty("error").GetString());
        }
        finally
        {
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task TrustedWorkspace_WithTrustOn_RestoresBuildsAndRunsTheAnalyzers()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        string configDir = Path.Combine(work, "config");
        Directory.CreateDirectory(configDir);
        var (solution, file) = await CreateProjectAsync(work, stylecopJson:
            "{\n  \"settings\": { \"orderingRules\": { \"usingDirectivesPlacement\": \"outsideNamespace\" } }\n}\n");
        // Trust is ON, as in the product, and this project folder is in the trust store: the whole path, from the build that
        // restores the package (TrustCapability.ExecuteBuild) to the diagnostics (SemanticAnalysis, LoadAnalyzers), must be open.
        await TrustFolderAsync(configDir, Path.GetDirectoryName(solution)!);
        using var ide = await IsolatedIde.StartAsync(configDir, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
        try
        {
            await OpenAndBuildAsync(ide, solution);
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Contains("SA1300") && i.Contains("CS0169"));
            Assert.True(StyleCopIds(ids).Contains("SA1300") && ids.Contains("CS0169"),
                "A trusted workspace with trust on reported: " + raw + "\nIDE output tail:\n" + ide.Output[^Math.Min(ide.Output.Length, 3000)..]);
            await Task.Delay(3000);
            ids = (await DiagnosticsAsync(ide, file, _ => true)).Ids;
            Assert.True(StyleCopIds(ids).Length >= 4, string.Join(",", ids));
            Assert.DoesNotContain("SA1200", StyleCopIds(ids)); // stylecop.json reached the analyzers in this state too
        }
        finally
        {
            ide.Dispose();
            await TestFolder.TryDeleteAsync(work);
        }
    }

    [Fact]
    public async Task ProjectWarningOptionsAndGlobalConfig_ReachAnalyzerDiagnostics()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        var (solution, file) = await CreateProjectAsync(work);
        string directory = Path.GetDirectoryName(solution)!;
        string project = Path.Combine(directory, "App.csproj");
        string text = await File.ReadAllTextAsync(project);
        text = text.Replace("<Nullable>enable</Nullable>", "<Nullable>enable</Nullable><NoWarn>SA1300</NoWarn><WarningsAsErrors>SA1633</WarningsAsErrors>")
            .Replace("</Project>", "<ItemGroup><GlobalAnalyzerConfigFiles Include=\"custom.globalconfig\" /></ItemGroup></Project>");
        await File.WriteAllTextAsync(project, text);
        await File.WriteAllTextAsync(Path.Combine(directory, "custom.globalconfig"),
            "is_global = true\ndotnet_diagnostic.SA1600.severity = suggestion\n");
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (_, raw) = await DiagnosticsAsync(ide, file, ids => ids.Contains("SA1633") && ids.Contains("SA1600"), seconds: 150);
            using var report = JsonDocument.Parse(raw);
            var diagnostics = report.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
            Assert.DoesNotContain(diagnostics, d => d.GetProperty("id").GetString() == "SA1300");
            Assert.Equal("Error", diagnostics.First(d => d.GetProperty("id").GetString() == "SA1633").GetProperty("severity").GetString());
            Assert.Equal("Info", diagnostics.First(d => d.GetProperty("id").GetString() == "SA1600").GetProperty("severity").GetString());
        }
        finally { ide.Dispose(); await TestFolder.TryDeleteAsync(work); }
    }

    [Fact]
    public async Task EditorConfig_ControlsAnalyzerSeverityWithoutBuilding()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        var (solution, file) = await CreateProjectAsync(work, editorConfig:
            "root = true\n[*.cs]\ndotnet_diagnostic.SA1300.severity = none\ndotnet_diagnostic.SA1633.severity = error\ndotnet_diagnostic.SA1600.severity = suggestion\n");
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (_, raw) = await DiagnosticsAsync(ide, file, ids => ids.Contains("SA1633") && ids.Contains("SA1600"), seconds: 150);
            using var report = JsonDocument.Parse(raw);
            var diagnostics = report.RootElement.GetProperty("diagnostics").EnumerateArray().ToArray();
            Assert.DoesNotContain(diagnostics, d => d.GetProperty("id").GetString() == "SA1300");
            Assert.Equal("Error", diagnostics.First(d => d.GetProperty("id").GetString() == "SA1633").GetProperty("severity").GetString());
            Assert.Equal("Info", diagnostics.First(d => d.GetProperty("id").GetString() == "SA1600").GetProperty("severity").GetString());
        }
        finally { ide.Dispose(); await TestFolder.TryDeleteAsync(work); }
    }

    [Fact]
    public async Task TrustedWorkspace_NoBuild_OnlyOpen_RestoresAndLoadsAnalyzers()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            var open = await ide.InvokeAsync("od.open-solution", solution);
            Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Length > 0, seconds: 150);
            bool assets = File.Exists(Path.Combine(work, "project", "obj", "project.assets.json"));
            Assert.Contains("SA1300", StyleCopIds(ids));
            Assert.True(assets, "Opening a trusted project must restore its design-time analyzer graph.");
            var errorTags = await ErrorTagsAsync(ide, result => result.GetProperty("tags").EnumerateArray().Any(tag =>
                (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal)), seconds: 30);
            Assert.Contains(errorTags.GetProperty("tags").EnumerateArray(), tag =>
                tag.GetProperty("errorType").GetString() == "warning"
                && (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal));
            // A new syntax error after initial diagnostics must replace the visible tag set on
            // the typing debounce, rather than an older workspace-refresh callback restoring
            // stale StyleCop-only tags.
            var typed = await ide.InvokeAsync("od.editor.type-text", "!", 0);
            Assert.True(typed.GetProperty("success").GetBoolean(), typed.ToString());
            errorTags = await ErrorTagsAsync(ide, result => result.GetProperty("tags").EnumerateArray().Any(tag =>
                (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("CS", StringComparison.Ordinal)), seconds: 30);
            Assert.Contains(errorTags.GetProperty("tags").EnumerateArray(), tag =>
                tag.GetProperty("errorType").GetString() == "syntax error"
                && (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("CS", StringComparison.Ordinal));
            var undo = await ide.InvokeAsync("od.editor.editing-command", "Undo");
            Assert.True(undo.GetProperty("executed").GetBoolean(), undo.ToString());
            errorTags = await ErrorTagsAsync(ide, result => result.GetProperty("tags").EnumerateArray().Any(tag =>
                (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal)), seconds: 30);
            Assert.Contains(errorTags.GetProperty("tags").EnumerateArray(), tag =>
                (tag.GetProperty("toolTip").GetString() ?? "").StartsWith("SA1300:", StringComparison.Ordinal));
            var restoreText = await CompletedRestoreLogAsync(ide);
            Assert.Contains("Background restore started:", restoreText);
            Assert.Contains("Restore completed:", restoreText);
        }
        finally { ide.Dispose(); await TestFolder.TryDeleteAsync(work); }
    }

    /// <summary>The diagnostics can come before the restore has said that it is done, when an earlier restore left the packages in place.</summary>
    static async Task<string> CompletedRestoreLogAsync(IsolatedIde ide)
    {
        string text = "";
        for (var attempt = 0; attempt < 120; attempt++)
        {
            text = (await ide.InvokeAsync("od.output-text", "Restore")).GetProperty("text").GetString() ?? "";
            if (text.Contains("Restore completed:"))
                break;
            await Task.Delay(500);
        }
        return text;
    }

    [Fact]
    public async Task TrustedWorkspace_RestoreProjectMenu_QueuesAndLogsAProjectRestore()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            var restore = await ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "RestoreProject", "App");
            Assert.True(restore.GetProperty("started").GetBoolean(), restore.ToString());
            // A second request immediately supersedes the first (and the automatic open-time
            // restore). The coordinator must cancel the child process before it lets this request
            // touch the same assets file.
            restore = await ide.InvokeAsync("od.project-browser.invoke-context-menu", "Project", "RestoreProject", "App");
            Assert.True(restore.GetProperty("started").GetBoolean(), restore.ToString());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Length > 0, seconds: 150);
            Assert.Contains("SA1300", StyleCopIds(ids));
            Assert.True(File.Exists(Path.Combine(work, "project", "obj", "project.assets.json")), raw);
            var restoreText = await CompletedRestoreLogAsync(ide);
            // The request must name the project the menu was opened on, not the solution.
            Assert.Contains("Requested restore started: " + Path.Combine(Path.GetDirectoryName(solution)!, "App.csproj"), restoreText);
            Assert.Contains("Restore completed:", restoreText);
        }
        finally { ide.Dispose(); await TestFolder.TryDeleteAsync(work); }
    }

    [Fact]
    public async Task StyleCopFixes_ShippedBesideTheAnalyzers_AreOfferedAndApplied()
    {
        // StyleCop.Analyzers keeps its code fixes in StyleCop.Analyzers.CodeFixes.dll next to the analyzers. They are not part of
        // Roslyn's own assemblies, so the language service has to read them from the project's analyzer references.
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        // A second single-line method: two diagnostics of one rule (SA1502) at different places, each of which must keep its own fix.
        await File.WriteAllTextAsync(file, ClassWithViolations.Replace(
            "        public void M() { Console.WriteLine(1); }\n",
            "        public void M() { Console.WriteLine(1); }\n\n        public void N() { Console.WriteLine(2); }\n"));
        using var ide = await StartTrustedIdeAsync(Path.Combine(work, "config"), solution);
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            var (ids, raw) = await DiagnosticsAsync(ide, file, i => StyleCopIds(i).Length > 0, seconds: 150);
            Assert.Contains("SA1502", StyleCopIds(ids));

            // The whole file: every diagnostic intersects it, so every fixer that matches one registers its fixes.
            JsonElement actions = default;
            string[] titles = Array.Empty<string>();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            do
            {
                actions = await ide.InvokeAsync("od.code-actions", file, 1, 1, 13, 1);
                titles = actions.TryGetProperty("actions", out var list)
                    ? list.EnumerateArray().Select(a => a.GetProperty("title").GetString() ?? "").ToArray()
                    : Array.Empty<string>();
                if (titles.Count(t => t == "Expand element") >= 2 || DateTime.UtcNow >= deadline)
                    break;
                await Task.Delay(1000);
            } while (true);
            Assert.Equal(2, titles.Count(t => t == "Expand element")); // SA1502 at M and at N: one fix each
            Assert.Contains("Reorder using statements", titles); // SA1200
            Assert.Contains("Add file header", titles);       // SA1633

            var expandIds = actions.GetProperty("actions").EnumerateArray()
                .Where(a => a.GetProperty("title").GetString() == "Expand element").Select(a => a.GetProperty("id").GetString()!).ToArray();
            Assert.Equal(2, expandIds.Distinct().Count());
            foreach (var expandId in expandIds)
            {
                var applied = await ide.InvokeAsync("od.apply-code-action", file, expandId);
                Assert.True(applied.GetProperty("count").GetInt32() > 0, applied.ToString());
            }
        }
        finally { ide.Dispose(); await TestFolder.TryDeleteAsync(work); }
    }
}
