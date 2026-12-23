using System.Security;
using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// Restore Packages in the Solution Explorer: it runs the .NET SDK chosen in Tools > Options, not the <c>dotnet</c> on PATH, and in
/// Restricted Mode it runs nothing, because a restore executes the MSBuild code of the projects. Each fact starts its own IDE.
/// </summary>
[Collection("90 SDK selected at startup (isolated IDE)")]
public sealed class RestorePackagesIntegrationTests
{
    const string RestoreSolution = "ICSharpCode.PackageManagement.RestoreSolutionPackagesCommand";
    const string RestoreProject = "ICSharpCode.PackageManagement.RestoreProjectPackagesCommand";

    [Fact]
    public async Task RestorePackages_RunsTheSdkChosenInOptions_NotTheOneOnPath()
    {
        using var work = new IsolatedWorkspace("restore-chosen-sdk");
        using var sdk = IsolatedSdkRoot.Create(10, work.Root);
        var (solution, record) = CreateSolution(work);
        work.Trust(Path.GetDirectoryName(solution)!);
        work.Write("config/OpenDevelopProperties.xml",
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Properties>
              <Property key="SharpDevelop.Sdk.SelectedRootPath">{SecurityElement.Escape(sdk.Path)}</Property>
              <Array key="SharpDevelop.Sdk.CustomRoots"><Element>{SecurityElement.Escape(sdk.Path)}</Element></Array>
            </Properties>
            """);
        var environment = new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" };
        string calls = Path.Combine(work.Root, "path-dotnet.log");
        if (!OperatingSystem.IsWindows())
        {
            // The first dotnet on PATH writes down what it is asked to do and passes it on.
            string shim = work.Write("path/dotnet",
                $"#!/bin/sh\necho \"$@\" >> '{calls}'\nexec '{OpenDevelopAppFixture.ResolveDotNetHost()}' \"$@\"\n");
            File.SetUnixFileMode(shim, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            environment["PATH"] = Path.GetDirectoryName(shim) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        }

        using var ide = await IsolatedIde.StartAsync(work.Config, environment);
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        File.Delete(record); // opening may have restored already

        await ClickAsync(ide, "Solution", RestoreSolution);

        string output = await WaitForOutputAsync(ide, text => File.Exists(record) && text.TrimEnd().EndsWith(" 0", StringComparison.Ordinal));
        Assert.Contains(sdk.Path, output);
        Assert.True(File.Exists(record), "Nothing was restored. Output: " + output);
        Assert.Equal(sdk.SdkVersion, (await File.ReadAllTextAsync(record, TestContext.Current.CancellationToken)).Trim());
        string onPath = File.Exists(calls) ? await File.ReadAllTextAsync(calls, TestContext.Current.CancellationToken) : "";
        Assert.DoesNotContain("restore", onPath);
    }

    [Fact]
    public async Task RestorePackages_InRestrictedMode_SaysWhyAndRunsNothing()
    {
        using var work = new IsolatedWorkspace("restore-restricted");
        var (solution, record) = CreateSolution(work);

        using var ide = await work.StartIdeAsync(); // nothing is trusted
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());

        foreach (var (kind, command) in new[] { ("Solution", RestoreSolution), ("Project", RestoreProject) })
        {
            await ClickAsync(ide, kind, command);
            string output = await WaitForOutputAsync(ide, text => text.Trim().Length > 0);
            Assert.Contains("trust", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("App.slnx", output); // the command line of a restore
        }
        await Task.Delay(5000, TestContext.Current.CancellationToken); // a restore that did start would have written by now
        Assert.False(File.Exists(record), "A project of a restricted workspace was restored.");
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(solution)!, "App", "obj", "project.assets.json")));
    }

    /// <summary>A solution whose project writes the version of the SDK that restores it to a file.</summary>
    static (string Solution, string Record) CreateSolution(IsolatedWorkspace work)
    {
        string record = Path.Combine(work.Root, "restored-by.txt");
        work.Write("solution/App/App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Target Name="RecordRestore" BeforeTargets="CollectPackageReferences" Condition="'$(DesignTimeBuild)' != 'true'">
                <WriteLinesToFile File="{SecurityElement.Escape(record)}" Lines="$(NETCoreSdkVersion)" Overwrite="true" />
              </Target>
            </Project>
            """);
        work.Write("solution/App/Class1.cs", "class Class1 { }\n");
        return (work.Write("solution/App.slnx", "<Solution><Project Path=\"App/App.csproj\" /></Solution>\n"), record);
    }

    static async Task ClickAsync(IsolatedIde ide, string kind, string command)
    {
        var click = await ide.InvokeAsync("od.project-browser.invoke-context-menu", kind, command);
        Assert.True(click.GetProperty("started").GetBoolean(), click.ToString());
    }

    static async Task<string> WaitForOutputAsync(IsolatedIde ide, Func<string, bool> done)
    {
        static string Text(JsonElement answer) => answer.GetProperty("text").GetString() ?? "";
        return Text(await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.output-text", "PackageManagement"), answer => done(Text(answer)), 90));
    }
}
