using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection("97 SDK analyzers (isolated IDE)")]
public sealed class SdkAnalyzerIntegrationTests
{
    const string Source = "using System;\npublic class C { private int unused; public void M() { try { throw new Exception(); } catch (Exception e) { throw e; } } }\n";

    [Fact]
    public async Task VsThreading_RestoreDiagnosticAndLightBulbFix()
    {
        const string source = "using System.Threading.Tasks;\npublic class C { public Task Work() => Task.CompletedTask; }\n";
        string work = Path.Combine(Path.GetTempPath(), "od-threading-analyzer-" + Guid.NewGuid().ToString("N"));
        string project = Directory.CreateDirectory(Path.Combine(work, "project")).FullName;
        string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
        string file = Path.Combine(project, "Class1.cs");
        string solution = Path.Combine(project, "App.slnx");
        await File.WriteAllTextAsync(file, source);
        await File.WriteAllTextAsync(Path.Combine(project, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.VisualStudio.Threading.Analyzers\" Version=\"18.7.131\" PrivateAssets=\"all\" /></ItemGroup></Project>");
        await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"App.csproj\" /></Solution>");
        await File.WriteAllTextAsync(Path.Combine(config, "workspace-trust.json"), JsonSerializer.Serialize(new {
            version = 1, trusted = new[] { new { path = project, trustedAt = DateTime.UtcNow, source = "integration test" } }
        }));
        using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
        try
        {
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
            JsonElement report;
            var deadline = DateTime.UtcNow.AddSeconds(150);
            do {
                report = await ide.InvokeAsync("od.diagnostics", file);
                if (report.TryGetProperty("diagnostics", out var list) && list.EnumerateArray().Any(d => d.GetProperty("id").GetString() == "VSTHRD200")) break;
                await Task.Delay(1000);
            } while (DateTime.UtcNow < deadline);
            Assert.Contains(report.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("id").GetString() == "VSTHRD200");
            Assert.True(File.Exists(Path.Combine(project, "obj", "project.assets.json")));
            var bulb = await ide.InvokeAsync("od.editor.bulb-actions", file, source.IndexOf("Work", StringComparison.Ordinal));
            Assert.True(bulb.GetProperty("success").GetBoolean(), bulb.ToString());
            var titles = bulb.GetProperty("actions").EnumerateArray().Select(a => a.GetProperty("title").GetString() ?? "").ToArray();
            Console.WriteLine("VSTHRD200 light bulb: " + bulb);
            Assert.Contains("Rename to WorkAsync", titles);
            string title = "Rename to WorkAsync";
            var applied = await ide.InvokeAsync("od.editor.bulb-actions", file, source.IndexOf("Work", StringComparison.Ordinal), title);
            Assert.True(applied.GetProperty("applied").GetBoolean(), applied.ToString());
            var after = await ide.InvokeAsync("od.file.query-vs-text-buffer", file);
            Assert.Contains("WorkAsync", after.GetProperty("text").GetString());
        }
        finally { ide.Dispose(); try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public async Task SdkAnalyzers_OptionControlsLiveDiagnostics_AndMeasuresLatency()
    {
        string work = Path.Combine(Path.GetTempPath(), "od-sdk-analyzers-" + Guid.NewGuid().ToString("N"));
        string project = Directory.CreateDirectory(Path.Combine(work, "project")).FullName;
        string file = Path.Combine(project, "Class1.cs");
        string solution = Path.Combine(project, "App.slnx");
        await File.WriteAllTextAsync(file, Source);
        await File.WriteAllTextAsync(Path.Combine(project, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AnalysisLevel>latest</AnalysisLevel></PropertyGroup></Project>");
        await File.WriteAllTextAsync(Path.Combine(project, ".editorconfig"), "root = true\n[*.cs]\ndotnet_diagnostic.CA2200.severity = warning\n");
        await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"App.csproj\" /></Solution>");
        try
        {
            foreach (bool enabled in new[] { false, true })
            {
                string config = Directory.CreateDirectory(Path.Combine(work, enabled ? "on" : "off")).FullName;
                await File.WriteAllTextAsync(Path.Combine(config, "workspace-trust.json"), JsonSerializer.Serialize(new {
                    version = 1, trusted = new[] { new { path = project, trustedAt = DateTime.UtcNow, source = "integration test" } }
                }));
                await File.WriteAllTextAsync(Path.Combine(config, "OpenDevelopProperties.xml"),
                    $"<Properties><Property key=\"LanguageServices.IncludeSdkCodeQualityAnalyzers\">{enabled}</Property></Properties>");
                using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
                var option = await ide.InvokeAsync("od.sdk-analyzer-option", enabled ? "false" : "true");
                Assert.True(option.GetProperty("success").GetBoolean(), option.ToString());
                Assert.Equal(enabled, option.GetProperty("loaded").GetBoolean());
                Assert.Equal(!enabled, option.GetProperty("value").GetBoolean());
                option = await ide.InvokeAsync("od.sdk-analyzer-option", enabled ? "true" : "false");
                Assert.True(option.GetProperty("success").GetBoolean(), option.ToString());
                Assert.Equal(enabled, option.GetProperty("value").GetBoolean());
                Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
                Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());
                var deadline = DateTime.UtcNow.AddSeconds(120);
                JsonElement report;
                var watch = Stopwatch.StartNew();
                do {
                    report = await ide.InvokeAsync("od.diagnostics", file);
                    if (report.TryGetProperty("diagnostics", out var list) && list.EnumerateArray().Any(d => d.GetProperty("id").GetString() == (enabled ? "CA2200" : "CS0169"))) break;
                    await Task.Delay(1000);
                } while (DateTime.UtcNow < deadline);
                bool found = report.TryGetProperty("diagnostics", out var diagnostics) && diagnostics.EnumerateArray().Any(d => d.GetProperty("id").GetString() == "CA2200");
                Assert.Contains(report.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("id").GetString() == "CS0169");
                Assert.Equal(enabled, found);
                if (enabled)
                    Assert.Single(diagnostics.EnumerateArray().Where(d => d.GetProperty("id").GetString() == "CA2200"));
                Console.WriteLine($"SDK analyzers enabled={enabled}: first diagnostic probe {watch.ElapsedMilliseconds} ms; {report}");
                watch.Restart();
                for (int i = 0; i < 5; i++) await ide.InvokeAsync("od.diagnostics", file);
                Console.WriteLine($"SDK analyzers enabled={enabled}: five warm diagnostic requests {watch.ElapsedMilliseconds} ms");
            }
        }
        finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
