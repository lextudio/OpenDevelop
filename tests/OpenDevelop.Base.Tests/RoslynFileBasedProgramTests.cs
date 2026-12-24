using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A C# file-based app (<c>dotnet run app.cs</c>) opened as a loose file is analysed as the SDK builds it: an executable with
/// directives, implicit usings and nullable annotations, alone in its own project. In the shared loose-file library it
/// showed CS9314, CS9298, CS8805 and CS0103 for code that runs.
/// </summary>
public class RoslynFileBasedProgramTests
{
    static readonly string[] FalseErrors = ["CS9314", "CS9298", "CS8805", "CS0103", "CS8802"];

    static DocumentId Loose(string name) => new(Path.Combine(Path.GetTempPath(), "RoslynFba-" + Guid.NewGuid().ToString("N"), name));

    static async Task<IReadOnlyList<LanguageDiagnostic>> DiagnosticsAsync(CSharpVBLanguageService service, DocumentId id, string text)
    {
        await service.UpsertDocumentAsync(id, text, TestContext.Current.CancellationToken);
        return await service.GetDiagnosticsAsync(id, TestContext.Current.CancellationToken);
    }

    static string Describe(IEnumerable<LanguageDiagnostic> diagnostics) => string.Join("; ", diagnostics.Select(d => d.Id + " " + d.Message));

    [Fact]
    public async Task AnAppWithDirectivesCompilesAsAnExecutableWithImplicitUsingsAndNullable()
    {
        using var service = new CSharpVBLanguageService();
        var diagnostics = await DiagnosticsAsync(service, Loose("app.cs"), string.Join("\n",
            "#!/usr/bin/env -S dotnet --",
            "// a tool",
            "#:property Nullable=enable",
            "var files = new List<string> { Path.GetFileName(Environment.ProcessPath ?? \"\") };",
            "string? name = args.Length > 0 ? args[0] : null;",
            "Console.WriteLine(name.Length + files.Count());",
            ""));

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // Nullable is on, as in the SDK's implicit project: dereferencing the maybe-null name warns.
        Assert.Contains(diagnostics, d => d.Id == "CS8602");
    }

    [Fact]
    public async Task TwoAppsDoNotShareACompilation()
    {
        using var service = new CSharpVBLanguageService();
        var first = await DiagnosticsAsync(service, Loose("one.cs"), "#!/usr/bin/env dotnet\nConsole.WriteLine(1);\n");
        var second = await DiagnosticsAsync(service, Loose("two.cs"), "#:property LangVersion=preview\nConsole.WriteLine(2);\n");

        Assert.DoesNotContain(first.Concat(second), d => FalseErrors.Contains(d.Id));
    }

    [Fact]
    public async Task TypingOrDeletingTheStatementsMovesTheFileBetweenProjects()
    {
        using var service = new CSharpVBLanguageService();
        var id = Loose("script.cs");
        const string Library = "class C { DateTime when; }\n";

        // A plain file of types stays in the shared library project, without implicit usings.
        Assert.Contains(await DiagnosticsAsync(service, id, Library), d => d.Id == "CS0246");

        foreach (string code in new[] { "Console.WriteLine(DateTime.Now);\n", "#!/usr/bin/env dotnet\n" + Library, "class P { static void Main() => Console.WriteLine(); }\n" }) {
            var app = await DiagnosticsAsync(service, id, code);
            Assert.DoesNotContain(app, d => d.Id is "CS8805" or "CS0246" or "CS0103");
        }

        Assert.Contains(await DiagnosticsAsync(service, id, Library), d => d.Id == "CS0246");
    }

    [Fact]
    public async Task APlainProgramBelowAProjectIsNotAnApp()
    {
        using var service = new CSharpVBLanguageService();
        var id = Loose(Path.Combine("sub", "Program.cs"));
        string root = Path.GetDirectoryName(Path.GetDirectoryName(id.FileName))!;
        Directory.CreateDirectory(Path.GetDirectoryName(id.FileName)!);
        try {
            File.WriteAllText(Path.Combine(root, "tool.csproj"), "<Project />");
            Assert.Contains(await DiagnosticsAsync(service, id, "Console.WriteLine();\n"), d => d.Id == "CS8805");
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ADirectiveAfterCodeIsAnError()
    {
        using var service = new CSharpVBLanguageService();
        var diagnostics = await DiagnosticsAsync(service, Loose("late.cs"), "using System;\n#:property Nullable=enable\nConsole.WriteLine(1);\n");

        // Its statements make it an app, and the error says what is wrong with the directive.
        Assert.Contains(diagnostics, d => d.Id == "CS9297");
    }

    /// <summary>
    /// Once the SDK has built the app, its project compiles as that build did: the references in the build's csc.rsp
    /// (what #:package restored among them), its defines and the sources it generated replace the defaults.
    /// </summary>
    [Fact]
    public async Task ABuiltAppTakesTheReferencesAndOptionsOfItsBuild()
    {
        using var service = new CSharpVBLanguageService();
        var id = Loose("built.cs");
        string folder = Path.GetDirectoryName(id.FileName)!;
        Directory.CreateDirectory(folder);
        string? artifacts = CSharpVBLanguageService.GetFileBasedProgramArtifactsPath(id.FileName);
        Assert.NotNull(artifacts);
        try {
            const string Code = "#:package xunit.v3.assert@3.0.0\n#if FROM_BUILD\nXunit.Assert.True(Answer() == 42);\n#endif\nstatic int Answer() => 42;\n";
            File.WriteAllText(id.FileName, Code);

            // Not built yet: the package is unknown, and the build's define is not set.
            var before = await DiagnosticsAsync(service, id, Code.Replace("#if FROM_BUILD\n", "").Replace("#endif\n", ""));
            Assert.Contains(before, d => d.Id is "CS0246" or "CS0103" or "CS0234");

            // The build: what the SDK writes next to the app's output.
            Directory.CreateDirectory(Path.Combine(artifacts!, "obj"));
            string globalUsings = Path.Combine(artifacts!, "obj", "built.cs.GlobalUsings.g.cs");
            File.WriteAllText(globalUsings, "global using global::System;\n");
            string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            File.WriteAllLines(Path.Combine(artifacts!, "csc.rsp"), [
                "/target:exe", "/nullable:enable", "/features:FileBasedProgram", "/define:FROM_BUILD",
                // Quoted as the SDK writes them: on Windows the runtime sits under "C:\Program Files".
                "/reference:\"" + typeof(object).Assembly.Location + "\"",
                "/reference:\"" + Path.Combine(runtime, "System.Runtime.dll") + "\"",
                "/reference:\"" + Path.Combine(runtime, "System.Console.dll") + "\"",
                "/reference:\"" + typeof(Assert).Assembly.Location + "\"",
                "\"" + id.FileName + "\"",
                "\"" + globalUsings + "\"",
            ]);

            var after = await DiagnosticsAsync(service, id, Code);
            Assert.False(after.Any(d => d.Severity == DiagnosticSeverity.Error), Describe(after));
        } finally {
            try { Directory.Delete(artifacts!, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void TheBuildFolderIsNamedAsTheSdkNamesIt()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The path below is a Unix path.");
        // The folder `dotnet build` (SDK 11.0.100) made for this file: <name>-<SHA-256 of the upper-cased full path>.
        string? artifacts = CSharpVBLanguageService.GetFileBasedProgramArtifactsPath("/private/tmp/claude-501/s/750985667163/scratchpad/fbapkg/pkgapp.cs");
        Assert.Equal("pkgapp-9964daa857d58f9e85730745d57dfab4f86e578868c56094c32e0614377c1566", Path.GetFileName(artifacts));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dotnet", "runfile"), Path.GetDirectoryName(artifacts));
    }
}
