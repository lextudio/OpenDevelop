using System.Diagnostics;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Batched reference resolution (ReferenceResolutionBatch, used by MinimalMSBuildEngine's
/// IBatchAssemblyReferenceResolver; doc/technotes/fast-mode.md): one MSBuild process resolves the
/// references of many projects, so its output must come back attributed to the right project, and
/// projects must be batched by the global.json that governs their SDK resolution.
/// </summary>
public class ReferenceResolutionBatchTests
{
    // Shaped like real `-getItem:ODReferencePath` output: each item is labelled with the project it
    // was resolved for (ODProject); a ProjectReference output also carries MSBuildSourceProjectFile,
    // which names the REFERENCED project - grouping by that would hand App's reference to Lib.
    const string LabelledOutput = """
        Restore complete.
        {
          "Items": {
            "ODReferencePath": [
              { "Identity": "/packs/ref/System.Runtime.dll", "ODProject": "/src/Lib/Lib.csproj" },
              { "Identity": "/nuget/newtonsoft.json/13.0.3/lib/net6.0/Newtonsoft.Json.dll", "ODProject": "/src/Lib/Lib.csproj", "NuGetPackageId": "Newtonsoft.Json" },
              { "Identity": "/packs/ref/System.Runtime.dll", "ODProject": "/src/App/App.csproj" },
              { "Identity": "/nuget/humanizer.core/2.14.1/lib/net6.0/Humanizer.dll", "ODProject": "/src/App/App.csproj", "NuGetPackageId": "Humanizer.Core" },
              { "Identity": "/src/Lib/bin/Debug/net10.0/Lib.dll", "ODProject": "/src/App/App.csproj", "MSBuildSourceProjectFile": "/src/Lib/Lib.csproj", "ReferenceSourceTarget": "ProjectReference" }
            ]
          }
        }
        """;

    [Fact]
    public void ParseLabelledReferencePaths_GroupsByTheProjectTheyWereResolvedFor()
    {
        var grouped = ReferenceResolutionBatch.ParseLabelledReferencePaths(LabelledOutput);

        Assert.NotNull(grouped);
        Assert.Equal(new[] { "/packs/ref/System.Runtime.dll", "/nuget/newtonsoft.json/13.0.3/lib/net6.0/Newtonsoft.Json.dll" },
            grouped["/src/Lib/Lib.csproj"]);
        Assert.Equal(new[] { "/packs/ref/System.Runtime.dll", "/nuget/humanizer.core/2.14.1/lib/net6.0/Humanizer.dll", "/src/Lib/bin/Debug/net10.0/Lib.dll" },
            grouped["/src/App/App.csproj"]);
    }

    [Fact]
    public void ParseLabelledReferencePaths_WithoutTheItemList_ReturnsNull()
    {
        Assert.Null(ReferenceResolutionBatch.ParseLabelledReferencePaths("MSBuild version 17\nerror MSB1009: Project file does not exist."));
        Assert.Null(ReferenceResolutionBatch.ParseLabelledReferencePaths("""{ "Items": { "ReferencePath": [] } }"""));
    }

    [Fact]
    public void CreateResolveReferencesTraversal_LabelsEveryProjectsOutput()
    {
        var xml = ReferenceResolutionBatch.CreateResolveReferencesTraversal(new[] { ("/src/Lib/Lib.csproj", (string?)null), ("/src/Multi/Multi.csproj", "net9.0") });

        Assert.Contains("<ODProject Include=\"/src/Lib/Lib.csproj\" Properties=\"BuildingInsideVisualStudio=true;DisablePackageAssetsCache=true\" />", xml);
        Assert.Contains("Properties=\"BuildingInsideVisualStudio=true;DisablePackageAssetsCache=true;TargetFramework=net9.0\"", xml);
        Assert.Contains("<ODReferencePath Include=\"@(_R0)\" ODProject=\"/src/Lib/Lib.csproj\" />", xml);
        Assert.Contains("<ODReferencePath Include=\"@(_R1)\" ODProject=\"/src/Multi/Multi.csproj\" />", xml);
        Assert.Contains("Targets=\"R0;R1\"", xml);
    }

    [Fact]
    public void GroupByGlobalJson_SplitsProjectsByTheNearestGlobalJson()
    {
        using var tree = new TempTree();
        var root = tree.Dir("repo");
        File.WriteAllText(Path.Combine(root, "global.json"), "{}");
        var nested = tree.Dir("repo/nested");
        File.WriteAllText(Path.Combine(nested, "global.json"), "{}");
        var a = tree.File("repo/A/A.csproj");
        var b = tree.File("repo/B/B.csproj");
        var c = tree.File("repo/nested/C/C.csproj");
        var outside = tree.File("outside/D/D.csproj"); // no global.json between it and the temp root

        var groups = ReferenceResolutionBatch.GroupByGlobalJson(new[] { a, b, c, outside }, file => file)
            .ToDictionary(group => group.Key ?? "<none>", group => group.Value.ToArray());

        Assert.Equal(new[] { a, b }, groups[root]);
        Assert.Equal(new[] { c }, groups[nested]);
        Assert.Equal(new[] { outside }, groups[ReferenceResolutionBatch.GlobalJsonDirectory(outside) ?? "<none>"]);
        Assert.Equal(3, groups.Count);
    }

    [Fact]
    public void ScratchDirectory_IsTheSolutionsOwnOdFolderWheneverTheSolutionSeesTheBatchsGlobalJson()
    {
        using var tree = new TempTree();
        var root = tree.Dir("repo");
        File.WriteAllText(Path.Combine(root, "global.json"), "{}");
        var nested = tree.Dir("repo/samples/App/nested");
        File.WriteAllText(Path.Combine(nested, "global.json"), "{}");
        // A solution two levels below the global.json: its traversal goes next to the solution,
        // not to the repository root, so the solution's caches and scratch share one .od folder.
        var solution = tree.File("repo/samples/App/App.slnx");
        var solutionOd = Path.Combine(Path.GetDirectoryName(solution)!, ".od");
        Assert.Equal(solutionOd, ReferenceResolutionBatch.ScratchDirectory(solution, root));
        // A solution sitting beside its global.json is the same case.
        var atRoot = tree.File("repo/Repo.slnx");
        Assert.Equal(Path.Combine(root, ".od"), ReferenceResolutionBatch.ScratchDirectory(atRoot, root));
        // A batch whose own global.json the solution cannot see keeps the traversal under it: from
        // the solution's .od the SDK resolver would find the other global.json.
        Assert.Equal(Path.Combine(nested, ".od"), ReferenceResolutionBatch.ScratchDirectory(solution, nested));
        Assert.Equal(Path.Combine(root, ".od"), ReferenceResolutionBatch.ScratchDirectory(null, root));
        Assert.Equal(Path.GetTempPath(), ReferenceResolutionBatch.ScratchDirectory(solution, null));
    }

    [Fact]
    public void ResolveInGlobalJsonBatches_AFailedBatchLeavesOnlyItsOwnProjectsUnresolved()
    {
        using var tree = new TempTree();
        File.WriteAllText(Path.Combine(tree.Dir("good"), "global.json"), "{}");
        File.WriteAllText(Path.Combine(tree.Dir("bad"), "global.json"), "{}");
        File.WriteAllText(Path.Combine(tree.Dir("throws"), "global.json"), "{}");
        var good = tree.File("good/G/G.csproj");
        var bad = tree.File("bad/B/B.csproj");
        var throws = tree.File("throws/T/T.csproj");

        var resolved = ReferenceResolutionBatch.ResolveInGlobalJsonBatches(new[] { good, bad, throws }, file => file, (directory, batch) => {
            if (directory.EndsWith("bad", StringComparison.Ordinal))
                return null; // the whole batch failed
            if (directory.EndsWith("throws", StringComparison.Ordinal))
                throw new InvalidOperationException("batch process could not start");
            return batch.ToDictionary(project => project, project => (IReadOnlyList<string>)new[] { project + ".dll" });
        });

        // Missing projects are what the caller resolves one by one.
        Assert.Equal(new[] { good }, resolved.Keys);
        Assert.Equal(new[] { good + ".dll" }, resolved[good]);
    }

    [Fact]
    public void ResolveInGlobalJsonBatches_ResolvesAGroupInSequentialChunksAndAFailedChunkOnlyLosesItsOwnProjects()
    {
        using var tree = new TempTree();
        File.WriteAllText(Path.Combine(tree.Dir("repo"), "global.json"), "{}");
        int chunkSize = ReferenceResolutionBatch.ChunkSize;
        var projects = Enumerable.Range(0, 2 * chunkSize + 1).Select(i => tree.File($"repo/P{i}/P{i}.csproj")).ToArray();
        var chunks = new List<string[]>();
        int running = 0, maxRunning = 0;

        var resolved = ReferenceResolutionBatch.ResolveInGlobalJsonBatches(projects, file => file, (directory, batch) => {
            maxRunning = Math.Max(maxRunning, Interlocked.Increment(ref running));
            try {
                lock (chunks)
                    chunks.Add(batch.ToArray());
                if (chunks.Count == 2)
                    return null; // the second chunk's process failed
                return batch.ToDictionary(project => project, project => (IReadOnlyList<string>)new[] { project + ".dll" });
            } finally {
                Interlocked.Decrement(ref running);
            }
        });

        // One process per chunk, one after another (a chunk's process exits before the next starts).
        Assert.Equal(new[] { chunkSize, chunkSize, 1 }, chunks.Select(chunk => chunk.Length));
        Assert.Equal(projects, chunks.SelectMany(chunk => chunk));
        Assert.Equal(1, maxRunning);
        // The failed chunk's projects are missing - the caller resolves those one by one.
        Assert.Equal(projects.Take(chunkSize).Concat(projects.Skip(2 * chunkSize)), resolved.Keys.OrderBy(p => Array.IndexOf(projects, p)));
    }

    [Fact]
    public void RealMSBuild_ResolvesEachProjectsOwnPackagesAndProjectReferences()
    {
        // Packages from the global package cache, so the restore does not need the network.
        using var tree = new TempTree();
        var lib = tree.File("Lib/Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.3" /></ItemGroup>
            </Project>
            """);
        var app = tree.File("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Humanizer.Core" Version="2.14.1" />
                <ProjectReference Include="../Lib/Lib.csproj" />
              </ItemGroup>
            </Project>
            """);
        Restore(tree.Root, app);
        var traversal = tree.File("resolve.proj", ReferenceResolutionBatch.CreateResolveReferencesTraversal(new[] { (lib, (string?)null), (app, (string?)null) }));

        var run = Dotnet(tree.Root, "msbuild", traversal, "-nologo", "-t:Resolve", "-getItem:ODReferencePath");
        var grouped = ReferenceResolutionBatch.ParseLabelledReferencePaths(run.Output);

        Assert.True(grouped != null, run.Output);
        var libReferences = grouped![lib].Select(Path.GetFileName).ToArray();
        var appReferences = grouped[app].Select(Path.GetFileName).ToArray();
        Assert.Contains("Newtonsoft.Json.dll", libReferences);
        Assert.DoesNotContain("Humanizer.dll", libReferences);
        Assert.Contains("Humanizer.dll", appReferences);
        Assert.Contains("Lib.dll", appReferences); // the project reference's output, attributed to App
        // Written beside a build's own restore, this cache made the build use the packages of the restore before it.
        Assert.Empty(Directory.EnumerateFiles(tree.Root, "*.assets.cache", SearchOption.AllDirectories));
    }

    [Fact]
    public void CreateResolveReferencesTraversal_WithAnalyzers_InjectsTheCollectorAndKeepsTheProjectsOwnHook()
    {
        var xml = ReferenceResolutionBatch.CreateResolveReferencesTraversal(
            new[] { ("/src/Lib/Lib.csproj", (string?)null, (string?)"/custom/After.targets") }, "/scratch/od.analyzers.targets");

        Assert.Contains("CustomAfterMicrosoftCommonTargets=/scratch/od.analyzers.targets", xml);
        Assert.Contains("ODOriginalCustomAfterMicrosoftCommonTargets=/custom/After.targets", xml);
        Assert.Contains("Targets=\"ODResolveAnalyzers\"", xml);
        Assert.Contains("<ODAnalyzerPath Include=\"@(_A0)\" ODProject=\"/src/Lib/Lib.csproj\" />", xml);
        Assert.Contains("ODOriginalCustomAfterMicrosoftCommonTargets", ReferenceResolutionBatch.AnalyzersTargetsContent);
    }

    [Fact]
    public void ResolvedAnalyzerPaths_DropsOnlyTheSdksCodeQualityAnalyzers()
    {
        var kept = ResolvedAnalyzerPaths.Filter(new[] {
            "/usr/local/share/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll",
            // As MSBuild actually reports them.
            "/usr/local/share/dotnet/sdk/11.0.100/Sdks/Microsoft.NET.Sdk/targets/../analyzers/Microsoft.CodeAnalysis.NetAnalyzers.dll",
            @"C:\Program Files\dotnet\sdk\11.0.100\Sdks\Microsoft.NET.Sdk\analyzers\Microsoft.CodeAnalysis.CSharp.NetAnalyzers.dll",
            "/usr/local/share/dotnet/packs/Microsoft.NETCore.App.Ref/10.0.0/analyzers/dotnet/cs/System.Text.RegularExpressions.Generator.dll",
            "/nuget/librewpf.xaml.sourcegenerator/0.1.0/analyzers/dotnet/cs/LibreWPF.Xaml.SourceGenerator.dll",
            "/nuget/librewpf.xaml.sourcegenerator/0.1.0/analyzers/dotnet/cs/LibreWPF.Xaml.SourceGenerator.dll",
        }).ToArray();

        Assert.Equal(new[] {
            "/usr/local/share/dotnet/packs/Microsoft.NETCore.App.Ref/10.0.0/analyzers/dotnet/cs/System.Text.RegularExpressions.Generator.dll",
            "/nuget/librewpf.xaml.sourcegenerator/0.1.0/analyzers/dotnet/cs/LibreWPF.Xaml.SourceGenerator.dll",
        }, kept);
    }

    [Fact]
    public void ResolvedAnalyzerPaths_KeepsEachTargetFrameworkSliceApart()
    {
        // A multi-targeted project resolves each TFM on its own; one slice must never see another's list.
        var project = "/src/Multi/" + Guid.NewGuid().ToString("N") + ".csproj";
        ResolvedAnalyzerPaths.Record(project, "net8.0", new[] { "/packs/8/Gen.dll" });
        ResolvedAnalyzerPaths.Record(project, "net10.0", new[] { "/packs/10/Gen.dll" });
        ResolvedAnalyzerPaths.Record(project, new[] { "/packs/default/Gen.dll" });

        Assert.Equal(new[] { "/packs/8/Gen.dll" }, ResolvedAnalyzerPaths.TryGet(project, "net8.0"));
        Assert.Equal(new[] { "/packs/10/Gen.dll" }, ResolvedAnalyzerPaths.TryGet(project, "net10.0"));
        Assert.Equal(new[] { "/packs/default/Gen.dll" }, ResolvedAnalyzerPaths.TryGet(project));
        Assert.Null(ResolvedAnalyzerPaths.TryGet(project, "net9.0"));
    }

    [Fact]
    public void RealMSBuild_CollectsEachProjectsSourceGenerators()
    {
        // The targeting pack's own generators (Regex, LibraryImport) need no package download.
        using var tree = new TempTree();
        var lib = tree.File("Lib/Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        Restore(tree.Root, lib);
        var analyzersTargets = tree.File("od.analyzers.targets", ReferenceResolutionBatch.AnalyzersTargetsContent);
        var traversal = tree.File("resolve.proj", ReferenceResolutionBatch.CreateResolveReferencesTraversal(
            new[] { (lib, (string?)null, (string?)null) }, analyzersTargets));

        var run = Dotnet(tree.Root, "msbuild", traversal, "-nologo", "-t:Resolve", "-getItem:ODReferencePath", "-getItem:ODAnalyzerPath");
        var references = ReferenceResolutionBatch.ParseLabelledReferencePaths(run.Output);
        var analyzers = ReferenceResolutionBatch.ParseLabelledItems(run.Output, "ODAnalyzerPath");

        Assert.True(references != null && analyzers != null, run.Output);
        Assert.Contains("System.Runtime.dll", references![lib].Select(Path.GetFileName));
        Assert.Contains("System.Text.RegularExpressions.Generator.dll", analyzers![lib].Select(Path.GetFileName));
    }

    [Fact]
    public void GlobalUsingDirectives_FollowTheSdksGeneratedFile()
    {
        var directives = ICSharpCode.SharpDevelop.LanguageServices.LanguageServiceProjectSnapshotFactory.GlobalUsingDirectives(new[] {
            ("System", (string?)null, (string?)null),
            ("System.Math", (string?)null, (string?)"true"),
            ("System.Text.StringBuilder", (string?)"Builder", (string?)null),
            ("System", (string?)null, (string?)null),
            ("", (string?)null, (string?)null),
        });

        Assert.Equal(new[] { "global::System", "static global::System.Math", "Builder = global::System.Text.StringBuilder" }, directives);
    }

    static void Restore(string directory, string project)
    {
        var run = Dotnet(directory, "restore", project);
        Assert.True(run.ExitCode == 0, "dotnet restore ended with " + run.ExitCode + ":" + Environment.NewLine + run.Output);
    }

    static (int ExitCode, string Output) Dotnet(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit(300_000);
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    sealed class TempTree : IDisposable
    {
        public string Root { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "RefBatch-" + Guid.NewGuid().ToString("N"))).FullName;

        public string Dir(string relative) => Directory.CreateDirectory(Path.Combine(Root, relative)).FullName;

        public string File(string relative, string content = "<Project />")
        {
            var path = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
