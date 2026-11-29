using ICSharpCode.SharpDevelop.LanguageServices;
using ICSharpCode.SharpDevelop.LanguageServices.Roslyn;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The Roslyn backend's code actions through the public service API (the path of the light bulb and of
/// od.code-actions / od.apply-code-action): quick fixes, refactorings, and actions that are containers of nested actions.
/// </summary>
public class RoslynCodeActionTests
{
    const string InvertIfSource =
        "class C\n{\n    void M(int x)\n    {\n        if (x > 0)\n        {\n            System.Console.WriteLine(1);\n        }\n        else\n        {\n            System.Console.WriteLine(2);\n        }\n    }\n}\n";

    // Line 5 uses List<int> with no using in scope, so the fixes for CS0246 apply at column 24.
    const string MissingUsingSource =
        "class C\n{\n    void M()\n    {\n        var x = new List<int>();\n    }\n}\n";

    static async Task<(CSharpVBLanguageService Service, DocumentId Id)> OpenAsync(string source)
    {
        var service = new CSharpVBLanguageService();
        var id = new DocumentId(Path.Combine(Path.GetTempPath(), "RoslynCodeActions-" + Guid.NewGuid().ToString("N") + ".cs"));
        await service.UpsertDocumentAsync(id, source, TestContext.Current.CancellationToken);
        return (service, id);
    }

    static TextSpan Caret(int line, int column) => new(new TextPosition(line, column), new TextPosition(line, column));


    static int Offset(string text, TextPosition position)
    {
        int offset = 0;
        for (int line = 1; line < position.Line; line++)
            offset = text.IndexOf('\n', offset) + 1;
        return offset + position.Column - 1;
    }

    /// <summary>The edits are positions in the original text; apply them back to front.</summary>
    static string Apply(string text, IReadOnlyList<TextEdit> edits)
    {
        foreach (var edit in edits.OrderByDescending(e => Offset(text, e.Span.Start)))
        {
            int start = Offset(text, edit.Span.Start);
            int end = Offset(text, edit.Span.End);
            text = text.Substring(0, start) + edit.NewText + text.Substring(end);
        }
        return text;
    }

    [Fact]
    public async Task Refactoring_IsListedWithoutADiagnostic_AndApplies()
    {
        var (service, id) = await OpenAsync(InvertIfSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 10), token);

            var invert = Assert.Single(actions, a => a.Title == "Invert if");
            Assert.Contains("|refactor:", invert.Id);
            var edits = Assert.Single(await service.ApplyCodeActionAsync(id, invert.Id, token)).Value;
            var changed = Apply(InvertIfSource, edits);
            Assert.Contains("if (x <= 0)", changed);
            Assert.Contains("WriteLine(2);", changed.Substring(0, changed.IndexOf("else", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task QuickFix_IsStillListedAndApplies()
    {
        var (service, id) = await OpenAsync(MissingUsingSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 24), token);

            var addUsing = Assert.Single(actions, a => a.Title == "using System.Collections.Generic;");
            Assert.Contains("|fix:", addUsing.Id);
            var edits = Assert.Single(await service.ApplyCodeActionAsync(id, addUsing.Id, token)).Value;
            Assert.StartsWith("using System.Collections.Generic;", Apply(MissingUsingSource, edits));
        }
    }

    [Fact]
    public async Task NestedActions_AreListedAsLeavesAndApply()
    {
        var (service, id) = await OpenAsync(MissingUsingSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 24), token);

            // "Generate type 'List'" is a container: only its leaves are offered, and a leaf applies.
            Assert.DoesNotContain(actions, a => a.Title == "Generate type 'List'");
            var nested = Assert.Single(actions, a => a.Title == "Generate type 'List' > Generate nested class 'List'");
            var edits = Assert.Single(await service.ApplyCodeActionAsync(id, nested.Id, token)).Value;
            Assert.Contains("class List", Apply(MissingUsingSource, edits));
        }
    }

    [Fact]
    public async Task EveryListedAction_HasAUniqueId_AndAppliesWithoutThrowing()
    {
        var (service, id) = await OpenAsync(MissingUsingSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 24), token);

            Assert.True(actions.Count >= 4, string.Join("\n", actions.Select(a => a.Title)));
            Assert.Equal(actions.Count, actions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count());
            Assert.All(actions, a => Assert.Matches(@"\|(fix|refactor):", a.Id));
            foreach (var action in actions)
                await service.ApplyCodeActionAsync(id, action.Id, token);
        }
    }

    [Fact]
    public async Task ActionThatOpensADialog_IsNotListed()
    {
        var (service, id) = await OpenAsync(MissingUsingSource);
        using (service)
        {
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 24), TestContext.Current.CancellationToken);

            // Roslyn titles these with an ellipsis ("Generate new type..."); applying one throws for want of a dialog service.
            Assert.DoesNotContain(actions, a => a.Title.EndsWith("...", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ActionThatCreatesAFile_ReportsNoEditsInsteadOfAHalfApplication()
    {
        var (service, id) = await OpenAsync(MissingUsingSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(5, 24), token);

            var newFile = Assert.Single(actions, a => a.Title == "Generate type 'List' > Generate class 'List' in new file");
            Assert.Empty(await service.ApplyCodeActionAsync(id, newFile.Id, token));
        }
    }

    [Fact]
    public async Task ActionIdFromEarlierText_IsStale()
    {
        var (service, id) = await OpenAsync(InvertIfSource);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var invert = Assert.Single(await service.GetCodeActionsAsync(id, Caret(5, 10), token), a => a.Title == "Invert if");
            await service.UpsertDocumentAsync(id, InvertIfSource + "// edited\n", token);

            await Assert.ThrowsAsync<StaleCodeActionException>(() => service.ApplyCodeActionAsync(id, invert.Id, token));
        }
    }

    [Fact]
    public async Task RoslynatorRefactoring_IsOffered_AndApplies()
    {
        // "Comment out class" is a Roslynator refactoring; Roslyn itself has none of that name.
        const string source = "class C\n{\n    void M()\n    {\n    }\n}\n";
        var (service, id) = await OpenAsync(source);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(2, 1), token);

            var comment = Assert.Single(actions, a => a.Title == "Comment out class");
            var edits = Assert.Single(await service.ApplyCodeActionAsync(id, comment.Id, token)).Value;
            Assert.Contains("//", Apply(source, edits));
        }
    }

    [Fact]
    public async Task RoslynatorCodeFix_IsOfferedForACompilerDiagnostic_AndApplies()
    {
        // CS0500: an abstract member cannot have a body. Roslynator's fix removes the body.
        const string source = "abstract class A\n{\n    public abstract void F() { }\n}\n";
        var (service, id) = await OpenAsync(source);
        using (service)
        {
            var token = TestContext.Current.CancellationToken;
            var actions = await service.GetCodeActionsAsync(id, Caret(3, 26), token);

            var removeBody = Assert.Single(actions, a => a.Title == "Remove body");
            var edits = Assert.Single(await service.ApplyCodeActionAsync(id, removeBody.Id, token)).Value;
            Assert.Contains("public abstract void F();", Apply(source, edits));
        }
    }
}
