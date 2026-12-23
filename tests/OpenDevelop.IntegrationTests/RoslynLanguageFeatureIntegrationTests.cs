using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

/// <summary>
/// What the editor does with Roslyn's answers for C# and Visual Basic, through the same UI as a language server's
/// (<see cref="LanguageServerFeatureIntegrationTests"/>): typing, menu commands and the Go To dialog, on real projects.
/// </summary>
[Collection("98 Language server features (isolated IDE)")]
public sealed class RoslynLanguageFeatureIntegrationTests
{
    const string SearchMenu = "/SharpDevelop/Workbench/MainMenu/Search";
    const string CSharpCode = "using System;\nusing System.IO;\n\nnamespace Shop\n{\n\tpublic interface IOrder { void Close(int reason, string note); }\n\n\tpublic class WebOrder : IOrder\n\t{\n\t\tpublic void Close(int reason, string note) { }\n\n\t\tvoid Run(IOrder order)\n\t\t{\n\t\t\torder.Close(1, \"done\");\n\t\t\t\n\t\t}\n\n\t\t\n\t}\n}\n";
    const string LibraryCode = "namespace Shop.Parts\n{\n\tpublic class Gadgetron { }\n}\n";
    const string BasicCode = "Public Class Ledger\n    Public Sub Enter(amount As Integer, remark As String)\n    End Sub\n\n    Public Sub Run()\n        Enter(1, \"x\")\n        \n    End Sub\nEnd Class\n";

    static async Task WithProjectsAsync(Func<IsolatedIde, string, string, Task> test, string basicCode = BasicCode)
    {
        string root = Directory.CreateTempSubdirectory("od-roslyn-features-").FullName;
        try
        {
            string project = Directory.CreateDirectory(Path.Combine(root, "project")).FullName, config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
            string cs = Path.Combine(project, "App", "Order.cs"), vb = Path.Combine(project, "Books", "Ledger.vb"), solution = Path.Combine(project, "All.slnx");
            Directory.CreateDirectory(Path.GetDirectoryName(cs)!);
            Directory.CreateDirectory(Path.GetDirectoryName(vb)!);
            const string sdk = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";
            await File.WriteAllTextAsync(Path.Combine(project, "App", "App.csproj"), sdk);
            await File.WriteAllTextAsync(Path.Combine(project, "Books", "Books.vbproj"), sdk);
            await File.WriteAllTextAsync(Path.Combine(project, "App", "Parts.cs"), LibraryCode);
            await File.WriteAllTextAsync(cs, CSharpCode);
            await File.WriteAllTextAsync(vb, basicCode);
            await File.WriteAllTextAsync(solution, "<Solution><Project Path=\"App/App.csproj\" /><Project Path=\"Books/Books.vbproj\" /></Solution>");
            await File.WriteAllTextAsync(Path.Combine(config, "workspace-trust.json"), JsonSerializer.Serialize(new {
                version = 1, trusted = new[] { new { path = project, trustedAt = DateTime.UtcNow, source = "integration test" } }
            }));

            using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?> { ["OD_WORKSPACE_TRUST"] = "1" });
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            await test(ide, cs, vb);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static async Task<JsonElement> WaitAsync(IsolatedIde ide, string action, Func<JsonElement, bool> condition, params object[] args)
    {
        JsonElement state = default;
        Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => condition(state = await ide.InvokeAsync(action, args)), TimeSpan.FromSeconds(90)),
            $"{action} never had the expected state: {state}");
        return state;
    }

    static string[] Strings(JsonElement state, string name)
        => state.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(e => e.GetString()!).ToArray() : [];

    static async Task<string> TypeAsync(IsolatedIde ide, string text, int offset = -1)
        => (await ide.InvokeAsync("od.editor.type-text", text, offset)).GetProperty("lineText").GetString()!;

    static async Task<string> TextAsync(IsolatedIde ide, string file)
        => (await ide.InvokeAsync("od.file.query-vs-text-buffer", file)).GetProperty("text").GetString()!.Replace("\r", "");

    static async Task<string> WaitForTextAsync(IsolatedIde ide, string file, string part)
    {
        string text = "";
        for (int i = 0; i < 100; i++)
        {
            text = await TextAsync(ide, file);
            if (text.Contains(part, StringComparison.Ordinal))
                return text;
            await Task.Delay(100);
        }
        Assert.Fail(text);
        return text;
    }

    static async Task OpenAsync(IsolatedIde ide, string file)
        => Assert.True((await ide.InvokeAsync("od.open-file", file)).GetProperty("opened").GetBoolean());

    static Task WaitForSelectionAsync(IsolatedIde ide, string prefix)
        => WaitAsync(ide, "od.editor.completion-status", s => s.GetProperty("open").GetBoolean()
            && s.GetProperty("selected") is { ValueKind: JsonValueKind.String } selected && selected.GetString()!.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>The project's imports, which only the build and the evaluated project know, make Console a known name.</summary>
    [Fact]
    public Task VisualBasicErrorsAreThoseOfTheBuild() => WithProjectsAsync(async (ide, _, file) =>
    {
        await OpenAsync(ide, file);
        var tags = await WaitAsync(ide, "od.editor.error-tags", s => s.ToString().Contains("BC30456"));
        Assert.DoesNotContain("BC30451", tags.ToString());
    }, "Public Class Ledger\n    Public Sub Run()\n        Console.WriteLine(\"x\".Len)\n    End Sub\nEnd Class\n");

    /// <summary>The first target framework, whose errors the editor shows, has its framework and package assemblies, also when the solution opens from the cache.</summary>
    [Theory]
    [InlineData("App.csproj", "net10.0;netstandard2.0", "using System;\nclass A { void M() { Console.WriteLine(Newtonsoft.Json.JsonConvert.Null); int i = \"\"; } }\n", "CS0029")]
    [InlineData("App.csproj", "netstandard2.0;net10.0", "using System;\nclass A { void M() { Console.WriteLine(Newtonsoft.Json.JsonConvert.Null); int i = \"\"; } }\n", "CS0029")]
    [InlineData("App.vbproj", "net10.0;netstandard2.0", "Class A\nSub M()\nConsole.WriteLine(Newtonsoft.Json.JsonConvert.Null)\nConsole.WriteLine(\"x\".Len)\nEnd Sub\nEnd Class\n", "BC30456")]
    public async Task AMultiTargetProjectReportsOnlyItsRealErrors(string projectName, string frameworks, string code, string error)
    {
        using var work = new IsolatedWorkspace("od-multi-target");
        work.Write("solution/App/" + projectName, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>" + frameworks + "</TargetFrameworks></PropertyGroup>"
            + "<ItemGroup><PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.3\" /></ItemGroup></Project>");
        string file = work.Write("solution/App/A" + (projectName.EndsWith(".vbproj", StringComparison.Ordinal) ? ".vb" : ".cs"), code);
        string solution = work.Write("solution/App.slnx", "<Solution>\n  <Project Path=\"App/" + projectName + "\" />\n</Solution>\n");
        work.Trust(Path.Combine(work.Root, "solution"));
        for (int run = 0; run < 2; run++) {
            using var ide = await work.StartIdeAsync();
            Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
            await OpenAsync(ide, file);
            await WaitAsync(ide, "od.editor.error-tags", s => SyntaxErrors(s) is [var only] && only == error);
        }
    }

    /// <summary>A referenced project is analysed from its source, so its built assembly must not be imported beside it.</summary>
    [Fact]
    public async Task AMultiTargetProjectCanUseABuiltProjectOfTheSolution()
    {
        using var work = new IsolatedWorkspace("od-multi-target-reference");
        work.Write("solution/Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;netstandard2.0</TargetFrameworks></PropertyGroup></Project>");
        work.Write("solution/Lib/Thing.cs", "namespace Lib { public class Thing { public static string Name => \"\"; } }\n");
        string project = work.Write("solution/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0;netstandard2.0</TargetFrameworks></PropertyGroup>"
            + "<ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup></Project>");
        string file = work.Write("solution/App/A.cs", "class A { string M() => Lib.Thing.Name; }\n");
        string solution = work.Write("solution/App.slnx", "<Solution>\n  <Project Path=\"App/App.csproj\" />\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n");
        work.Trust(Path.Combine(work.Root, "solution"));
        using var ide = await work.StartIdeAsync();
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        var build = await ide.InvokeAsync("od.build-solution", "App");
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(project)!, "..", "Lib", "bin", "Debug", "net10.0", "Lib.dll")), build.ToString());

        // A new session reads the built state; the error proves that the analysis has run.
        await File.WriteAllTextAsync(file, "class A { string M() => Lib.Thing.Name; int i = \"\"; }\n", TestContext.Current.CancellationToken);
        Assert.True((await ide.InvokeAsync("od.open-solution", solution)).GetProperty("success").GetBoolean());
        await OpenAsync(ide, file);
        await WaitAsync(ide, "od.editor.error-tags", s => SyntaxErrors(s) is ["CS0029"]);
    }

    static string[] SyntaxErrors(JsonElement state) => state.TryGetProperty("tags", out var tags)
        ? tags.EnumerateArray().Where(t => t.GetProperty("errorType").GetString() == "syntax error").Select(t => t.GetProperty("toolTip").GetString()!.Split(':')[0]).ToArray() : [];

    [Fact]
    public Task TypingInCSharp() => WithProjectsAsync(async (ide, file, _) =>
    {
        await OpenAsync(ide, file);
        // What is read without typing.
        var state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "hints").Length == 2 && s.GetProperty("foldings").GetArrayLength() >= 4);
        Assert.Equal(["reason:", "note:"], Strings(state, "hints"));
        Assert.Contains((1, 2), state.GetProperty("foldings").EnumerateArray().Select(f => (f.GetProperty("start").GetInt32(), f.GetProperty("end").GetInt32())));

        // Parameter help, and formatting at the semicolon with the file's tabs.
        int empty = CSharpCode.IndexOf("\t\t\t\n", StringComparison.Ordinal) + 3;
        await TypeAsync(ide, "Close( ", empty);
        state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "signatures").Length == 1);
        Assert.Equal("int reason", state.GetProperty("activeParameter").GetString());
        await TypeAsync(ide, "2,\"x\");");
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString() == "\t\t\tClose(2, \"x\");", "");

        // A type of a namespace that is not imported brings its using directive.
        await TypeAsync(ide, " Gadgetr");
        await WaitForSelectionAsync(ide, "Gadgetron");
        Assert.True((await ide.InvokeAsync("od.editor.complete", true)).GetProperty("success").GetBoolean());
        // What the service tells only when asked may come a moment after the plain text.
        var text = await WaitForTextAsync(ide, file, "using Shop.Parts;");
        Assert.Contains("\t\t\tClose(2, \"x\"); Gadgetron\n", text);

        // An override is written whole.
        await TypeAsync(ide, "override ", text.IndexOf("\t\t\n", StringComparison.Ordinal) + 2);
        await WaitAsync(ide, "od.editor.completion-status", s => s.GetProperty("open").GetBoolean());
        await TypeAsync(ide, "ToStr");
        await WaitForSelectionAsync(ide, "ToString");
        Assert.True((await ide.InvokeAsync("od.editor.complete", true)).GetProperty("success").GetBoolean());
        await WaitForTextAsync(ide, file, "\t\tpublic override string ToString()\n\t\t{\n\t\t\treturn base.ToString();\n\t\t}\n");
    });

    [Fact]
    public Task TypingInVisualBasic() => WithProjectsAsync(async (ide, _, file) =>
    {
        await OpenAsync(ide, file);
        var state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "hints").Length == 2 && s.GetProperty("foldings").GetArrayLength() >= 3);
        Assert.Equal(["amount:=", "remark:="], Strings(state, "hints"));

        await TypeAsync(ide, "Ent", BasicCode.IndexOf("        \n", StringComparison.Ordinal) + 8);
        await WaitForSelectionAsync(ide, "Enter");
        Assert.Equal("        Enter(", await TypeAsync(ide, "("));
        state = await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "signatures").Length == 1);
        Assert.Equal("amount As Integer", state.GetProperty("activeParameter").GetString());
    });

    [Fact]
    public Task NavigationAndGoTo() => WithProjectsAsync(async (ide, cs, vb) =>
    {
        await OpenAsync(ide, cs);
        await WaitAsync(ide, "od.editor.language-server", s => Strings(s, "hints").Length == 2);
        int call = CSharpCode.IndexOf("Close(1", StringComparison.Ordinal);
        await TypeAsync(ide, "", call + 2);
        await WaitAsync(ide, "od.editor.language-server", s => s.GetProperty("highlights").GetInt32() >= 2);

        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "FindCallers");
        await WaitAsync(ide, "od.search.last-results", s => s.ToString().Contains("Order.cs", StringComparison.Ordinal));
        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "GotoImplementation");
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString() == "\t\tpublic void Close(int reason, string note) { }", "");
        await TypeAsync(ide, "", call - 3);
        await ide.InvokeAsync("od.menu.invoke-path", SearchMenu, "GotoTypeDefinition");
        await WaitAsync(ide, "od.editor.type-text", s => s.GetProperty("lineText").GetString()!.Contains("interface IOrder", StringComparison.Ordinal), "");

        // Each symbol is listed once, whichever of the dialog's sources knows it, and both languages are there.
        await ide.InvokeAsync("od.goto-dialog", "WebOrder");
        var found = await WaitAsync(ide, "od.goto-dialog", s => Strings(s, "entries").Any(e => e.Contains("WebOrder", StringComparison.Ordinal)));
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        found = await ide.InvokeAsync("od.goto-dialog");
        Assert.True(Strings(found, "entries").Length == 1, found.ToString());
        await ide.InvokeAsync("od.goto-dialog", "Ledger");
        await WaitAsync(ide, "od.goto-dialog", s => Strings(s, "entries").Any(e => e.StartsWith("Ledger (", StringComparison.Ordinal)));
        await ide.InvokeAsync("od.goto-dialog", "", true);
    });
}
