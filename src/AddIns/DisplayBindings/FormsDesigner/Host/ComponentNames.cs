using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Where InitializeComponent names a component: the name stands alone or directly after "this." or "Me.". The same name as a member of
/// something else ("b.Image" beside a component Image), as a type, or as a local variable is not the component.</summary>
static class ComponentNames
{
	/// <summary>The uses of the component in a method.</summary>
	public static IEnumerable<SyntaxNode> Uses(SyntaxNode method, string name)
	{
		var comparison = method.Language == LanguageNames.VisualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var isHidden = Locals(method).Any(local => local.Equals(name, comparison));
		return method.DescendantNodes().Where(node => NameOf(node) is { } identifier && identifier.ValueText.Equals(name, comparison)
			&& (IsAfterThis(node) || !isHidden && StandsAlone(node)));
	}

	static SyntaxToken? NameOf(SyntaxNode node) => node switch {
		IdentifierNameSyntax csharp => csharp.Identifier,
		VbSyntax.IdentifierNameSyntax basic => basic.Identifier,
		_ => null
	};

	static IEnumerable<string> Locals(SyntaxNode method) => method.DescendantNodes().Select(node => node switch {
		VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
		ParameterSyntax parameter => parameter.Identifier.ValueText,
		VbSyntax.ModifiedIdentifierSyntax variable => variable.Identifier.ValueText,
		_ => ""
	});

	static bool IsAfterThis(SyntaxNode node) => node.Parent switch {
		MemberAccessExpressionSyntax access => access.Name == node && access.Expression is ThisExpressionSyntax,
		VbSyntax.MemberAccessExpressionSyntax access => access.Name == node && access.Expression is VbSyntax.MeExpressionSyntax,
		_ => false
	};

	internal static bool StandsAlone(SyntaxNode node) => node.Parent switch {
		MemberAccessExpressionSyntax access => access.Expression == node,
		VbSyntax.MemberAccessExpressionSyntax access => access.Expression == node,
		MemberBindingExpressionSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax => false,
		InvocationExpressionSyntax call => call.Expression != node,
		// new TreeNode("a") { Name = "b" }
		AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left != node,
		VbSyntax.QualifiedNameSyntax or VbSyntax.NameColonEqualsSyntax or VbSyntax.SimpleAsClauseSyntax or VbSyntax.GetTypeExpressionSyntax
			or VbSyntax.TypeArgumentListSyntax or VbSyntax.ArrayTypeSyntax or VbSyntax.NullableTypeSyntax => false,
		VbSyntax.NamedFieldInitializerSyntax initializer => initializer.Name != node,
		VbSyntax.ObjectCreationExpressionSyntax creation => creation.Type != node,
		VbSyntax.ArrayCreationExpressionSyntax creation => creation.Type != node,
		VbSyntax.CastExpressionSyntax cast => cast.Type != node,
		_ => node is not IdentifierNameSyntax csharp || !SyntaxFacts.IsInTypeOnlyContext(csharp)
	};

	/// <summary>The method without the statements of a component. Out of a list with others, as in AddRange, only the component itself goes.</summary>
	public static T RemoveStatements<T>(T method, string name) where T : SyntaxNode
	{
		while (Uses(method, name).Select(WithoutElement).FirstOrDefault(change => change != null) is var (list, shorter))
			method = method.ReplaceNode(list, shorter);
		// A method body is a statement too, and stays.
		return method.RemoveNodes(Uses(method, name).SelectMany(use => use.Ancestors().TakeWhile(node => node != method))
			.Where(node => node is StatementSyntax and not BlockSyntax or VbSyntax.StatementSyntax).Distinct().ToArray(), SyntaxRemoveOptions.KeepNoTrivia)!;
	}

	/// <summary>A call without the component that it is given, as in Controls.AddRange, or null when it was given only that. The call stays as it
	/// is when it is about another component.</summary>
	/// <param name="uses">The <see cref="Uses"/> of the component in the method.</param>
	public static T? WithoutArgument<T>(T call, SyntaxNode firstArgument, IEnumerable<SyntaxNode> uses) where T : SyntaxNode
	{
		foreach (var use in uses.Where(use => call.Span.Contains(use.Span)))
			if (WithoutElement(use) is var (list, shorter)) return call.ReplaceNode(list, shorter);
			else if (firstArgument.Span.Contains(use.Span)) return null;
		return call;
	}

	/// <summary>The list with several elements in which this use is one, and the same without it.</summary>
	static (SyntaxNode List, SyntaxNode Shorter)? WithoutElement(SyntaxNode use)
	{
		var element = use;
		if (IsAfterThis(element)) element = element.Parent!;
		while (element.Parent is ParenthesizedExpressionSyntax or VbSyntax.ParenthesizedExpressionSyntax
			|| element.Parent is CastExpressionSyntax cast && cast.Expression == element || element.Parent is VbSyntax.CastExpressionSyntax vbCast && vbCast.Expression == element)
			element = element.Parent;
		switch (element.Parent) {
			case InitializerExpressionSyntax { Expressions.Count: > 1 } list:
				var shorter = list.WithExpressions(list.Expressions.Remove((ExpressionSyntax)element));
				// "new Control[2] { a, b }": without a size it is the number of elements.
				return list.Parent is ArrayCreationExpressionSyntax { Type: { RankSpecifiers: [{ Sizes: [not OmittedArraySizeExpressionSyntax] } rank, ..] } type } array
					? (array, array.WithInitializer(shorter).WithType(type.ReplaceNode(rank, rank.WithSizes(SyntaxFactory.SingletonSeparatedList<ExpressionSyntax>(SyntaxFactory.OmittedArraySizeExpression())))))
					: (list, shorter);
			case ExpressionElementSyntax { Parent: CollectionExpressionSyntax { Elements.Count: > 1 } list } item:
				return (list, list.WithElements(list.Elements.Remove(item)));
			case ArgumentSyntax { Parent: ArgumentListSyntax { Arguments.Count: > 1, Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddRange" } } } list } argument:
				return (list, list.WithArguments(list.Arguments.Remove(argument)));
			case VbSyntax.CollectionInitializerSyntax { Initializers.Count: > 1 } list:
				var vbShorter = list.WithInitializers(list.Initializers.Remove((VbSyntax.ExpressionSyntax)element));
				return list.Parent is VbSyntax.ArrayCreationExpressionSyntax { ArrayBounds.Arguments.Count: 1 } vbArray
					? (vbArray, vbArray.WithInitializer(vbShorter).WithArrayBounds(Vb.SyntaxFactory.ArgumentList().WithTrailingTrivia(vbArray.ArrayBounds!.GetTrailingTrivia())))
					: (list, vbShorter);
			case VbSyntax.SimpleArgumentSyntax { Parent: VbSyntax.ArgumentListSyntax { Arguments.Count: > 1, Parent: VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax vbCall } } list } argument
				when vbCall.Name.Identifier.ValueText.Equals("AddRange", StringComparison.OrdinalIgnoreCase):
				return (list, list.WithArguments(list.Arguments.Remove(argument)));
			default:
				return null;
		}
	}

	/// <summary>What a call of AddRange adds, in each spelling: "new Control[] { a, b }", "new[] { a, b }", "[a, b]", "a, b", and "{a, b}" in
	/// Visual Basic. Anything else, such as a variable, is one element.</summary>
	public static IReadOnlyList<SyntaxNode> AddRangeElements(SyntaxNode call) => call switch {
		InvocationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var list }] } => list switch {
			ArrayCreationExpressionSyntax array => array.Initializer?.Expressions.ToArray() ?? [],
			ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions.ToArray(),
			CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().Select(element => element.Expression).ToArray(),
			_ => [list]
		},
		InvocationExpressionSyntax csharp => csharp.ArgumentList.Arguments.Select(argument => argument.Expression).ToArray(),
		VbSyntax.InvocationExpressionSyntax { ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax { Expression: var list }] } => list switch {
			VbSyntax.ArrayCreationExpressionSyntax array => array.Initializer?.Initializers.ToArray() ?? [],
			VbSyntax.CollectionInitializerSyntax collection => collection.Initializers.ToArray(),
			_ => [list]
		},
		VbSyntax.InvocationExpressionSyntax basic => basic.ArgumentList?.Arguments.OfType<VbSyntax.SimpleArgumentSyntax>().Select(argument => argument.Expression).ToArray() ?? [],
		_ => []
	};

	/// <summary>Visual Basic takes "Me.button1" for the field Button1. This gives InitializeComponent the spelling of the fields, so that
	/// everything after it can compare names as they are.</summary>
	public static void UseSpellingOfFields(DesignerDocumentSnapshot snapshot)
	{
		if (snapshot.Files.FirstOrDefault(file => file.Kind.Equals("Designer", StringComparison.OrdinalIgnoreCase)) is not { } designer) return;
		var root = Vb.VisualBasicSyntaxTree.ParseText(designer.Text).GetRoot();
		var method = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().FirstOrDefault(item => item.SubOrFunctionStatement.Identifier.ValueText == "InitializeComponent");
		if (method?.Parent is not VbSyntax.ClassBlockSyntax type) return;
		var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in snapshot.Files.Where(file => file != designer && file.Kind.Equals("Source", StringComparison.OrdinalIgnoreCase)).Prepend(designer))
			foreach (var part in Vb.VisualBasicSyntaxTree.ParseText(file.Text).GetRoot().DescendantNodes().OfType<VbSyntax.ClassBlockSyntax>()
				.Where(part => part.ClassStatement.Identifier.ValueText.Equals(type.ClassStatement.Identifier.ValueText, StringComparison.OrdinalIgnoreCase)))
				foreach (var field in part.Members.OfType<VbSyntax.FieldDeclarationSyntax>().SelectMany(field => field.Declarators).SelectMany(item => item.Names))
					fields.TryAdd(field.Identifier.ValueText, field.Identifier.ValueText);
		var other = method.DescendantNodes().OfType<VbSyntax.IdentifierNameSyntax>()
			.Select(node => node.Identifier.ValueText).Distinct().Where(name => fields.TryGetValue(name, out var spelling) && spelling != name).ToArray();
		var tokens = other.SelectMany(name => Uses(method, name)).Select(node => ((VbSyntax.IdentifierNameSyntax)node).Identifier)
			.Where(token => token.ValueText != fields[token.ValueText]).Distinct()
			.Concat(method.DescendantTokens().Where(token => token.IsKind(Vb.SyntaxKind.MeKeyword) && token.Text != "Me")).ToArray();
		if (tokens.Length > 0)
			designer.Text = root.ReplaceTokens(tokens, (token, _) => token.IsKind(Vb.SyntaxKind.MeKeyword)
				? Vb.SyntaxFactory.Token(token.LeadingTrivia, Vb.SyntaxKind.MeKeyword, token.TrailingTrivia, "Me")
				: Vb.SyntaxFactory.Identifier(token.LeadingTrivia, fields[token.ValueText], token.TrailingTrivia)).ToFullString();
	}
}
