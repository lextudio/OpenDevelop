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
}
