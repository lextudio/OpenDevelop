using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// The Project Browser shows a project's container build files, which are known by name instead of extension, and still
/// leaves out files of unknown kinds. Its own IDE on a trusted temporary solution.
/// </summary>
[Collection("99 Container build files (isolated IDE)")]
public sealed class ContainerBuildFileIntegrationTests
{
    [Fact]
    public async Task SolutionTree_ShowsContainerBuildFiles()
    {
        string[] shown = ["Dockerfile", "Dockerfile.dev", "Containerfile", "api.dockerfile", "Program.cs"];
        string[] hidden = ["MyDockerfile", "Dockerfiles", "LICENSE"];

        using var work = new IsolatedWorkspace("od-container-files");
        work.Write("solution/App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        foreach (string name in shown.Concat(hidden))
            work.Write("solution/App/" + name, name == "Program.cs" ? "class Program { }\n" : "FROM scratch\n");
        string solution = work.Write("solution/App.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n</Solution>\n");
        work.Trust(Path.Combine(work.Root, "solution"));

        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        var tree = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution-tree"), t => Files(t).Contains("Program.cs"), 120);

        Assert.Equal(shown.Order(StringComparer.Ordinal), Files(tree).Order(StringComparer.Ordinal));
    }

    static string[] Files(JsonElement tree) => tree.GetProperty("projects").EnumerateArray()
        .SelectMany(project => project.GetProperty("files").EnumerateArray())
        .Select(file => Path.GetFileName(file.GetString()!)).ToArray();
}
