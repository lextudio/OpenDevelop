#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSS = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBS = Microsoft.CodeAnalysis.VisualBasic.Syntax;
using RoslynCompletionItem = Microsoft.CodeAnalysis.Completion.CompletionItem;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	/// <summary>
	/// What a completion list shows beside the names: a method's parameters, a member's or variable's type, a type's namespace.
	/// Roslyn's items carry none of it, and asking for each description takes too long, so the symbols in scope are looked up
	/// once and matched by name and kind.
	/// </summary>
	sealed class CompletionSymbolDetails
	{
		// Where the code is interpreted (the web version) only short lists are worth the time.
		const int MostItemsInBrowser = 200;

		readonly Dictionary<(string Name, string Kind), List<ISymbol>> symbols = new();
		readonly Dictionary<INamespaceSymbol, string> namespaces = new(SymbolEqualityComparer.Default);

		public static async Task<CompletionSymbolDetails?> CreateAsync(Document document, int wordStart, IReadOnlyList<RoslynCompletionItem> items, CancellationToken cancellationToken)
		{
			if (OperatingSystem.IsBrowser() && items.Count > MostItemsInBrowser)
				return null;
			var root = await document.GetSyntaxRootAsync(cancellationToken);
			var model = await document.GetSemanticModelAsync(cancellationToken);
			if (root is null || model is null)
				return null;
			var before = wordStart > 0 ? root.FindToken(wordStart - 1) : default;
			if (before != default && before.Span.End > wordStart)
				before = before.GetPreviousToken();
			if (!TryGetReceiver(before, out var receiver))
				return null;
			INamespaceOrTypeSymbol? container = null;
			if (receiver != null) {
				container = model.GetSymbolInfo(receiver, cancellationToken).Symbol as INamespaceOrTypeSymbol ?? model.GetTypeInfo(receiver, cancellationToken).Type;
				if (container is null or IErrorTypeSymbol)
					return null;
			}
			var names = items.Select(item => item.DisplayText).ToHashSet();
			var details = new CompletionSymbolDetails();
			foreach (var symbol in model.LookupSymbols(wordStart, container, includeReducedExtensionMethods: container is ITypeSymbol)) {
				if (!names.Contains(symbol.Name) || KindOf(symbol) is not { } kind)
					continue;
				if (!details.symbols.TryGetValue((symbol.Name, kind), out var list))
					details.symbols.Add((symbol.Name, kind), list = new());
				list.Add(symbol);
			}
			return details;
		}

		/// <summary>The expression in front of the dot, or the object whose members an initializer sets; null for a word that stands
		/// alone. False where the names are not those in scope, so that a namesake would be described instead.</summary>
		static bool TryGetReceiver(SyntaxToken before, out SyntaxNode? receiver)
		{
			receiver = null;
			switch (before.Parent) {
				case CSS.MemberAccessExpressionSyntax access when access.OperatorToken == before:
					receiver = access.Expression;
					return true;
				case CSS.QualifiedNameSyntax name when name.DotToken == before:
					receiver = name.Left;
					return true;
				case CSS.MemberBindingExpressionSyntax binding when binding.OperatorToken == before:
					// a?.b?.c: the receiver is what the question mark right before the dot belongs to.
					receiver = binding.Ancestors().OfType<CSS.ConditionalAccessExpressionSyntax>()
						.FirstOrDefault(access => access.WhenNotNull.FullSpan.Contains(binding.FullSpan))?.Expression;
					return receiver != null;
				case CSS.InitializerExpressionSyntax initializer when initializer.Parent is CSS.BaseObjectCreationExpressionSyntax creation
					&& CS.CSharpExtensions.Kind(initializer) == CS.SyntaxKind.ObjectInitializerExpression:
					receiver = creation;
					return true;
				case CSS.InitializerExpressionSyntax array when CS.CSharpExtensions.Kind(array) == CS.SyntaxKind.ArrayInitializerExpression:
					return true;
				case CSS.InitializerExpressionSyntax or CSS.PropertyPatternClauseSyntax or CSS.AttributeArgumentListSyntax:
					return false;
				case VBS.MemberAccessExpressionSyntax access when access.OperatorToken == before:
					receiver = access.Expression;
					return receiver != null; // null in a With block
				case VBS.QualifiedNameSyntax name when name.DotToken == before:
					receiver = name.Left;
					return true;
				case VBS.NamedFieldInitializerSyntax or VBS.ObjectMemberInitializerSyntax:
					return false;
				default:
					return !(CS.CSharpExtensions.Kind(before) == CS.SyntaxKind.DotToken || VB.VisualBasicExtensions.Kind(before) == VB.SyntaxKind.DotToken);
			}
		}

		/// <summary>The kind as the first of an item's tags names it.</summary>
		static string? KindOf(ISymbol symbol) => symbol switch {
			IMethodSymbol { MethodKind: MethodKind.ReducedExtension } => "ExtensionMethod",
			IMethodSymbol => "Method",
			IPropertySymbol => "Property",
			IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => "EnumMember",
			IFieldSymbol { IsConst: true } => "Constant",
			IFieldSymbol => "Field",
			IEventSymbol => "Event",
			ILocalSymbol => "Local",
			IParameterSymbol => "Parameter",
			IRangeVariableSymbol => "RangeVariable",
			INamedTypeSymbol => "Type",
			_ => null,
		};

		static string KindOf(RoslynCompletionItem item) => item.Tags.FirstOrDefault() switch {
			"Class" or "Structure" or "Interface" or "Enum" or "Delegate" or "Module" => "Type",
			{ } tag => tag,
			null => string.Empty,
		};

		/// <summary>The text behind the name, the one at the end of the row, and whether the symbol is obsolete.</summary>
		public (string? Detail, string? Description, bool IsObsolete) Describe(RoslynCompletionItem item)
		{
			// A suffix other than a type's angle brackets makes it something else, such as a named argument.
			if (item.DisplayTextSuffix is not ("" or "<>") || item.InlineDescription.Length > 0
				|| !symbols.TryGetValue((item.DisplayText, KindOf(item)), out var found))
				return default;
			var symbol = found[0];
			string? detail = null;
			if (symbol is IMethodSymbol method) {
				detail = "(" + string.Join(", ", method.Parameters.Select(p => TypeName(p.Type) + " " + p.Name)) + ")";
				if (found.Count > 1)
					detail += " +" + (found.Count - 1);
			}
			string? description = symbol switch {
				IMethodSymbol m => TypeName(m.ReturnType),
				IPropertySymbol p => TypeName(p.Type),
				IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => null, // all are the enum itself
				IFieldSymbol f => TypeName(f.Type),
				IEventSymbol e => TypeName(e.Type),
				ILocalSymbol l => TypeName(l.Type),
				IParameterSymbol p => TypeName(p.Type),
				INamedTypeSymbol { ContainingType: { } outer } => TypeName(outer),
				INamedTypeSymbol { ContainingNamespace: { IsGlobalNamespace: false } space } => NamespaceName(space),
				_ => null,
			};
			// Not for types: their attributes would have to be read for thousands of them.
			bool obsolete = symbol is not INamedTypeSymbol && found.All(s => s.GetAttributes().Any(a => a.AttributeClass is { Name: "ObsoleteAttribute", ContainingNamespace.Name: "System" }));
			return (detail, description, obsolete);
		}

		static string TypeName(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

		string NamespaceName(INamespaceSymbol space)
		{
			if (!namespaces.TryGetValue(space, out var name))
				namespaces.Add(space, name = space.ToDisplayString());
			return name;
		}
	}
}
