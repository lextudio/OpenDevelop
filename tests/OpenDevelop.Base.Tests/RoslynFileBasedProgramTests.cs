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
    public async Task TypingOrDeletingTheDirectiveMovesTheFileBetweenProjects()
    {
        using var service = new CSharpVBLanguageService();
        var id = Loose("script.cs");
        const string Code = "Console.WriteLine(DateTime.Now);\n";

        // A plain loose file stays in the shared library project: top-level statements there are CS8805, as before.
        Assert.Contains(await DiagnosticsAsync(service, id, Code), d => d.Id == "CS8805");

        var app = await DiagnosticsAsync(service, id, "#!/usr/bin/env dotnet\n" + Code);
        Assert.False(app.Any(d => d.Severity == DiagnosticSeverity.Error), Describe(app));

        Assert.Contains(await DiagnosticsAsync(service, id, Code), d => d.Id == "CS8805");
    }

    [Fact]
    public async Task ACommentOrCodeBeforeTheDirectiveIsNotAnApp()
    {
        using var service = new CSharpVBLanguageService();
        var diagnostics = await DiagnosticsAsync(service, Loose("late.cs"), "using System;\n#:property Nullable=enable\nConsole.WriteLine(1);\n");

        // The SDK does not treat it as an app either: the directive after code is an error there too.
        Assert.Contains(diagnostics, d => d.Id == "CS8805" || d.Id == "CS9298");
    }
}
