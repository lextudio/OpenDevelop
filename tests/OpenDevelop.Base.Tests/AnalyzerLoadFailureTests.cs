using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Microsoft.CodeAnalysis.CSharp;
using DocumentId = ICSharpCode.SharpDevelop.LanguageServices.DocumentId;
using DiagnosticSeverity = ICSharpCode.SharpDevelop.LanguageServices.DiagnosticSeverity;
using MetadataReference = Microsoft.CodeAnalysis.MetadataReference;
using OutputKind = Microsoft.CodeAnalysis.OutputKind;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// An analyzer assembly that cannot be loaded used to vanish silently: Roslyn skips it and the project just has no diagnostics or fixes from it.
/// The usual cause is a clash with another copy of the same assembly - for example a project referencing Roslynator.CodeFixes in another version
/// than the one OpenDevelop bundles - and the user needs to be told what to remove.
/// </summary>
public class AnalyzerLoadFailureTests
{
    const string Source = "class C\n{\n    void M(int x)\n    {\n    }\n}\n";

    static string BundledCodeFixes => Path.Combine(AppContext.BaseDirectory, "Roslynator", "CodeFixes", "Roslynator.CSharp.CodeFixes.dll");

    /// <summary>An assembly with the simple name of the bundled one and a different version: what a project referencing another version carries.</summary>
    static string EmitConflictingAssembly(string directory)
    {
        var compilation = CSharpCompilation.Create("Roslynator.CSharp.CodeFixes",
            new[] { CSharpSyntaxTree.ParseText("[assembly: System.Reflection.AssemblyVersion(\"1.0.0.0\")] public class Marker { }") },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "Roslynator.CSharp.CodeFixes.dll");
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }

    static LanguageServiceProjectSnapshot Snapshot(string directory, string analyzerAssembly, params string[] moreReferences)
        => new(Path.Combine(directory, "App.csproj"), "C#", new[] { Path.Combine(directory, "C.cs") },
            new[] { typeof(object).Assembly.Location }.Concat(moreReferences).ToArray(), Array.Empty<string>(), Array.Empty<string>(), null, null,
            analyzerAssemblyFileNames: new[] { analyzerAssembly });

    static async Task<(CSharpVBLanguageService Service, DocumentId Id)> OpenProjectAsync(string directory, string analyzerAssembly)
    {
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, "C.cs");
        await File.WriteAllTextAsync(file, Source);
        var service = new CSharpVBLanguageService();
        await service.LoadProjectAsync(Snapshot(directory, analyzerAssembly), TestContext.Current.CancellationToken);
        var id = new DocumentId(file);
        await service.UpsertDocumentAsync(id, Source, TestContext.Current.CancellationToken);
        return (service, id);
    }

    [Fact]
    public async Task ConflictingCopyOfABundledAssembly_IsReportedWithWhatToRemove()
    {
        Assert.True(File.Exists(BundledCodeFixes), "the test output must carry the bundled Roslynator code fixes");
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        var (service, id) = await OpenProjectAsync(directory, EmitConflictingAssembly(Path.Combine(directory, "user")));
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            // No code action is requested first: loading the project's analyzer references already loads the bundled copy ahead of them,
            // so the outcome does not depend on what ran first.
            var diagnostics = await service.GetDiagnosticsAsync(id, token);

            var failure = Assert.Single(diagnostics, d => d.Id == "OD0002");
            Assert.Equal(DiagnosticSeverity.Warning, failure.Severity);
            Assert.Contains("Roslynator.CSharp.CodeFixes.dll", failure.Message);
            Assert.Contains("remove this project's reference to that Roslynator package", failure.Message);
        }
    }

    [Fact]
    public async Task TwoVersionsOfAGenerator_WorkInTheProjectsThatBringThem()
    {
        // As with projects for .NET 10 and .NET 11 in one solution.
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        foreach (var version in new[] { 11, 10 })
        {
            var project = Path.Combine(directory, "net" + version);
            var (service, id) = await OpenProjectAsync(project, EmitGenerator(Path.Combine(project, "generator"), version));
            using (service)
            {
                var token = TestContext.Current.CancellationToken;
                await service.UpsertDocumentAsync(id, $"class C : MadeBy{version} {{ }}", token);
                Assert.Empty(await service.GetDiagnosticsAsync(id, token));
            }
        }
    }

    /// <summary>
    /// The generator of Windows Forms, which writes ApplicationConfiguration, is in analyzers/dotnet/cs and needs an assembly in
    /// analyzers/dotnet. Without it the generator failed without a word, and C# Hot Reload did not start for the default template.
    /// </summary>
    [Fact]
    public async Task GeneratorWithADependencyInAnotherFolder_Works()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        foreach (var version in new[] { 11, 10 })
        {
            var project = Path.Combine(directory, "net" + version);
            var analyzers = Path.Combine(project, "analyzers", "dotnet");
            var library = Emit(analyzers, "Dependency.Library", $$"""
                [assembly: System.Reflection.AssemblyVersion("{{version}}.0.0.0")]
                public static class Texts { public const int Version = {{version}}; public static string Source() => "class FromLibrary" + Version + " { }"; }
                """);
            var generator = Emit(Path.Combine(analyzers, "cs"), "Dependency.Generator", $$"""
                using Microsoft.CodeAnalysis;
                [assembly: System.Reflection.AssemblyVersion("{{version}}.0.0.0")]
                [Generator]
                public class Maker : ISourceGenerator
                {
                    public void Initialize(GeneratorInitializationContext context) { }
                    public void Execute(GeneratorExecutionContext context) => context.AddSource("Made.cs", Texts.Source());
                }
                """, library);
            Directory.CreateDirectory(project);
            var file = Path.Combine(project, "C.cs");
            await File.WriteAllTextAsync(file, $"class C : FromLibrary{version} {{ }}", TestContext.Current.CancellationToken);
            using var service = new CSharpVBLanguageService();
            await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(project, "App.csproj"), "C#", new[] { file },
                new[] { typeof(object).Assembly.Location }, Array.Empty<string>(), Array.Empty<string>(), null, null,
                analyzerAssemblyFileNames: new[] { library, generator }), TestContext.Current.CancellationToken);
            var compilation = await service.GetProjectCompilationAsync(Path.Combine(project, "App.csproj"), null, TestContext.Current.CancellationToken);
            Assert.NotNull(compilation!.GetTypeByMetadataName("FromLibrary" + version));
        }
    }

    [Fact]
    public async Task GeneratorThatThrows_IsLoggedOnceWithItsName()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        var generator = Emit(Path.Combine(directory, "generator"), "Throwing.Generator", """
            using Microsoft.CodeAnalysis;
            [Generator]
            public class ThrowingMaker : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) => throw new System.InvalidOperationException("no neighbour");
            }
            """);
        var log = new StringWriter();
        using var listener = new System.Diagnostics.TextWriterTraceListener(TextWriter.Synchronized(log));
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            var (service, id) = await OpenProjectAsync(directory, generator);
            using (service)
            {
                await service.GetDiagnosticsAsync(id, TestContext.Current.CancellationToken);
                await service.UpsertDocumentAsync(id, Source + "// more", TestContext.Current.CancellationToken);
                await service.GetDiagnosticsAsync(id, TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }
        listener.Flush();
        Assert.Single(log.ToString().Split('\n'), line => line.Contains("ThrowingMaker") && line.Contains("no neighbour"));
    }

    static string Emit(string directory, string name, string source, params string[] moreReferences)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Concat(moreReferences).Select(file => MetadataReference.CreateFromFile(file));
        var compilation = CSharpCompilation.Create(name, new[] { CSharpSyntaxTree.ParseText(source) }, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".dll");
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }

    static string EmitGenerator(string directory, int version)
    {
        var source = $$"""
            using Microsoft.CodeAnalysis;
            [assembly: System.Reflection.AssemblyVersion("{{version}}.0.0.0")]
            [Generator]
            public class Maker : ISourceGenerator
            {
                public void Initialize(GeneratorInitializationContext context) { }
                public void Execute(GeneratorExecutionContext context) => context.AddSource("Made.cs", "class MadeBy{{version}} { }");
            }
            """;
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(file => MetadataReference.CreateFromFile(file));
        var compilation = CSharpCompilation.Create("TwoVersions.Generator", new[] { CSharpSyntaxTree.ParseText(source) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "TwoVersions.Generator.dll");
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }

    [Fact]
    public async Task Failure_IsStillReportedAfterTheProjectIsLoadedAgain()
    {
        // A finished restore loads the project a second time, after the first load's diagnostics were read.
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        var analyzer = EmitConflictingAssembly(Path.Combine(directory, "user"));
        var (service, id) = await OpenProjectAsync(directory, analyzer);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            Assert.Single(await service.GetDiagnosticsAsync(id, token), d => d.Id == "OD0002");

            await service.LoadProjectAsync(Snapshot(directory, analyzer, typeof(Enumerable).Assembly.Location), token);

            Assert.Single(await service.GetDiagnosticsAsync(id, token), d => d.Id == "OD0002");
        }
    }

    [Fact]
    public async Task AssemblyWithFixersButNoAnalyzers_IsNotReportedAsAFailure()
    {
        // StyleCop.Analyzers.CodeFixes.dll and Roslynator's code fix assemblies hold fixers only; Roslyn reports "no analyzers" for them, which is normal.
        var directory = Path.Combine(Path.GetTempPath(), "AnalyzerLoadFailure-" + Guid.NewGuid().ToString("N"));
        var (service, id) = await OpenProjectAsync(directory, BundledCodeFixes);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            await service.GetCodeActionsAsync(id, new TextSpan(new TextPosition(2, 1), new TextPosition(2, 1)), token);

            var diagnostics = await service.GetDiagnosticsAsync(id, token);

            Assert.DoesNotContain(diagnostics, d => d.Id == "OD0002");
        }
    }
}
