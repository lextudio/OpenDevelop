using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// A classic .sln is normally migrated to .slnx before it loads, which hides the .sln writer. This
/// class starts its own IDE with workspace trust enabled and a fresh trust store, so the solution
/// opens as a Restricted workspace and stays a .sln: the state under test is that unloading a
/// project and saving keeps the project entry and its ProjectConfigurationPlatforms lines.
/// </summary>
[Collection("90 SDK selected at startup (isolated IDE)")]
public sealed class ClassicSolutionUnloadIntegrationTests
{
    /// <summary>The other side: a trusted classic solution is converted by "dotnet sln migrate" and opens as .slnx.</summary>
    [Fact]
    public async Task ATrustedClassicSolution_IsMigrated()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-sln-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string fixture = LocateFixtureSolution();
            string solution = Path.Combine(work, Path.GetFileName(fixture));
            File.Copy(fixture, solution);
            CopyDirectory(Path.Combine(Path.GetDirectoryName(fixture)!, "SampleApp"), Path.Combine(work, "SampleApp"));
            string configDir = Path.Combine(work, "config");
            Directory.CreateDirectory(configDir);
            using IsolatedIde ide = await IsolatedIde.StartAsync(configDir, new Dictionary<string, string?>());

            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.EndsWith(".slnx", (await ide.InvokeAsync("od.solution.status")).GetProperty("path").GetString());
            Assert.Contains("SampleApp.csproj", File.ReadAllText(Path.ChangeExtension(solution, ".slnx")));
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task UnloadingInAClassicSolution_KeepsItsProjectEntryAndConfigurations()
    {
        string work = Path.Combine(Path.GetTempPath(), "opendevelop-sln-unload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        IsolatedIde? ide = null;
        try
        {
            string fixture = LocateFixtureSolution();
            string solution = Path.Combine(work, Path.GetFileName(fixture));
            string project = Path.Combine(work, "SampleApp", "SampleApp.csproj");
            File.Copy(fixture, solution);
            // Copy only the project, not the tracked folder's .slnx (which would defeat the point).
            CopyDirectory(Path.Combine(Path.GetDirectoryName(fixture)!, "SampleApp"), Path.Combine(work, "SampleApp"));

            string configDir = Path.Combine(work, "config");
            Directory.CreateDirectory(configDir);
            // Enable workspace trust so the Restricted prompt applies; a fresh store has no trusted
            // roots, so MigrateToSlnxIfPossible is denied and the .sln opens as it is.
            ide = await IsolatedIde.StartAsync(configDir, new Dictionary<string, string?> {
                ["OD_WORKSPACE_TRUST"] = "1"
            });

            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            var status = await ide.InvokeAsync("od.solution.status");
            Assert.EndsWith(".sln", status.GetProperty("path").GetString());
            Assert.False(File.Exists(Path.ChangeExtension(solution, ".slnx")),
                "The solution was migrated to .slnx, so the classic writer is not what this test exercised.");

            string before = File.ReadAllText(solution);
            int configLinesBefore = CountOccurrences(before, "ActiveCfg");
            Assert.True(configLinesBefore > 0, "The fixture .sln has no ProjectConfigurationPlatforms lines.");

            Assert.True((await ide.InvokeAsync("od.project.load-state", project)).GetProperty("found").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.project.unload", project)).GetProperty("success").GetBoolean());
            Assert.True((await ide.InvokeAsync("od.solution.save")).GetProperty("success").GetBoolean());

            string after = File.ReadAllText(solution);
            Assert.Contains("SampleApp", after);
            Assert.Equal(configLinesBefore, CountOccurrences(after, "ActiveCfg"));
            Assert.Contains(".Debug|Any CPU.ActiveCfg", after);

            // The state is on disk, not just in this process: a restarted IDE still sees it.
            ide.Dispose();
            ide = await IsolatedIde.StartAsync(configDir, new Dictionary<string, string?> {
                ["OD_WORKSPACE_TRUST"] = "1"
            });
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            Assert.EndsWith(".sln", (await ide.InvokeAsync("od.solution.status")).GetProperty("path").GetString());
            Assert.Equal("UnloadedProject",
                (await ide.InvokeAsync("od.project.load-state", project)).GetProperty("type").GetString());

            // And reloading from the same solution entry restores the project.
            Assert.True((await ide.InvokeAsync("od.project.reload", project)).GetProperty("success").GetBoolean());
            Assert.Equal("CSharpProject",
                (await ide.InvokeAsync("od.project.load-state", project)).GetProperty("type").GetString());

            // Saving a filter for a classic solution uses VS's backslash form, relative to the files.
            string filter = Path.Combine(work, "Classic.slnf");
            Assert.True((await ide.InvokeAsync("od.solution.save-filter", filter)).GetProperty("success").GetBoolean());
            using (JsonDocument filterJson = JsonDocument.Parse(File.ReadAllText(filter)))
            {
                var filterSolution = filterJson.RootElement.GetProperty("solution");
                Assert.Equal(Path.GetFileName(solution), filterSolution.GetProperty("path").GetString());
                var filterProjects = filterSolution.GetProperty("projects").EnumerateArray().Select(p => p.GetString()).ToList();
                Assert.Contains("SampleApp\\SampleApp.csproj", filterProjects);
            }

            // Opening that filter over the classic solution loads only its project and still does not
            // migrate the .sln.
            Assert.True((await ide.InvokeAsync("od.open-solution", filter)).GetProperty("success").GetBoolean());
            var filterStatus = await ide.InvokeAsync("od.solution.status");
            Assert.Equal(filter, filterStatus.GetProperty("filter").GetString());
            Assert.EndsWith(".sln", filterStatus.GetProperty("path").GetString());
            Assert.False(File.Exists(Path.ChangeExtension(solution, ".slnx")));
            Assert.Equal("CSharpProject",
                (await ide.InvokeAsync("od.project.load-state", project)).GetProperty("type").GetString());
        }
        finally
        {
            ide?.Dispose();
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static int CountOccurrences(string text, string value)
    {
        int count = 0;
        for (int index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    static string LocateFixtureSolution()
    {
        var directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            string candidate = Path.Combine(directory, "tests", "fixtures", "SolutionExplorerFixture", "SolutionExplorerFixture.sln");
            if (File.Exists(candidate))
                return candidate;
            directory = Path.GetDirectoryName(directory);
        }
        throw new FileNotFoundException("Could not locate tests/fixtures/SolutionExplorerFixture/SolutionExplorerFixture.sln.");
    }

    static void CopyDirectory(string sourceDir, string destDir)
    {
        foreach (string directory in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (directory.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                || directory.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                continue;
            Directory.CreateDirectory(directory.Replace(sourceDir, destDir));
        }
        foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)
                || file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                continue;
            File.Copy(file, file.Replace(sourceDir, destDir), overwrite: true);
        }
    }
}
