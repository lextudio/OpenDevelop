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
		var fields = Fields(method!.Parent!);
		var found = method.DescendantNodes().Where(node => node.SpanStart >= start).Select(node => (node.SpanStart, Code: CodeOf(node, fields)))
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

	static string? CodeOf(SyntaxNode node, HashSet<string> fields) => node switch {
		IfStatementSyntax or ForStatementSyntax or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax or UsingStatementSyntax
			or TryStatementSyntax or SwitchStatementSyntax or LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }
			or VbSyntax.MultiLineIfBlockSyntax or VbSyntax.SingleLineIfStatementSyntax or VbSyntax.ForOrForEachBlockSyntax or VbSyntax.WhileBlockSyntax
			or VbSyntax.DoLoopBlockSyntax or VbSyntax.UsingBlockSyntax or VbSyntax.TryBlockSyntax or VbSyntax.SelectBlockSyntax
			or VbSyntax.LambdaExpressionSyntax or AnonymousMethodExpressionSyntax => node.GetFirstToken().Text,
		LocalFunctionStatementSyntax function => function.Identifier.Text + "()",
		LambdaExpressionSyntax => "=>",
		ImplicitArrayCreationExpressionSyntax array when HoldsComponents(array, array.Initializer.Expressions, fields) => "new[]",
		CollectionExpressionSyntax list when HoldsComponents(list, list.Elements.OfType<ExpressionElementSyntax>().Select(element => element.Expression), fields) => "[...]",
		VbSyntax.CollectionInitializerSyntax { Parent: not (VbSyntax.ArrayCreationExpressionSyntax or VbSyntax.ObjectCollectionInitializerSyntax or VbSyntax.CollectionInitializerSyntax) } list
			when HoldsComponents(list, list.Initializers, fields) => "{...}",
		_ => null
	};

	/// <summary>Whether a list without a type is one of components: what "Controls.AddRange" takes, or fields of the form.</summary>
	static bool HoldsComponents(SyntaxNode list, IEnumerable<SyntaxNode> elements, HashSet<string> fields)
		=> list.Parent?.Parent?.Parent switch {
			InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddRange" } call } => LastName(call.Expression) == "Controls",
			VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax call }
				when call.Name.Identifier.ValueText.Equals("AddRange", StringComparison.OrdinalIgnoreCase) => "Controls".Equals(LastName(call.Expression), StringComparison.OrdinalIgnoreCase),
			_ => false
		} || elements.Any(element => FieldName(element) is { } name && fields.Contains(name));

	static string? LastName(SyntaxNode? node) => node switch {
		IdentifierNameSyntax name => name.Identifier.ValueText,
		MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
		VbSyntax.IdentifierNameSyntax name => name.Identifier.ValueText,
		VbSyntax.MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
		_ => null
	};

	/// <summary>The name in "button1", "this.button1" or "Me.button1".</summary>
	static string? FieldName(SyntaxNode element)
		=> element is MemberAccessExpressionSyntax { Expression: not ThisExpressionSyntax } or VbSyntax.MemberAccessExpressionSyntax { Expression: not VbSyntax.MeExpressionSyntax }
			? null : LastName(element);

	/// <summary>The fields of the form that can be components: not texts, numbers and arrays.</summary>
	static HashSet<string> Fields(SyntaxNode type) => type switch {
		TypeDeclarationSyntax csharp => csharp.Members.OfType<FieldDeclarationSyntax>()
			.Where(field => field.Declaration.Type is NameSyntax and not IdentifierNameSyntax { Identifier.ValueText: "String" })
			.SelectMany(field => field.Declaration.Variables).Select(variable => variable.Identifier.ValueText).ToHashSet(StringComparer.Ordinal),
		VbSyntax.TypeBlockSyntax basic => basic.Members.OfType<VbSyntax.FieldDeclarationSyntax>().SelectMany(field => field.Declarators)
			.Where(declarator => declarator.AsClause is VbSyntax.SimpleAsClauseSyntax { Type: VbSyntax.NameSyntax } or VbSyntax.AsNewClauseSyntax)
			.SelectMany(declarator => declarator.Names).Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.OrdinalIgnoreCase),
		_ => []
	};
}
