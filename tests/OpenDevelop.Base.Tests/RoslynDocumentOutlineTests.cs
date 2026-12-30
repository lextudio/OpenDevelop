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
