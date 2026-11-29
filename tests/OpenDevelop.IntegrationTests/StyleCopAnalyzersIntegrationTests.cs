using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// StyleCop.Analyzers (the Roslyn analyzers of DotNetAnalyzers/StyleCopAnalyzers) in a real IDE. OpenDevelop has no StyleCop
/// feature of its own: the project's package reference puts the analyzer assemblies into the Roslyn workspace, and what these
/// facts ask is whether the path works - restore, analyzer discovery, diagnostics for an open file, stylecop.json - and what the
/// workspace trust setting does to it (a restricted workspace has no language service at all). .editorconfig severities are NOT covered: the editor does not apply them yet
/// (doc/technotes/stylecop-analyzers.md, "Known gap"), so a test for them would only fail.
///
/// Each fact starts its own IDE and a throwaway project that needs the package from nuget.org (restored by the IDE's build).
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

    static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static string[] StyleCopIds(string[] ids) => ids.Where(x => x.StartsWith("SA", StringComparison.Ordinal)).Distinct().OrderBy(x => x).ToArray();

    [Fact]
    public async Task StyleCopAnalyzers_ReferencedByAProject_ReportDiagnosticsForAnOpenFile()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-stylecop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(work, "config"));
        var (solution, file) = await CreateProjectAsync(work);
        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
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
            // At their default severity, which an .editorconfig would have to change.
            var report = await ide.InvokeAsync("od.diagnostics", file);
            Assert.All(report.GetProperty("diagnostics").EnumerateArray().Where(d => d.GetProperty("id").GetString()!.StartsWith("SA")),
                d => Assert.Equal("Warning", d.GetProperty("severity").GetString()));
        }
        finally
        {
            ide.Dispose();
            TryDelete(work);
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
        using var ide = await IsolatedIde.StartAsync(Path.Combine(work, "config"));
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
            TryDelete(work);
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
            // Trust is off by default in the test IDE: restore, so the package assets are on disk, and see the diagnostics: the
            // analyzers' and the compiler's own (CS0169, the unused field).
            using (var trusted = await IsolatedIde.StartAsync(Path.Combine(work, "config")))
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
            Assert.True((await restricted.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            await Task.Delay(8000); // a late start of the language service would show by now
            var report = await restricted.InvokeAsync("od.diagnostics", file);
            Assert.Equal(0, report.GetProperty("count").GetInt32());
            Assert.Contains("no language service", report.GetProperty("error").GetString());
        }
        finally
        {
            TryDelete(work);
        }
    }
}
