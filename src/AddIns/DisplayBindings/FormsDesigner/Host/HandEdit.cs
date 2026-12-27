using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Code in InitializeComponent that no designer writes. It is found only to warn the user, so what is doubtful is not reported:
/// a false alarm in a form that nobody touched is worse than a gap.</summary>
static class HandEdit
{
	/// <summary>The first such place: its line, counted from 1, and the word it starts with ("#if", "for"). Null when there is none.</summary>
	public static (int Line, string Code)? Find(string text, bool visualBasic)
	{
		SyntaxNode root = visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot() : CSharpSyntaxTree.ParseText(text).GetRoot();
		var method = root.DescendantNodes().FirstOrDefault(node => node switch {
			MethodDeclarationSyntax csharp => csharp.Identifier.ValueText == "InitializeComponent",
			VbSyntax.MethodBlockSyntax basic => basic.SubOrFunctionStatement.Identifier.ValueText.Equals("InitializeComponent", StringComparison.OrdinalIgnoreCase),
			_ => false
		});
		// Behind the head of the method: the region that Visual Studio puts around it begins before that.
		var start = method switch {
			MethodDeclarationSyntax { Body: { } body } => body.OpenBraceToken.Span.End,
			VbSyntax.MethodBlockSyntax basic => basic.BlockStatement.Span.End,
			_ => -1
		};
		if (start < 0) return null;
		var found = method!.DescendantNodes().Where(node => node.SpanStart >= start).Select(node => (node.SpanStart, Code: CodeOf(node)))
			.Concat(method.DescendantTrivia().Where(trivia => trivia.IsDirective && trivia.SpanStart >= start && trivia.SpanStart < method.Span.End)
				.Select(trivia => (trivia.SpanStart, Code: CodeOf(trivia))))
			.Where(item => item.Code != null).OrderBy(item => item.SpanStart).FirstOrDefault();
		return found.Code == null ? null : (root.SyntaxTree.GetLineSpan(new(found.SpanStart, 0)).StartLinePosition.Line + 1, found.Code);
	}

	static string? CodeOf(SyntaxTrivia directive) => directive.GetStructure() switch {
		null or PragmaWarningDirectiveTriviaSyntax or PragmaChecksumDirectiveTriviaSyntax or NullableDirectiveTriviaSyntax
			or VbSyntax.DisableWarningDirectiveTriviaSyntax or VbSyntax.EnableWarningDirectiveTriviaSyntax => null,
		var structure => string.Concat(structure.DescendantTokens().Take(2).Select(token => token.Text))
	};

	static string? CodeOf(SyntaxNode node) => node switch {
		IfStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or UsingStatementSyntax
			or TryStatementSyntax or SwitchStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }
			or VbSyntax.MultiLineIfBlockSyntax or VbSyntax.SingleLineIfStatementSyntax or VbSyntax.ForOrForEachBlockSyntax or VbSyntax.WhileBlockSyntax
			or VbSyntax.DoLoopBlockSyntax or VbSyntax.UsingBlockSyntax or VbSyntax.TryBlockSyntax or VbSyntax.SelectBlockSyntax
			or VbSyntax.LambdaExpressionSyntax or AnonymousMethodExpressionSyntax => node.GetFirstToken().Text,
		LocalFunctionStatementSyntax function => function.Identifier.Text + "()",
		LambdaExpressionSyntax => "=>",
		InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Items" } },
			ArgumentList.Arguments: [_, var check] } when IsCheck(check.Expression.ToString(), StringComparison.Ordinal) => "Items.Add",
		VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Name: var add, Expression: VbSyntax.MemberAccessExpressionSyntax { Name: var items } },
			ArgumentList.Arguments: [_, var check] } when IsBasic(add, "Add") && IsBasic(items, "Items") && IsCheck(check.GetExpression()?.ToString(), StringComparison.OrdinalIgnoreCase) => "Items.Add",
		_ => null
	};

	static bool IsBasic(VbSyntax.SimpleNameSyntax name, string expected) => name.Identifier.ValueText.Equals(expected, StringComparison.OrdinalIgnoreCase);

	/// <summary>The state of an item of a CheckedListBox. The designer has no place for it, and loses it when it writes the items.</summary>
	static bool IsCheck(string? value, StringComparison comparison)
		=> value != null && (value.Equals("true", comparison) || value.Equals("false", comparison)
			|| value.StartsWith("CheckState.", comparison) || value.Contains(".CheckState.", comparison));
}
