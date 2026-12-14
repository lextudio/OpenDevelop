using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// A shared project (.shproj, as Visual Studio writes it, with CodeSharing imports that exist only with Visual Studio)
/// loads beside an SDK project that imports its .projitems, and that project builds with the shared code; the build
/// log's "Using .NET SDK" line names the SDK MSBuild really ran, and the IDE reports that SDK as the one in use. Its own IDE on a trusted temporary
/// solution. Checked by hand for 6.0 RC3.
/// </summary>
[Collection("98 Shared project build (isolated IDE)")]
public sealed class SharedProjectBuildIntegrationTests
{
    [Fact]
    public async Task SharedProject_LoadsAndImporterBuilds_WithTheLoggedSdk()
    {
        using var work = new IsolatedWorkspace("od-shared-project");
        string solutionFolder = Path.Combine(work.Root, "solution");
        work.Write("solution/Shared/Shared.shproj", """
            <?xml version="1.0" encoding="utf-8"?>
            <Project ToolsVersion="14.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup Label="Globals">
                <ProjectGuid>{5A0E4C1D-7B11-4B6E-9C2D-2E6F0B1A3C55}</ProjectGuid>
                <MinimumVisualStudioVersion>14.0</MinimumVisualStudioVersion>
              </PropertyGroup>
              <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" Condition="Exists('$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props')" />
              <Import Project="$(MSBuildExtensionsPath32)\Microsoft\VisualStudio\v$(VisualStudioVersion)\CodeSharing\Microsoft.CodeSharing.Common.Default.props" />
              <Import Project="$(MSBuildExtensionsPath32)\Microsoft\VisualStudio\v$(VisualStudioVersion)\CodeSharing\Microsoft.CodeSharing.Common.props" />
              <Import Project="Shared.projitems" Label="Shared" />
              <Import Project="$(MSBuildExtensionsPath32)\Microsoft\VisualStudio\v$(VisualStudioVersion)\CodeSharing\Microsoft.CodeSharing.CSharp.targets" />
            </Project>
            """);
        work.Write("solution/Shared/Shared.projitems", """
            <?xml version="1.0" encoding="utf-8"?>
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup>
                <MSBuildAllProjects Condition="'$(MSBuildVersion)' == '' Or '$(MSBuildVersion)' &lt; '16.0'">$(MSBuildAllProjects);$(MSBuildThisFileFullPath)</MSBuildAllProjects>
                <HasSharedItems>true</HasSharedItems>
                <SharedGUID>5a0e4c1d-7b11-4b6e-9c2d-2e6f0b1a3c55</SharedGUID>
              </PropertyGroup>
              <PropertyGroup Label="Configuration">
                <Import_RootNamespace>Shared</Import_RootNamespace>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="$(MSBuildThisFileDirectory)Greeter.cs" />
              </ItemGroup>
            </Project>
            """);
        work.Write("solution/Shared/Greeter.cs", "namespace Shared;\n\npublic static class Greeter\n{\n\tpublic static string Greet() => \"from the shared project\";\n}\n");
        work.Write("solution/App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <Import Project="..\Shared\Shared.projitems" Label="Shared" />
              <!-- What MSBuild really ran with: the SDK's version and its own folder under <root>/sdk/. -->
              <Target Name="RecordSdk" AfterTargets="Build">
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/sdk-used.txt" Lines="$(NETCoreSdkVersion)|$(MSBuildExtensionsPath)" Overwrite="true" />
              </Target>
            </Project>
            """);
        work.Write("solution/App/Program.cs", "System.Console.WriteLine(Shared.Greeter.Greet());\n");
        string solution = work.Write("solution/SharedApp.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Shared/Shared.shproj\" />\n</Solution>\n");
        work.Trust(solutionFolder);

        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        var tree = await IsolatedWorkspace.WaitAsync(() => ide.InvokeAsync("od.solution-tree"),
            t => t.GetProperty("projects").GetArrayLength() == 2, 120);
        var projects = tree.GetProperty("projects").EnumerateArray().ToArray();
        var shared = Assert.Single(projects, p => p.GetProperty("name").GetString() == "Shared");
        Assert.Equal("SharedProject", shared.GetProperty("type").GetString());
        Assert.Contains("Greeter.cs", shared.ToString());
        Assert.Single(projects, p => p.GetProperty("name").GetString() == "App");

        // Build > Build Solution: the shared project has no output, so this builds the importer.
        var build = await ide.InvokeAsync("od.build-solution");
        Assert.True(build.GetProperty("success").GetBoolean(), build.ToString());
        Assert.Equal("Success", build.GetProperty("result").GetString());
        string assembly = Path.Combine(solutionFolder, "App", "bin", "Debug", "net10.0", "App.dll");
        Assert.True(File.Exists(assembly), "The importing project produced no " + assembly);

        // The build log's "Using .NET SDK <version> at <root>" line names the SDK MSBuild really ran.
        string log = build.GetProperty("buildLog").GetString() ?? "";
        var line = System.Text.RegularExpressions.Regex.Match(log, @"Using \.NET SDK (\S+) at (.+?): ");
        Assert.True(line.Success, "The build log has no \"Using .NET SDK\" line: " + log);
        string[] used = File.ReadAllText(Path.Combine(solutionFolder, "App", "sdk-used.txt")).Trim().Split('|');
        Assert.Equal(used[0], line.Groups[1].Value);
        string usedRoot = Path.GetFullPath(Path.Combine(used[1], "..", ".."));
        Assert.Equal(Path.TrimEndingDirectorySeparator(usedRoot), Path.TrimEndingDirectorySeparator(Path.GetFullPath(line.Groups[2].Value)));

        // With no SDK selected in Options, everything else that runs dotnet (test runner, debugger, project
        // services, Keystone) uses the SDK the IDE reports as in use; it must be the one the build used, the SDK
        // fixed at startup, not the best of every SDK on the machine.
        var sdks = await ide.InvokeAsync("od.sdk.list");
        Assert.True(string.IsNullOrEmpty(sdks.GetProperty("selectedRootPath").GetString()), "This journey expects no Options selection: " + sdks);
        string effective = sdks.GetProperty("effective").GetProperty("RootPath").GetString()!;
        Assert.Equal(Path.TrimEndingDirectorySeparator(usedRoot), Path.TrimEndingDirectorySeparator(Path.GetFullPath(effective)));
    }
}
