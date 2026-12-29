using System.Collections.Immutable;
using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Compiler inputs a project snapshot carries beyond sources and references, as the real Roslyn host
/// process applies them: the SDK's global usings (written by a build target the language service never
/// runs) and AdditionalFiles read by source generators.
/// </summary>
public class RoslynHostSnapshotInputsTests
{
    /// <summary>
    /// An ImplicitUsings project compiles in the host only with its global usings, which the SDK
    /// writes from a build target the language service never runs; the snapshot carries them.
    /// </summary>
    [Fact]
    public async Task GlobalUsings_FromTheSnapshot_AreInTheProjectsCompilation()
    {
        var token = TestContext.Current.CancellationToken;
        using var transport = new RoslynHostProcessTransport(LocateHost(), TimeSpan.FromSeconds(60));
        var protocol = new RemoteRoslynLanguageProtocol(transport);
        var directory = Directory.CreateTempSubdirectory("RoslynGlobalUsings-");
        try
        {
            async Task<IReadOnlyList<string>> Diagnostics(string name, string[] globalUsings)
            {
                var path = Path.Combine(directory.FullName, name, "Program.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "class Program { static void Main() { Console.WriteLine(new Builder().Append(Max(1, 2))); } }", token);
                await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(
                    Path.Combine(directory.FullName, name, name + ".csproj"), "C#", new[] { path }, PlatformReferences(),
                    Array.Empty<string>(), Array.Empty<string>(), null, null) { GlobalUsings = globalUsings }, token);
                return await DiagnosticSampleAsync(protocol, path, token);
            }

            var without = await Diagnostics("Without", Array.Empty<string>());
            Assert.Contains(without, diagnostic => diagnostic.Contains("CS0103") || diagnostic.Contains("CS0246"));
            var with = await Diagnostics("With", new[] { "global::System", "static global::System.Math", "Builder = global::System.Text.StringBuilder" });
            Assert.DoesNotContain(with, diagnostic => diagnostic.Contains("CS0103") || diagnostic.Contains("CS0246"));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>
    /// A source generator in the snapshot's analyzers sees the snapshot's AdditionalFiles (the XAML source
    /// generator reads XAML this way): a generator built here emits one type per additional file, and the
    /// project only compiles when that type exists.
    /// </summary>
    [Fact]
    public async Task AdditionalFiles_FromTheSnapshot_ReachTheProjectsSourceGenerators()
    {
        var token = TestContext.Current.CancellationToken;
        using var transport = new RoslynHostProcessTransport(LocateHost(), TimeSpan.FromSeconds(60));
        var protocol = new RemoteRoslynLanguageProtocol(transport);
        var directory = Directory.CreateTempSubdirectory("RoslynAdditionalFiles-");
        try
        {
            var generator = BuildAdditionalFileGenerator(directory.FullName);
            var additional = Path.Combine(directory.FullName, "Greeting.txt");
            await File.WriteAllTextAsync(additional, "hello", token);

            async Task<IReadOnlyList<string>> Diagnostics(string name, string[] additionalFiles)
            {
                var path = Path.Combine(directory.FullName, name, "Program.cs");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "class Program { string Value = Generated_Greeting.Text; }", token);
                await protocol.RoslynProjectLoadAsync(new LanguageServiceProjectSnapshot(
                    Path.Combine(directory.FullName, name, name + ".csproj"), "C#", new[] { path }, PlatformReferences(),
                    Array.Empty<string>(), Array.Empty<string>(), null, null, null, new[] { generator }, additionalFiles), token);
                return await DiagnosticSampleAsync(protocol, path, token);
            }

            var without = await Diagnostics("Without", Array.Empty<string>());
            Assert.Contains(without, diagnostic => diagnostic.Contains("CS0103") && diagnostic.Contains("Generated_Greeting"));
            var with = await Diagnostics("With", new[] { additional });
            Assert.DoesNotContain(with, diagnostic => diagnostic.Contains("Generated_Greeting"));
        }
        finally {
            // The host process has the generator DLL loaded; Windows refuses to delete a loaded file.
            transport.Dispose();
            directory.Delete(true);
        }
    }

    /// <summary>
    /// The current SDK's Razor generator runs in the host with the options the build wrote, so a component is a known type;
    /// navigation names the .razor file, never the C# that exists only in memory. It also fails when the SDK's generator
    /// needs a newer Roslyn than the host has.
    /// </summary>
    [Fact]
    public async Task RazorFiles_AreCompiled_AndNavigationGoesToThem()
    {
        var token = TestContext.Current.CancellationToken;
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
        var generators = Directory.Exists(Path.Combine(root, "sdk")) ? Directory.GetDirectories(Path.Combine(root, "sdk"), Environment.Version.Major + ".*")
            .Select(sdk => Path.Combine(sdk, "Sdks", "Microsoft.NET.Sdk.Razor", "source-generators")).Where(Directory.Exists).Order().LastOrDefault() : null;
        var aspNetCore = Path.Combine(root, "shared", "Microsoft.AspNetCore.App", Path.GetFileName(Path.GetDirectoryName(typeof(object).Assembly.Location)!));
        Assert.SkipUnless(generators != null && Directory.Exists(aspNetCore), "No SDK with Razor beside the running .NET: " + root);
        using var transport = new RoslynHostProcessTransport(LocateHost(), TimeSpan.FromSeconds(60));
        var protocol = new RemoteRoslynLanguageProtocol(transport);
        var directory = Directory.CreateTempSubdirectory("RoslynRazor-");
        try
        {
            var source = Path.Combine(directory.FullName, "Info.cs");
            const string code = "namespace App; public static class Info { public static string Text() => \"x\"; public static System.Type Page => typeof(Home); }";
            await File.WriteAllTextAsync(source, code, token);
            var razor = Path.Combine(directory.FullName, "Home.razor");
            await File.WriteAllTextAsync(razor, "<h1>Home</h1>\n<p>@Info.Text()</p>\n", token);
            var config = Path.Combine(directory.FullName, "obj", "App.GeneratedMSBuildEditorConfig.editorconfig");
            var snapshot = new LanguageServiceProjectSnapshot(Path.Combine(directory.FullName, "App.csproj"), "C#", new[] { source },
                ManagedReferences.TrustedPlatform().Concat(Directory.GetFiles(aspNetCore, "Microsoft.AspNetCore.Components*.dll")).DistinctBy(Path.GetFileName).ToArray(),
                Array.Empty<string>(), Array.Empty<string>(), null, null, null, Directory.GetFiles(generators!, "*.dll"), new[] { razor }) {
                AnalyzerConfigFileNames = new[] { config }, CompilerFeatures = new Dictionary<string, string> { ["use-roslyn-tokenizer"] = "true" }
            };
            await protocol.RoslynProjectLoadAsync(snapshot, token);
            Assert.Contains(await DiagnosticSampleAsync(protocol, source, token), diagnostic => diagnostic.Contains("CS0246")); // not built yet

            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            await File.WriteAllTextAsync(config, $"is_global = true\nbuild_property.RazorLangVersion = 10.0\nbuild_property.RootNamespace = App\n\n[{razor.Replace('\\', '/')}]\n"
                + $"build_metadata.AdditionalFiles.TargetPath = {Convert.ToBase64String("Home.razor"u8)}\nbuild_metadata.AdditionalFiles.CssScope = \n", token);
            await protocol.RoslynProjectLoadAsync(snapshot, token);
            Assert.Empty((await DiagnosticSampleAsync(protocol, source, token)).Select(diagnostic => diagnostic[^Math.Min(diagnostic.Length, 150)..]));

            var component = (await protocol.TextDocumentDefinitionAsync(new TextDocumentIdentifier(source), code.IndexOf("Home", StringComparison.Ordinal), token)).Value;
            Assert.Equal([razor], component.Select(target => target.FileName));
            var uses = (await protocol.TextDocumentReferencesAsync(new TextDocumentIdentifier(source), code.IndexOf("Text()", StringComparison.Ordinal), token)).Value;
            var use = Assert.Single(uses!.References);
            Assert.Equal((razor, 2), (use.FileName, use.Position.Line));
        }
        finally {
            transport.Dispose();
            directory.Delete(true);
        }
    }

    // A new project, one after Clean, and a new .razor file: the components were unknown types until the next build.
    [Fact]
    public void RazorOptions_AreWritten_WhenTheyDoNotNameAllFiles()
    {
        var directory = Directory.CreateTempSubdirectory("RazorOptions-").FullName;
        try
        {
            string config = Path.Combine(directory, "App.GeneratedMSBuildEditorConfig.editorconfig"), home = Path.Combine(directory, "Home.razor"), more = Path.Combine(directory, "More [1].razor");
            LanguageServiceProjectSnapshot Snapshot(string[] references, params string[] files) => new(Path.Combine(directory, "App.csproj"), "C#", [], references, [], [], null, null, null, null, files) {
                AnalyzerConfigFileNames = [config]
            };
            int runs = 0;
            void Write(params string[] files)
            {
                runs++;
                File.WriteAllLines(config, files.Select(file => "[" + file.Replace('\\', '/').Replace("[", "\\[").Replace("]", "\\]") + "]"));
            }

            RazorCompilerOptions.Ensure(Snapshot([], home), () => Write(home));
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], "page.xaml"), () => Write(home));
            Assert.Equal(0, runs); // not restored; no Razor file
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home), () => Write(home));
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home), () => Write(home));
            Assert.Equal(1, runs);
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home, more), () => Write(home, more));
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home, more), () => Write(home, more));
            Assert.Equal(2, runs);
            File.Delete(config);
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home, more), () => runs++); // fails
            RazorCompilerOptions.Ensure(Snapshot(["a.dll"], home, more), () => runs++);
            Assert.Equal(3, runs);
        }
        finally {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CompilerFeatures_AreWhatTheBuildPasses()
    {
        var properties = new Dictionary<string, string> {
            ["Features"] = "use-roslyn-tokenizer=true;strict", ["InterceptorsNamespaces"] = ";A.Generated", ["InterceptorsPreviewNamespaces"] = ";B.Generated;A.Generated"
        };
        var features = LanguageServiceProjectSnapshotFactory.CompilerFeatures(name => properties.GetValueOrDefault(name));
        Assert.Equal(new Dictionary<string, string> {
            ["use-roslyn-tokenizer"] = "true", ["strict"] = "true", ["InterceptorsNamespaces"] = "A.Generated;B.Generated"
        }, features);
    }

    static string BuildAdditionalFileGenerator(string directory)
    {
        const string source = """
            using System.IO;
            using Microsoft.CodeAnalysis;
            [Generator]
            public sealed class AdditionalFileGenerator : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.RegisterSourceOutput(context.AdditionalTextsProvider, static (output, file) =>
                    {
                        var name = Path.GetFileNameWithoutExtension(file.Path);
                        var text = file.GetText()?.ToString() ?? "";
                        output.AddSource("Generated_" + name + ".g.cs",
                            "static class Generated_" + name + " { public const string Text = @\"" + text.Replace("\"", "\"\"") + "\"; }");
                    });
            }
            """;
        var references = PlatformReferences().Append(typeof(IIncrementalGenerator).Assembly.Location)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("AdditionalFileGenerator", new[] { CSharpSyntaxTree.ParseText(source) },
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var path = Path.Combine(directory, "AdditionalFileGenerator.dll");
        var emitted = compilation.Emit(path);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        return path;
    }

    static async Task<IReadOnlyList<string>> DiagnosticSampleAsync(RemoteRoslynLanguageProtocol protocol, string path, CancellationToken token)
    {
        var status = await protocol.RoslynDocumentStatusAsync(new TextDocumentIdentifier(path), token, includeDiagnostics: true);
        return status!.DiagnosticSample ?? Array.Empty<string>();
    }

    static string[] PlatformReferences() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetFileName(path) is "System.Private.CoreLib.dll" or "System.Runtime.dll" or "System.Console.dll"
                or "netstandard.dll" or "System.Collections.Immutable.dll" or "System.Text.Encoding.Extensions.dll")
            .ToArray();

    static string LocateHost()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll");
        Assert.True(File.Exists(path), "The test build did not prepare its RoslynHost dependency: " + path);
        return path;
    }
}
