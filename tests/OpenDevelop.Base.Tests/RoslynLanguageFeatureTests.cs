using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Protocol;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The editor features C# and Visual Basic share with language servers (<see cref="ILanguageServerFeatures"/>).
/// "|" marks the caret in a source.</summary>
public sealed class RoslynLanguageFeatureTests : IDisposable
{
    readonly CSharpVBLanguageService service = new();
    static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => service.Dispose();

    async Task<(DocumentId Id, int Offset, string Text)> OpenAsync(string source, string extension = ".cs")
    {
        int offset = source.IndexOf('|');
        var text = offset < 0 ? source : source.Remove(offset, 1);
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynFeature-" + Guid.NewGuid().ToString("N") + extension));
        await service.UpsertDocumentAsync(id, text, Token);
        return (id, offset, text);
    }

    static string Apply(string text, params IEnumerable<TextEdit> edits)
    {
        foreach (var edit in edits.OrderByDescending(e => e.Span.Start.Line).ThenByDescending(e => e.Span.Start.Column)) {
            int start = Offset(text, edit.Span.Start);
            text = text.Remove(start, Offset(text, edit.Span.End) - start).Insert(start, edit.NewText);
        }
        return text;
    }

    static int Offset(string text, TextPosition position)
    {
        int offset = 0;
        for (int line = 1; line < position.Line; line++)
            offset = text.IndexOf('\n', offset) + 1;
        return offset + position.Column - 1;
    }

    static string Slice(string text, TextSpan span) => text[Offset(text, span.Start)..Offset(text, span.End)];

    async Task<string> CompleteAsync(string source, string displayText, char? typed = null)
    {
        var (id, offset, text) = await OpenAsync(source);
        var list = typed is { } ch ? await service.GetCompletionsAsync(id, offset, ch, Token) : await service.GetCompletionsAsync(id, offset, Token);
        var item = list.Items.FirstOrDefault(i => i.DisplayText.StartsWith(displayText, StringComparison.Ordinal));
        Assert.True(item != null, $"No '{displayText}' in: " + string.Join(", ", list.Items.Take(40).Select(i => i.DisplayText)));
        var resolved = await service.ResolveCompletionAsync(item!, Token);
        return Apply(text, (resolved.AdditionalEdits ?? []).Append(new TextEdit(resolved.ReplacementSpan!.Value, resolved.InsertionText)));
    }

    /// <summary>An assembly that is open decompiled is in the solution as source, while the user's project refers to its file.</summary>
    [Fact]
    public async Task ReferencesAreFoundBetweenAnAssemblysSourceAndTheProjectsThatUseItsFile()
    {
        var folder = Directory.CreateTempSubdirectory("od-references-").FullName;
        try {
            const string library = "namespace Lib { public class Box<T> { public T Get(T value) => Same(value); T Same(T value) => value; public static int Count; } }";
            const string app = "using Lib; class App { int Run() => new Box<int>().Get(Box<string>.Count); }";
            string Write(string name, string text) { var path = Path.Combine(folder, name); File.WriteAllText(path, text); return path; }
            string source = Write("Box.cs", library), user = Write("App.cs", app), other = Write("Other.cs", "class Other { object o = Lib.Box<object>.Count; }");
            var core = typeof(object).Assembly.Location;
            var dll = Path.Combine(folder, "bin", "Lib.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(dll)!);
            var compiled = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Lib", [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(library, cancellationToken: Token)],
                [Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(core)], new(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
            using (var stream = File.Create(dll))
                Assert.True(compiled.Emit(stream, cancellationToken: Token).Success);
            LanguageServiceProjectSnapshot Project(string name, string file, params string[] references) => new(Path.Combine(folder, name + ".csproj"), "C#", [file], [core, .. references], [], [], null, null);

            async Task<string[]> ReferencesAsync(string file, string text, string at)
                => (await service.FindReferencesAsync(new DocumentId(file), text.IndexOf(at, StringComparison.Ordinal), Token))!.References.Select(r => Path.GetFileName(r.FileName)).Order().ToArray();

            await service.LoadProjectsAsync([Project("App", user, dll), Project("Second", other, dll)], Token);
            Assert.Equal(["App.cs", "Other.cs"], await ReferencesAsync(user, app, "Count"));

            await service.LoadProjectsAsync([Project("Lib", source)], Token);
            Assert.Equal(["App.cs", "Other.cs"], await ReferencesAsync(source, library, "Count"));
            Assert.Equal(["App.cs"], await ReferencesAsync(source, library, "Get("));
            Assert.Equal(["Box.cs"], await ReferencesAsync(source, library, "Same(T"));
            Assert.Equal(["App.cs", "App.cs", "Other.cs"], await ReferencesAsync(user, app, "Box<string>"));
        } finally {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task VisualBasicHasCompletionQuickInfoAndCodeActions()
    {
        var (id, offset, _) = await OpenAsync("Class A\n    Sub M()\n        Dim s As String = \"\"\n        s.|\n    End Sub\nEnd Class\n", ".vb");

        var list = await service.GetCompletionsAsync(id, offset, Token);
        Assert.Contains(list.Items, item => item.DisplayText == "ToString");
        Assert.True(list.EnterMakesNewLine);
        Assert.Contains("String", (await service.GetQuickInfoAsync(id, offset - 1, Token))!.Text);
        Assert.NotEmpty(await service.GetCodeActionsAsync(id, new TextSpan(new(3, 13), new(3, 13)), Token));
    }

    /// <summary>A letter in a number opens no list, whose entry the next space would take.</summary>
    [Theory]
    [InlineData(".cs", "class A\n{\n    bool M(long a) => a > 0x|\n}\n", 'x')]
    [InlineData(".cs", "class A\n{\n    bool M(long a) => a > 0xFF|\n}\n", 'F')]
    [InlineData(".cs", "class A\n{\n    bool M(long a) => a > 10L|\n}\n", 'L')]
    [InlineData(".vb", "Class A\n    Function M(a As Long) As Boolean\n        Return a > &H|\n    End Function\nEnd Class\n", 'H')]
    [InlineData(".vb", "Class A\n    Function M(a As Long) As Boolean\n        Return a > &HF|\n    End Function\nEnd Class\n", 'F')]
    [InlineData(".vb", "Class A\n    Function M(a As Long) As Boolean\n        Return a > 10L|\n    End Function\nEnd Class\n", 'L')]
    [InlineData(".vb", "Class A\n    Function M(a As Long) As Boolean\n        Return a > 1e|\n    End Function\nEnd Class\n", 'e')]
    public async Task ALetterInANumberOpensNoList(string extension, string source, char typed)
    {
        var (id, offset, _) = await OpenAsync(source, extension);
        Assert.Empty((await service.GetCompletionsAsync(id, offset, typed, Token)).Items);
    }

    // Describing all of them is most of the work of a list, and only the selected one is ever read.
    [Theory]
    [InlineData(".cs", "class A\n{\n    /// <summary>Adds it.</summary>\n    void Add(int one) { }\n    void M() { this.| }\n}\n")]
    [InlineData(".vb", "Class A\n    ''' <summary>Adds it.</summary>\n    Sub Add(one As Integer)\n    End Sub\n    Sub M()\n        Me.|\n    End Sub\nEnd Class\n")]
    public async Task AListComesWithoutDescriptionsAndTheSelectedItemTellsItsOwn(string extension, string source)
    {
        var (id, offset, _) = await OpenAsync(source, extension);

        var items = (await service.GetCompletionsAsync(id, offset, Token)).Items;

        Assert.True(items.Count > 1);
        Assert.All(items, item => Assert.Null(item.Description));
        var resolved = await service.ResolveCompletionAsync(items.Single(item => item.DisplayText == "Add"), Token);
        Assert.Contains("A.Add(", resolved.Description);
        Assert.Contains("Adds it.", resolved.Description);
        Assert.Equal("Add", resolved.InsertionText);
        Assert.Contains("ToString", (await service.ResolveCompletionAsync(items.Single(item => item.DisplayText == "ToString"), Token)).Description);
    }

    [Theory]
    [InlineData(".cs", "class A\n{\n#if OFF\n    int off;\n    string s;\n#else\n    int on;\n#endif\n}\n")]
    [InlineData(".vb", "Class A\n#If OFF Then\n    Dim off As Integer\n    Dim s As String\n#Else\n    Dim on1 As Integer\n#End If\nEnd Class\n")]
    public async Task CodeThatACompilerConditionTurnsOffIsItsOwnToken(string extension, string source)
    {
        var (id, _, _) = await OpenAsync(source, extension);
        int first = source.Split('\n').ToList().FindIndex(line => line.Contains("off", StringComparison.Ordinal)) + 1;

        var tokens = await service.GetSemanticTokensAsync(id, Token);

        // Both lines of the branch that is off, and nothing of the one that is on.
        var lines = tokens.Where(t => t.Type == "excludedCode").SelectMany(t => Enumerable.Range(t.Span.Start.Line, (t.Span.End.Column > 1 ? t.Span.End.Line + 1 : t.Span.End.Line) - t.Span.Start.Line));
        Assert.Equal([first, first + 1], lines.Distinct().Order());
        Assert.Contains(tokens, t => t.Type == "field" && t.Span.Start.Line == first + 3);
    }

    [Fact]
    public async Task TheCodeThatIsOffDependsOnTheRequestedTargetFramework()
    {
        var directory = Directory.CreateTempSubdirectory("RoslynFeature-");
        try {
            string file = Path.Combine(directory.FullName, "A.cs"), project = Path.Combine(directory.FullName, "A.csproj");
            const string source = "class A\n{\n#if WINDOWS\n    int a;\n#else\n    int b;\n#endif\n}\n";
            await File.WriteAllTextAsync(file, source, Token);
            // Open before its project is loaded, as a file the IDE restores.
            await service.UpsertDocumentAsync(new DocumentId(file), source, Token);
            await service.LoadProjectsAsync([
                new LanguageServiceProjectSnapshot(project, "C#", [file], [], [], ["NET11_0"], null, null, "net11.0"),
                new LanguageServiceProjectSnapshot(project, "C#", [file], [], [], ["NET8_0", "WINDOWS"], null, null, "net8.0-windows")], Token);
            await service.UpsertDocumentAsync(new DocumentId(file), source, Token);

            Assert.Equal([4], await OffLinesAsync("net11.0"));
            Assert.Equal([6], await OffLinesAsync("net8.0-windows"));

            async Task<IEnumerable<int>> OffLinesAsync(string framework) => (await service.GetSemanticTokensAsync(new DocumentId(file, framework), Token))
                .Where(t => t.Type == "excludedCode").Select(t => t.Span.Start.Line).Distinct();
        } finally {
            directory.Delete(true);
        }
    }

    async Task<string> OrganizeAsync(string source, string extension = ".cs")
    {
        var (id, _, text) = await OpenAsync(source, extension);
        return Apply(text, await service.OrganizeImportsAsync(id, Token));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task OrganizingImportsRemovesTheUnnecessaryOnesAndSortsTheRest(string lineEnd)
    {
        var text = await OrganizeAsync("// Licence\nusing System.Text;\nusing System.IO;\nusing System.Collections.Generic;\nusing System;\n\nclass A\n{\n    StringBuilder b; List<int> l; Action a;\n}\n".Replace("\n", lineEnd));

        Assert.Equal("// Licence\nusing System;\nusing System.Collections.Generic;\nusing System.Text;\n\nclass A\n{\n    StringBuilder b; List<int> l; Action a;\n}\n".Replace("\n", lineEnd), text);
    }

    [Theory]
    [InlineData("using System.IO;\nusing System.Text;\n\nclass A { }\n", "class A { }\n")]                         // none is left, and no blank line
    [InlineData("// Licence\n\nusing System.IO;\n\nclass A { }\n", "// Licence\n\nclass A { }\n")]
    [InlineData("using System.IO; // why\nclass A { }\n", " // why\nclass A { }\n")]                                // a comment stays
    [InlineData("using System.IO;\nclass A { Missing m; }\n", "using System.IO;\nclass A { Missing m; }\n")]         // an error: it may be needed
    [InlineData("using System.IO;\nclass A\n{\n#if OFF\n    Stream s;\n#endif\n}\n", "using System.IO;\nclass A\n{\n#if OFF\n    Stream s;\n#endif\n}\n")]
    [InlineData("class A { }\n", "class A { }\n")]
    public async Task OrganizingImportsKeepsWhatItCannotJudge(string source, string expected)
        => Assert.Equal(expected, await OrganizeAsync(source));

    [Fact]
    public async Task OrganizingImportsWorksInVisualBasic()
        => Assert.Equal("Imports System.IO\nImports System.Text\n\nClass A\n    Dim b As StringBuilder, s As Stream\nEnd Class\n",
            await OrganizeAsync("Imports System.Text\nImports System.Net\nImports System.IO\n\nClass A\n    Dim b As StringBuilder, s As Stream\nEnd Class\n", ".vb"));

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task CompletingAnOverrideWritesTheWholeMember(string lineEnd)
    {
        var text = await CompleteAsync("class A\n{\n\toverride |\n}\n".Replace("\n", lineEnd), "ToString", ' ');

        Assert.Equal("class A\n{\n\tpublic override string ToString()\n\t{\n\t\treturn base.ToString();\n\t}\n}\n".Replace("\n", lineEnd), text);
    }

    // Roslyn writes CRLF into an LF file here on every operating system, as it does on Windows without an .editorconfig.
    [Fact]
    public async Task ACompletedOverrideLeavesTheLineEndBehindItAlone()
    {
        var directory = Directory.CreateTempSubdirectory("RoslynLineEnd-");
        try {
            string file = Path.Combine(directory.FullName, "A.cs"), project = Path.Combine(directory.FullName, "A.csproj");
            const string source = "class A\n{\n\toverride \n}\n";
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, ".editorconfig"), "root = true\n[*.cs]\nend_of_line = crlf\n", Token);
            await File.WriteAllTextAsync(file, source, Token);
            await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(project, "C#", [file], ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null), Token);
            var id = new DocumentId(file);
            await service.UpsertDocumentAsync(id, source, Token);
            var item = (await service.GetCompletionsAsync(id, source.IndexOf(" \n", StringComparison.Ordinal) + 1, ' ', Token)).Items.First(i => i.DisplayText.StartsWith("ToString", StringComparison.Ordinal));

            var resolved = await service.ResolveCompletionAsync(item, Token);

            Assert.EndsWith("\t{\r\n\t\treturn base.ToString();\r\n\t}\n}\n", Apply(source, new TextEdit(resolved.ReplacementSpan!.Value, resolved.InsertionText)));
        } finally {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task TheCaretOfACompletedOverrideIsBehindItsBody(string lineEnd)
    {
        var (id, offset, _) = await OpenAsync("class A\n{\n    override |\n}\n".Replace("\n", lineEnd));
        var item = (await service.GetCompletionsAsync(id, offset, ' ', Token)).Items.First(i => i.DisplayText.StartsWith("ToString", StringComparison.Ordinal));

        var resolved = await service.ResolveCompletionAsync(item, Token);

        Assert.EndsWith("return base.ToString();", resolved.InsertionText[..resolved.CaretOffset!.Value]);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task ACodeActionKeepsTheLineEndsOfTheFile(string lineEnd)
    {
        var (id, _, text) = await OpenAsync("interface I { void M(); }\nclass A : I\n{\n}\n".Replace("\n", lineEnd));
        var action = (await service.GetCodeActionsAsync(id, new TextSpan(new(2, 11), new(2, 11)), Token)).First(a => a.Title == "Implement interface");

        var changed = Apply(text, Assert.Single(await service.ApplyCodeActionAsync(id, action.Id, Token)).Value);

        Assert.Equal(("interface I { void M(); }\nclass A : I\n{\n    public void M()\n    {\n"
            + "        throw new System.NotImplementedException();\n    }\n}\n").Replace("\n", lineEnd), changed);
    }

    [Fact]
    public async Task CompletingATypeOfAnotherNamespaceAddsItsUsing()
    {
        await service.UpsertDocumentAsync(new DocumentId(Path.Combine(Path.GetTempPath(), "Lib-" + Guid.NewGuid().ToString("N") + ".cs")), "namespace Far.Away { public class Gadgetron { } }", Token);

        // Roslyn fills its index of such types in the background, so the first lists can lack them.
        string? text = null;
        for (int attempt = 0; text == null; attempt++) {
            try {
                text = await CompleteAsync("class A\n{\n    Gadget|\n}\n", "Gadgetron");
            } catch (Xunit.Sdk.XunitException) when (attempt < 20) {
                await Task.Delay(250, Token);
            }
        }

        Assert.Contains("using Far.Away;", text);
        Assert.Contains("    Gadgetron\n", text);
    }

    [Fact]
    public async Task CompletingAFrameworkTypeAddsItsUsing()
    {
        var directory = Directory.CreateTempSubdirectory("RoslynImport-");
        try {
            string file = Path.Combine(directory.FullName, "A.cs"), project = Path.Combine(directory.FullName, "A.csproj");
            const string source = "class A\n{\n    void M() { StringBuil }\n}\n";
            await File.WriteAllTextAsync(file, source, Token);
            await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(project, "C#", [file], ManagedReferences.TrustedPlatform().ToArray(), [], [], null, null), Token);
            var id = new DocumentId(file);
            await service.UpsertDocumentAsync(id, source, Token);
            CompletionItem? item = null;
            for (int attempt = 0; item == null && attempt < 60; attempt++) {
                item = (await service.GetCompletionsAsync(id, source.IndexOf(" }", StringComparison.Ordinal), Token)).Items.FirstOrDefault(i => i.DisplayText.StartsWith("StringBuilder", StringComparison.Ordinal));
                if (item == null)
                    await Task.Delay(250, Token);
            }
            Assert.NotNull(item);
            Assert.Equal(("StringBuilder", "System.Text", true), (item.DisplayText, item.LabelDescription, item.NeedsImport));
            var whole = await service.ResolveCompletionAsync(item, Token);
            Assert.Contains("using System.Text;", Assert.Single(whole.AdditionalEdits!).NewText);
            Assert.Contains(whole.DescriptionParts!, part => part is { Tag: "Class", Text: "StringBuilder" });
        } finally {
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData(".cs", "class A { string s; void M(int p) { long local = 0; | } }", "s", null, "string")]
    [InlineData(".cs", "class A { string s; void M(int p) { long local = 0; | } }", "local", null, "long")]
    [InlineData(".cs", "class A { string s; void M(int p) { long local = 0; | } }", "p", null, "int")]
    [InlineData(".cs", "class A { string s; void M(int p) { long local = 0; | } }", "M", "(int p)", "void")]
    [InlineData(".cs", "namespace N { class A { void M() { | } } }", "A", null, "N")]
    [InlineData(".cs", "class A { void M() { \"\".| } }", "Length", null, "int")]
    [InlineData(".cs", "class A { void M() { \"\".| } }", "Insert", "(int startIndex, string value)", "string")]
    [InlineData(".cs", "class A { void M(string s) { s?.| } }", "Length", null, "int")]
    [InlineData(".cs", "class A { int Q; void M() { new B { | }; } } class B { public string Q; }", "Q", null, "string")] // not A's
    [InlineData(".vb", "Class A\nSub M()\nDim s As String = Nothing\ns.|\nEnd Sub\nEnd Class", "Length", null, "Integer")]
    public async Task TheListNamesParametersAndTypes(string extension, string source, string name, string? detail, string type)
    {
        var (id, offset, _) = await OpenAsync(source, extension);
        var item = (await service.GetCompletionsAsync(id, offset, Token)).Items.First(item => item.DisplayText == name);
        Assert.Equal((detail, type, false), (item.LabelDetail, item.LabelDescription, item.IsDeprecated));
    }

    [Fact]
    public async Task TheListCountsOverloadsAndMarksObsoleteMembers()
    {
        var (id, offset, _) = await OpenAsync("class A { void F() {} void F(int i) {} [System.Obsolete] void G() {} void M() { | } }");
        var items = (await service.GetCompletionsAsync(id, offset, Token)).Items;
        Assert.EndsWith(" +1", items.First(item => item.DisplayText == "F").LabelDetail);
        Assert.True(items.First(item => item.DisplayText == "G").IsDeprecated);
    }

    [Theory]
    [InlineData("class A { void M() { System.Func<int, int> f = | } }", true)] // may become a lambda's parameter
    [InlineData("class A { void M() { int f = | } }", false)]
    public async Task AWordThatMayBeANewNameIsOnlyASuggestion(string source, bool expected)
    {
        var (id, offset, _) = await OpenAsync(source);
        var list = await service.GetCompletionsAsync(id, offset, Token);
        Assert.Equal(expected, list.IsSuggestion);
        Assert.Contains('.', list.CommitCharacters!);
        Assert.False(list.Items.First(item => item.DisplayText == "A").NeedsImport);
    }

    [Theory]
    [InlineData("class A { void M() { int x = 1; |} }", ' ')] // a space in front of nothing
    [InlineData("class A { void M() { var s = \"a |\"; } }", ' ')]
    public async Task ATypedSpaceOpensNoListWhereNothingIsExpected(string source, char typed)
    {
        var (id, offset, _) = await OpenAsync(source);
        Assert.Empty((await service.GetCompletionsAsync(id, offset, typed, Token)).Items);
    }

    [Theory]
    [InlineData(".cs", "class A { /// <summary>Adds.</summary>\n/// <param name=\"b\">The second.</param>\nint Add(int a, string b) => 0; void M() { Add(1, |) } }", "Add", "string b")]
    [InlineData(".vb", "Class A\n''' <summary>Adds.</summary>\n''' <param name=\"b\">The second.</param>\nFunction Add(a As Integer, b As String) As Integer\nReturn 0\nEnd Function\nSub M()\nAdd(1, |)\nEnd Sub\nEnd Class", "Add", "b As String")]
    public async Task ParameterHelpNamesTheParameterAtTheCaret(string extension, string source, string name, string parameter)
    {
        var (id, offset, _) = await OpenAsync(source, extension);

        var help = await service.GetSignatureHelpAsync(id, offset, Token);

        var signature = help!.Signatures[help.ActiveSignature];
        Assert.Contains(name, signature.Label);
        Assert.Equal(parameter, signature.Label.Substring(signature.ParameterStart, signature.ParameterLength));
        Assert.Equal("Adds.", signature.Documentation);
        Assert.Equal("The second.", signature.ParameterDocumentation);
    }

    [Theory]
    [InlineData("class A { A(int one) {} A(int one, int two) {} void M() { new A(1, |) } }", "int two")]
    [InlineData("class A { int this[string key] => 0; void M() { this[|] } }", "string key")]
    [InlineData("class A { void M(System.Func<int, string> f) { f(|) } }", "int arg")]
    [InlineData("class A { static void P(string format, params object[] rest) {} void M() { P(\"\", 1, 2, |) } }", "params object[] rest")]
    [InlineData("class A { static void P(int first, int second) {} void M() { P(second: |1) } }", "int second")]
    [InlineData("class B { protected B(int seed) {} } class A : B { A() : base(|) {} }", "int seed")]
    [InlineData("class A { static T Pick<T>(System.Collections.Generic.Dictionary<string, T> map, int at) => default; void M() { Pick<int>(null, |) } }", "int at")]
    public async Task ParameterHelpKnowsEveryKindOfCall(string source, string parameter)
    {
        var (id, offset, _) = await OpenAsync(source);

        var help = await service.GetSignatureHelpAsync(id, offset, Token);

        var signature = help!.Signatures[help.ActiveSignature];
        Assert.Equal(parameter, signature.Label.Substring(signature.ParameterStart, signature.ParameterLength));
    }

    [Theory]
    [InlineData("class A { void P(int a) {} void M() { P(1);| } }")]
    [InlineData("class A { void P(System.Action a) {} void M() { P(() => { | }); } }")]
    [InlineData("class A { void P(int a) {} void M() { P(/* 1,| */ 2); } }")]
    public async Task ThereIsNoParameterHelpOutsideAnArgumentList(string source)
    {
        var (id, offset, _) = await OpenAsync(source);
        Assert.Null(await service.GetSignatureHelpAsync(id, offset, Token));
    }

    [Theory]
    [InlineData(".cs", "class A { int count; void M(int count) { this.cou|nt = count; } }", 2)]
    [InlineData(".vb", "Class A\nPrivate total As Integer\nSub M()\nto|tal = TOTAL + 1\nEnd Sub\nEnd Class", 3)]
    public async Task HighlightsAreTheOccurrencesOfTheSameSymbol(string extension, string source, int expected)
    {
        var (id, offset, text) = await OpenAsync(source, extension);

        var spans = await service.GetDocumentHighlightsAsync(id, offset, Token);

        Assert.Equal(expected, spans.Count);
        Assert.Single(spans.Select(span => Slice(text, span).ToLowerInvariant()).Distinct());
    }

    [Fact]
    public async Task CSharpFoldsUsingsCommentsRegionsAndBlocks()
    {
        const string source = "using System;\nusing System.IO;\n\n// one\n// two\nclass A\n{\n    #region Parts\n    void M()\n    {\n        if (true)\n        {\n        }\n    }\n    #endregion\n}\n";
        var (id, _, text) = await OpenAsync(source);

        var folds = (await service.GetFoldingRangesAsync(id, Token))!.Select(span => (span.Start.Line, span.End.Line)).ToArray();

        Assert.Equal([(1, 2), (4, 5), (6, 16), (8, 15), (9, 14), (11, 13)], folds);
    }

    [Fact]
    public async Task VisualBasicFoldsImportsCommentsRegionsAndBlocks()
    {
        const string source = "Imports System\nImports System.IO\n' one\n' two\nClass A\n#Region \"Parts\"\n  Sub M()\n    If True Then\n    End If\n  End Sub\n#End Region\nEnd Class\n";
        var (id, _, _) = await OpenAsync(source, ".vb");

        var folds = (await service.GetFoldingRangesAsync(id, Token))!.Select(span => (span.Start.Line, span.End.Line)).ToArray();

        Assert.Equal([(1, 2), (3, 4), (5, 12), (6, 11), (7, 10), (8, 9)], folds);
    }

    [Theory]
    [InlineData(".cs", "class A { int Get(int count, string name) => 0; void M() { var got = Get(1, \"x\"); var text = \"plain\"; } }", "got = Get(1", ": int|count:|name:")]
    [InlineData(".vb", "Class A\nFunction Fetch(count As Integer, name As String) As Integer\nReturn 0\nEnd Function\nSub M()\nDim got = Fetch(1, \"x\")\nDim text = \"plain\"\nEnd Sub\nEnd Class", "", " As Integer|count:=|name:=")]
    public async Task HintsNameLiteralArgumentsAndInferredTypes(string extension, string source, string _, string expected)
    {
        var (id, _, _) = await OpenAsync(source.Replace("|", ""), extension);
        Assert.Equal(expected, string.Join("|", (await service.GetInlayHintsAsync(id, Token)).Select(hint => hint.Text)));
    }

    [Fact]
    public async Task ImplementationsAndTypeDefinitionsAreFound()
    {
        const string source = "interface IShape { void Draw(); }\nclass Circle : IShape { public void Draw() { } }\nclass Square : IShape { public void Draw() { } }\nclass Use { void M(Circle? round) { IShape shape = round!; shape.Dr|aw(); } }\n";
        var (id, offset, text) = await OpenAsync(source);

        Assert.Equal([2, 3], (await service.GoToImplementationAsync(id, offset, Token)).Select(t => t.Position.Line).Order());
        Assert.Equal([2, 3], (await service.GoToImplementationAsync(id, text.IndexOf("IShape", StringComparison.Ordinal), Token)).Select(t => t.Position.Line).Order());
        Assert.Equal(1, Assert.Single(await service.GoToTypeDefinitionAsync(id, text.IndexOf("shape.", StringComparison.Ordinal), Token)).Position.Line);
        Assert.Equal(2, Assert.Single(await service.GoToTypeDefinitionAsync(id, text.IndexOf("round!", StringComparison.Ordinal), Token)).Position.Line);
        Assert.Equal(4, Assert.Single(await service.GoToImplementationAsync(id, text.IndexOf("M(", StringComparison.Ordinal), Token)).Position.Line);
    }

    [Theory]
    [InlineData(".cs", "class A {\nvoid Low() { }\nvoid Mid() { Low(); Low(); new A(); }\nvoid Top() { Mid(); }\nA() { }\n}")]
    [InlineData(".vb", "Class A\nSub Low() : End Sub\nSub Middle() : Low() : Low() : Dim x = New A() : End Sub\nSub Top() : Middle() : End Sub\nSub New() : End Sub\nEnd Class")]
    public async Task CallersAndCalleesAreFound(string extension, string source)
    {
        var (id, _, text) = await OpenAsync(source, extension);
        int mid = text.IndexOf("Mid", StringComparison.Ordinal);

        var callers = await service.GetCallHierarchyAsync(id, mid, incoming: true, Token);
        var callees = await service.GetCallHierarchyAsync(id, mid, incoming: false, Token);

        Assert.Equal(4, Assert.Single(callers!.Nodes).Target.Position.Line);
        Assert.Contains("Top", callers.Nodes[0].Name);
        Assert.Equal([2, 5], callees!.Nodes.Select(node => node.Target.Position.Line).Order());
    }

    [Fact]
    public async Task WorkspaceSymbolsMatchPartsOfNamesInBothLanguages()
    {
        await OpenAsync("namespace Shop { class OrderBook { void OrderBookClose() { } } }");
        await OpenAsync("Class OrderBookView\nEnd Class", ".vb");

        var found = await service.FindWorkspaceSymbolsAsync("OrderBook", Token);

        Assert.Equal(["OrderBook", "OrderBookClose", "OrderBookView"], found.Select(symbol => symbol.Name));
        Assert.Equal(["Shop", "Shop.OrderBook", null], found.Select(symbol => symbol.Container));
        Assert.Contains(await service.FindWorkspaceSymbolsAsync("OBV", Token), symbol => symbol.Name == "OrderBookView");
    }

    [Fact]
    public async Task WorkspaceSymbolsNameTheUsersCodeBeforeAProjectToRead()
    {
        var folder = Directory.CreateTempSubdirectory("od-read-only-symbols-");
        try {
            string library = Path.Combine(folder.FullName, "Library.cs");
            // More than one answer holds, and all of them match better than the user's own.
            File.WriteAllText(library, "class Basket { " + string.Concat(Enumerable.Range(0, 300).Select(i => $"void Basket{i:000}() {{ }} ")) + "}");
            await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(Path.Combine(folder.FullName, "Library.csproj"), "C#", [library], [], [], [], null, null) { IsReadOnly = true }, Token);
            await OpenAsync("class MyBasket { }");

            var found = await service.FindWorkspaceSymbolsAsync("Basket", Token);

            Assert.Equal(["MyBasket", "Basket", "Basket000"], found.Take(3).Select(symbol => symbol.Name));
            Assert.Equal(201, found.Count);
        } finally {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task TheFeaturesCrossTheProcessBoundary()
    {
        using var transport = new RoslynHostProcessTransport(Path.Combine(AppContext.BaseDirectory, "RoslynHost", "ICSharpCode.Roslyn.Host.dll"), TimeSpan.FromSeconds(60));
        using var remote = new RemoteLanguageService(new RemoteRoslynLanguageProtocol(transport), (_, _) => Task.CompletedTask);
        const string source = "class Adder\n{\n    int Add(int first, int second) => 0;\n    void M() { Add(1, 2); Add( 3,4); }\n    override \n}\n";
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynRemote-" + Guid.NewGuid().ToString("N") + ".cs"));
        await remote.UpsertDocumentAsync(id, source, Token);
        int add = source.IndexOf("Add(", StringComparison.Ordinal), call = source.IndexOf("2)", StringComparison.Ordinal);

        var overrides = await remote.GetCompletionsAsync(id, source.IndexOf("override ", StringComparison.Ordinal) + 9, ' ', Token);
        var resolved = await remote.ResolveCompletionAsync(overrides.Items.First(item => item.DisplayText.StartsWith("ToString", StringComparison.Ordinal)), Token);
        Assert.All(overrides.Items, item => Assert.Null(item.Description));
        Assert.Contains("ToString()", resolved.Description);
        Assert.Contains("base.ToString()", resolved.InsertionText);
        Assert.NotNull(resolved.CaretOffset);
        Assert.NotNull(resolved.ReplacementSpan);
        var help = (await remote.GetSignatureHelpAsync(id, call, Token))!.Signatures[0];
        Assert.Equal("int second", help.Label.Substring(help.ParameterStart, help.ParameterLength));
        Assert.Equal(3, (await remote.GetDocumentHighlightsAsync(id, add, Token)).Count);
        Assert.NotEmpty((await remote.GetFoldingRangesAsync(id, Token))!);
        Assert.Equal(["first:", "second:", "first:", "second:"], (await remote.GetInlayHintsAsync(id, Token)).Select(hint => hint.Text));
        Assert.Single(await remote.GoToImplementationAsync(id, add, Token));
        Assert.Single(await remote.GoToTypeDefinitionAsync(id, source.IndexOf("Adder", StringComparison.Ordinal), Token));
        Assert.Equal(2, (await remote.GetCallHierarchyAsync(id, add, true, Token))!.Nodes.Count);
        Assert.Single((await remote.GetCallHierarchyAsync(id, source.IndexOf("M()", StringComparison.Ordinal), false, Token))!.Nodes);
        Assert.Contains(await remote.FindWorkspaceSymbolsAsync("Adder", Token), symbol => symbol.Name == "Adder");
        Assert.NotEmpty(await remote.FormatOnTypeAsync(id, source.IndexOf("3,4);", StringComparison.Ordinal) + 5, ';', Token));
        var typing = await remote.CompleteTypingAsync(id, source.IndexOf("{", StringComparison.Ordinal) + 1, '{', new TypingOptions(true, false, 4), Token);
        Assert.Null(typing);
        await remote.UpsertDocumentAsync(id, "class A\n{\n", Token);
        typing = await remote.CompleteTypingAsync(id, 10, '\n', new TypingOptions(true, false, 4), Token);
        Assert.Equal(("    \n}", 14), (Assert.Single(typing!.Edits).NewText, typing.CaretOffset));
    }

    [Theory]
    [InlineData("class A\n{\n    void M()\n    {\n        int  x=1;|\n        int  y=2;\n    }\n}\n", ';', "class A\n{\n    void M()\n    {\n        int x = 1;\n        int  y=2;\n    }\n}\n")]
    [InlineData("class A\n{\n\tvoid M()\n\t{\n\t\tif(true){\n\t\treturn;\n\t\t}|\n\t}\n}\n", '}', "class A\n{\n\tvoid M()\n\t{\n\t\tif (true)\n\t\t{\n\t\t\treturn;\n\t\t}\n\t}\n}\n")]
    [InlineData("class A\n{\n    void M() { for (int  i=0;| ) { } }\n}\n", ';', null)]
    [InlineData("class A\n{\n    void  M(){ }\n}|\n", '}', null)]
    [InlineData("class A\n{\n    void M()\n    {\n        if (true)\n        {\n            int  x = ;\n            }|\n    }\n}\n", '}', "class A\n{\n    void M()\n    {\n        if (true)\n        {\n            int  x = ;\n        }\n    }\n}\n")]
    [InlineData("class A\n{\n    string  s=\"a;|\";\n}\n", ';', null)]
    public async Task TypingFormatsWhatWasFinished(string source, char typed, string? expected)
    {
        var (id, offset, text) = await OpenAsync(source);
        Assert.Equal(expected ?? text, Apply(text, await service.FormatOnTypeAsync(id, offset, typed, Token)));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task FormattingKeepsTheLineEndsOfTheFile(string lineEnd)
    {
        var expected = "class A\n{\n    void M()\n    {\n        if (true)\n        {\n            return;\n        }\n    }\n}\n".Replace("\n", lineEnd);
        var (id, offset, text) = await OpenAsync("class A\n{\n    void M()\n    {\n        if(true){\n        return;\n        }|\n    }\n}\n".Replace("\n", lineEnd));

        Assert.Equal(expected, Apply(text, await service.FormatOnTypeAsync(id, offset, '}', Token)));
        Assert.Equal(expected, Apply(text, await service.FormatAsync(id, null, Token)));
    }

    /// <summary>Without an .editorconfig the editor's indentation size counts, as it does for Enter.</summary>
    [Theory]
    [InlineData(2, false, "class A\n{\n  void M()\n  {\n    return;\n  }\n}\n")]
    [InlineData(4, true, "class A\n{\n\tvoid M()\n\t{\n\t\treturn;\n\t}\n}\n")]
    public async Task FormattingFollowsTheEditor(int size, bool tabs, string expected)
    {
        var editor = new TypingOptions(true, tabs, size);
        var (id, offset, text) = await OpenAsync("class A\n{\nvoid M()\n{\nreturn;\n}|\n}\n");

        Assert.Equal(expected, Apply(text, await service.FormatAsync(id, null, editor, Token)));
        Assert.Contains(expected.Split('\n')[4], Apply(text, await service.FormatOnTypeAsync(id, offset, '}', editor, Token)).Split('\n'));
    }

    /// <summary>Roslyn measures from a token of a line above, which stands behind tabs here.</summary>
    [Theory]
    [InlineData("class A\n{\n\tvoid M()\n\t{\n\t\tif (true) {\n\t\t\treturn;\n\t\t}\n|\n\t}\n}\n", "\t\t")]
    [InlineData("class A\n{\n\tvoid M()\n\t{\n\t\treturn;\n|\n\t}\n}\n", "\t\t")]
    [InlineData("class A\n{\n\tvoid M()\n\t{\n\t\tif (true)\n|\n\t}\n}\n", "\t\t\t")]
    [InlineData("class A\n{\n\tvoid M()\n\t{\n\t}\n|\n}\n", "\t")]
    public async Task EnterKeepsTheTabs(string source, string expected)
    {
        var (id, offset, text) = await OpenAsync(source);

        var typing = await service.CompleteTypingAsync(id, offset, '\n', new TypingOptions(true, true, 4), Token);

        Assert.Equal(text.Insert(offset, expected), Apply(text, typing!.Edits));
    }

    /// <summary>In the order of the list, so that Enter takes the type whose name was typed.</summary>
    [Fact]
    public async Task ATypeComesBeforeTheLongerNamesInACref()
    {
        var (id, offset, _) = await OpenAsync("using System;\n/// <summary><see cref=\"Conso|\"/></summary>\nclass A { }\n");

        var result = await service.GetCompletionsAsync(id, offset, Token);

        var names = result.Items.OrderBy(item => item.SortText, StringComparer.Ordinal).Where(item => item.DisplayText.StartsWith("Conso", StringComparison.Ordinal)).ToArray();
        Assert.True(names[0].DisplayText == "Console", string.Join("\n", names.Select(item => item.DisplayText + " | " + item.SortText + " | " + item.FilterText)));
    }

    /// <summary>Edit > Format > Indent takes only the indentation from the formatter.</summary>
    [Fact]
    public async Task IndentingChangesNothingButTheIndentation()
    {
        var (id, _, text) = await OpenAsync("class A\n{\nvoid M()\n{\nif(true){\nvar s = \"\"\"\n    x\n    \"\"\";\n}\n}\n}\n");
        var lines = new TextSpan(new TextPosition(1, 1), new TextPosition(11, 2));

        var edits = ICSharpCode.SharpDevelop.Editor.Commands.DocumentFormatter.GetIndentation(text, await service.FormatAsync(id, lines, Token), 1, 11);

        Assert.Equal("class A\n{\n    void M()\n    {\n        if(true){\n            var s = \"\"\"\n    x\n    \"\"\";\n        }\n    }\n}\n", Apply(text, edits));
    }

    /// <summary>The build turns CS1701 off by itself, also where the project has a NoWarn of its own (Windows Forms for .NET 10 on .NET 11).</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("CS0169;ABC001")]
    public async Task ReferencesBuiltForAnOlderVersionAreNoWarning(string? noWarn)
    {
        var folder = Directory.CreateTempSubdirectory("roslyn-reference-version-");
        try {
            string file = Path.Combine(folder.FullName, "A.cs"), project = Path.Combine(folder.FullName, "A.csproj");
            var platform = ManagedReferences.TrustedPlatform().ToArray();
            string older = Library("1", "Basis", "public class Basis { }"), newer = Library("2", "Basis", "public class Basis { }");
            string user = Library("1", "User", "public class User : Basis { }", older);
            await File.WriteAllTextAsync(file, "class A { User user = new User(); Basis basis = new User(); }", Token);
            await service.LoadProjectAsync(new LanguageServiceProjectSnapshot(project, "C#", [file], [.. platform, newer, user], [], [], null, null) { OutputType = "Library", NoWarn = noWarn }, Token);

            var compilation = await service.GetProjectCompilationAsync(project, null, Token);

            Assert.DoesNotContain(compilation!.GetDiagnostics(Token), diagnostic => diagnostic.Id is "CS1701" or "CS0012" or "CS0246");

            string Library(string version, string name, string source, params string[] references)
            {
                var path = Path.Combine(Directory.CreateDirectory(Path.Combine(folder.FullName, version)).FullName, name + ".dll");
                var key = typeof(object).Assembly.GetName().GetPublicKey()!;
                using var output = File.Create(path);
                var result = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(name,
                    [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText($"[assembly: System.Reflection.AssemblyVersion(\"{version}.0.0.0\")] {source}", cancellationToken: Token)],
                    platform.Concat(references).Select(reference => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(reference)),
                    new(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary, publicSign: true, cryptoPublicKey: [.. key])).Emit(output, cancellationToken: Token);
                Assert.True(result.Success, string.Join("\n", result.Diagnostics));
                return path;
            }
        } finally {
            folder.Delete(true);
        }
    }
}
