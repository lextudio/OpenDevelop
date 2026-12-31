using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The document outline feeds the OpenLens anchors, so a type nobody wrote must not appear in it.</summary>
public class RoslynDocumentOutlineTests
{
    static async Task<IReadOnlyList<DocumentOutlineNode>> OutlineAsync(string source)
    {
        using var service = new CSharpVBLanguageService();
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynOutline-" + Guid.NewGuid().ToString("N") + ".cs"));
        await service.UpsertDocumentAsync(id, source, TestContext.Current.CancellationToken);
        return await service.GetDocumentOutlineAsync(id, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TopLevelStatementsDoNotListTheCompilerGeneratedProgramType()
    {
        var outline = await OutlineAsync("System.Console.WriteLine(1);\nstatic int Twice(int x) => x * 2;\n");

        Assert.DoesNotContain(outline, node => node.Name == "Program");
    }

    [Fact]
    public async Task AnExplicitProgramTypeIsStillListedWithItsMembers()
    {
        var outline = await OutlineAsync("class Program\n{\n    static void Main() { }\n}\n");

        var program = Assert.Single(outline, node => node.Name == "Program");
        Assert.Contains(program.Children, member => member.Name.StartsWith("Main", StringComparison.Ordinal));
    }

    /// <summary>Extract Interface formatted the whole class anew, and in VB it took the interfaces away that the class had.</summary>
    [Theory]
    [InlineData(".cs", "class A\r\n{\r\n  public  void F( ) { }\r\n}\r\n", "class A", "class A : IA")]
    [InlineData(".cs", "class A<T>(int x) where T : class { public  int F() => x; }", "(int x)", "(int x) : IA")]
    [InlineData(".cs", "class A : System.IDisposable // first\n{ public  void Dispose() { } }", "IDisposable", "IDisposable, IA")]
    [InlineData(".vb", "Class A ' first\n  Public  Sub F()\n  End Sub\nEnd Class\n", "' first\n", "' first\n  Implements IA\n")]
    [InlineData(".vb", "Class A\n    Inherits System.Exception\n    Public  Sub F()\n    End Sub\nEnd Class\n", "Exception\n", "Exception\n    Implements IA\n")]
    [InlineData(".vb", "Class A\n    Implements System.IDisposable\n    Public  Sub F() Implements System.IDisposable.Dispose\n    End Sub\nEnd Class\n", "IDisposable\n", "IDisposable, IA\n")]
    public async Task ExtractInterfaceChangesOnlyTheHeadOfTheClass(string extension, string source, string before, string after)
    {
        var token = TestContext.Current.CancellationToken;
        using var service = new CSharpVBLanguageService();
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynExtract-" + Guid.NewGuid().ToString("N") + extension));
        await service.UpsertDocumentAsync(id, source, token);
        var offset = source.IndexOf(" A", StringComparison.Ordinal) + 1;
        var info = await service.GetExtractInterfaceInfoAsync(id, offset, token);

        var result = await service.ExtractInterfaceAsync(id, offset, "IA", info!.Members.Select(member => member.Id).ToArray(), true, false, token);

        var edit = Assert.Single(Assert.Single(result!.Edits).Value);
        Assert.Equal(edit.Span.Start, edit.Span.End);
        var lines = source.Split('\n');
        var place = lines.Take(edit.Span.Start.Line - 1).Sum(line => line.Length + 1) + edit.Span.Start.Column - 1;
        Assert.Equal(source.Replace(before, after), source.Insert(place, edit.NewText));
    }

    /// <summary>A second interface of a name that the namespace has is an error at once.</summary>
    [Theory]
    [InlineData(".cs", "namespace N { class A { public void F() { } } interface IA { } interface IB<T> { } namespace IC { } }\nnamespace M { interface ID { } }\nfile class IE { }")]
    [InlineData(".vb", "Namespace N\nClass A\nPublic Sub F()\nEnd Sub\nEnd Class\nInterface IA\nEnd Interface\nInterface IB(Of T)\nEnd Interface\nNamespace IC\nClass C\nEnd Class\nEnd Namespace\nEnd Namespace\nNamespace M\nInterface ID\nEnd Interface\nEnd Namespace")]
    public async Task ExtractInterfaceNamesWhatTheNamespaceHas(string extension, string source)
    {
        var token = TestContext.Current.CancellationToken;
        using var service = new CSharpVBLanguageService();
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynExtract-" + Guid.NewGuid().ToString("N") + extension));
        await service.UpsertDocumentAsync(id, source, token);

        var info = await service.GetExtractInterfaceInfoAsync(id, source.IndexOf(" A", StringComparison.Ordinal) + 1, token);

        Assert.Equal(["A", "IA", "IC"], info!.TakenNames.Order());
    }

    /// <summary>The lens shows the number of places that Find References lists, and ends the search at the limit.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(99)]
    [InlineData(150)]
    public async Task TheLensCountsWhatFindReferencesLists(int uses)
    {
        var token = TestContext.Current.CancellationToken;
        using var service = new CSharpVBLanguageService();
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynLens-" + Guid.NewGuid().ToString("N") + ".cs"));
        // "new Used()" is a use of the class and of its constructor, at one place.
        var source = "class Used { }\nclass User\n{\n" + string.Concat(Enumerable.Range(0, uses).Select(i => $"    object f{i} = new Used();\n")) + "}\n";
        await service.UpsertDocumentAsync(id, source, token);

        var lens = Assert.Single((await service.GetLensDocumentAsync(id, token)).Anchors, anchor => anchor.DisplayName == "Used");
        var found = await service.FindReferencesAsync(id, source.IndexOf("Used", StringComparison.Ordinal), token);
        Assert.Equal(uses, found!.References.Count);
        Assert.Equal(Math.Min(uses, LensAnchorResult.ReferenceCountLimit), lens.ReferenceCount);
    }

    /// <summary>A form and its designer file: the designer's part comes first, and its line 2 is another statement in the form's file.</summary>
    [Theory]
    [InlineData(".vb", "' Designer\nPartial Class F\n    Inherits System.Exception\nEnd Class\n",
        "Public Class F\n    Inherits System.Exception\n    Dim other As F\nEnd Class\n")]
    [InlineData(".cs", "// Designer\npartial class F : System.Exception {\n}\n",
        "public partial class F\n    : System.Exception {\n    F other;\n}\n")]
    public async Task APartialTypeIsAtItsNameInTheFileThatIsShown(string extension, string designer, string code)
    {
        var token = TestContext.Current.CancellationToken;
        using var service = new CSharpVBLanguageService();
        var name = Path.Combine(Path.GetTempPath(), "RoslynOutline-" + Guid.NewGuid().ToString("N"));
        var (designerId, id) = (new DocumentId(name + ".Designer" + extension), new DocumentId(name + extension));
        await service.UpsertDocumentAsync(designerId, designer, token);
        await service.UpsertDocumentAsync(id, code, token);

        foreach (var (document, line) in new[] { (id, 1), (designerId, 2) })
        {
            var type = Assert.Single(await service.GetDocumentOutlineAsync(document, token));
            Assert.Equal(line, type.Span.Start.Line);
            var lens = Assert.Single((await service.GetLensDocumentAsync(document, token)).Anchors, anchor => anchor.DisplayName == "F");
            Assert.Equal((line, 1), (lens.Range.Start.Line, lens.ReferenceCount));
        }
    }
}
