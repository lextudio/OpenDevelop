#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSS = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBS = Microsoft.CodeAnalysis.VisualBasic.Syntax;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	enum TriviaKind { Other, Comment, RegionStart, RegionEnd }

	/// <summary>A call whose argument list holds the caret.</summary>
	/// <param name="Node">What is called: an invocation, an object creation, an attribute...</param>
	/// <param name="ArgumentIndex">The argument at the caret, counted by the separators in front of it.</param>
	/// <param name="ArgumentName">Its name, when it is a named argument.</param>
	sealed record CallSite(SyntaxNode Node, int ArgumentIndex, int ArgumentCount, string? ArgumentName);

	/// <summary>What the editor features need to know about a language's syntax. Everything else goes through symbols and operations.</summary>
	abstract class SyntaxFeatures
	{
		static readonly SyntaxFeatures csharp = new CSharp(), visualBasic = new VisualBasic();

		public static SyntaxFeatures? For(string language) => language switch {
			LanguageNames.CSharp => csharp,
			LanguageNames.VisualBasic => visualBasic,
			_ => null,
		};

		/// <summary>The node with the body: Visual Basic declares a method by its first statement only.</summary>
		public static SyntaxNode WholeDeclaration(SyntaxNode declaration)
			=> declaration is VBS.MethodBaseSyntax or VBS.PropertyStatementSyntax && declaration.Parent is VBS.MethodBlockBaseSyntax or VBS.PropertyBlockSyntax ? declaration.Parent! : declaration;

		public CallSite? FindCall(SyntaxNode root, int offset)
		{
			// Typing a comma in a comment or a string asks for nothing.
			if (Classify(root.FindTrivia(offset - 1, findInsideTrivia: false)) == TriviaKind.Comment)
				return null;
			for (var node = root.FindToken(offset - 1).Parent; node is not null && !IsBody(node); node = node.Parent) {
				if (GetArguments(node) is not { } list || offset < list.Open.Span.End || !list.Close.IsMissing && offset > list.Close.SpanStart)
					continue;
				int index = list.Separators.Count(separator => separator.Span.End <= offset);
				return node.Parent is null ? null : new CallSite(node.Parent, index, list.Arguments.Count,
					index < list.Arguments.Count ? GetArgumentName(list.Arguments[index]) : null);
			}
			return null;
		}

		protected sealed record ArgumentsOf(SyntaxToken Open, SyntaxToken Close, IReadOnlyList<SyntaxNode> Arguments, IEnumerable<SyntaxToken> Separators);

		/// <summary>Null when the node is not an argument list.</summary>
		protected abstract ArgumentsOf? GetArguments(SyntaxNode node);
		protected abstract string? GetArgumentName(SyntaxNode argument);
		/// <summary>The statements of a lambda: a call around it is not what is being written there.</summary>
		protected abstract bool IsBody(SyntaxNode node);

		/// <summary>The methods or indexers the call can mean.</summary>
		public abstract IEnumerable<ISymbol> GetCandidates(SemanticModel model, CallSite call, CancellationToken cancellationToken);

		protected static IEnumerable<ISymbol> Constructors(ITypeSymbol? type)
			=> type is INamedTypeSymbol named and not { TypeKind: TypeKind.Delegate } ? named.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared || c.Parameters.Length == 0) : Enumerable.Empty<ISymbol>();

		protected static IEnumerable<ISymbol> Indexers(ITypeSymbol? type)
		{
			for (var current = type; current is not null; current = current.BaseType)
				foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
					if (property.IsIndexer && !property.IsOverride)
						yield return property;
			if (type is { TypeKind: TypeKind.Interface })
				foreach (var property in type.AllInterfaces.SelectMany(i => i.GetMembers()).OfType<IPropertySymbol>().Where(p => p.IsIndexer))
					yield return property;
		}

		protected static IEnumerable<ISymbol> Callable(SemanticModel model, SyntaxNode expression, System.Collections.Immutable.ImmutableArray<ISymbol> group, CancellationToken cancellationToken)
		{
			var members = group.Where(symbol => symbol is IMethodSymbol || symbol is IPropertySymbol { Parameters.Length: > 0 }).ToArray();
			if (members.Length > 0)
				return members;
			return model.GetTypeInfo(expression, cancellationToken).Type is INamedTypeSymbol { DelegateInvokeMethod: { } invoke } ? new[] { invoke } : Enumerable.Empty<ISymbol>();
		}

		public abstract TriviaKind Classify(SyntaxTrivia trivia);
		public abstract IEnumerable<RoslynTextSpan> GetFoldings(SyntaxNode root);

		/// <summary>An unnamed argument of a call that is a constant without a name of its own.</summary>
		public abstract bool IsLiteralArgument(SyntaxNode node);
		/// <summary>The variable the node declares without naming its type, and where its name ends. Null too when the type is plain to see.</summary>
		public abstract (SyntaxNode Node, int End)? GetInferredVariable(SyntaxNode node);
		public abstract string ParameterHint(string name);
		public abstract string TypeHint(string type);

		/// <summary>What the typed character completes, to be formatted; null when it completes nothing.</summary>
		public abstract RoslynTextSpan? GetTypedConstruct(SyntaxNode root, int offset, char typed);

		sealed class CSharp : SyntaxFeatures
		{
			protected override ArgumentsOf? GetArguments(SyntaxNode node) => node switch {
				CSS.BaseArgumentListSyntax list => new(list.GetFirstToken(includeZeroWidth: true), list.GetLastToken(includeZeroWidth: true), list.Arguments, list.Arguments.GetSeparators()),
				CSS.AttributeArgumentListSyntax list => new(list.OpenParenToken, list.CloseParenToken, list.Arguments, list.Arguments.GetSeparators()),
				_ => null,
			};

			protected override string? GetArgumentName(SyntaxNode argument)
				=> (argument as CSS.ArgumentSyntax)?.NameColon?.Name.Identifier.ValueText ?? (argument as CSS.AttributeArgumentSyntax)?.NameColon?.Name.Identifier.ValueText;

			protected override bool IsBody(SyntaxNode node) => node is CSS.BlockSyntax;

			public override IEnumerable<ISymbol> GetCandidates(SemanticModel model, CallSite call, CancellationToken cancellationToken) => call.Node switch {
				CSS.InvocationExpressionSyntax invocation => Callable(model, invocation.Expression, CS.CSharpExtensions.GetMemberGroup(model, invocation.Expression, cancellationToken), cancellationToken),
				CSS.BaseObjectCreationExpressionSyntax creation => Constructors(model.GetTypeInfo(creation, cancellationToken).Type),
				CSS.AttributeSyntax attribute => Constructors(model.GetTypeInfo(attribute, cancellationToken).Type),
				CSS.PrimaryConstructorBaseTypeSyntax type => Constructors(model.GetTypeInfo(type.Type, cancellationToken).Type),
				CSS.ConstructorInitializerSyntax { Parent: { } constructor } initializer when model.GetDeclaredSymbol(constructor, cancellationToken)?.ContainingType is { } type
					=> Constructors(initializer.ThisOrBaseKeyword.IsKind(CS.SyntaxKind.BaseKeyword) ? type.BaseType : type),
				CSS.ElementAccessExpressionSyntax access => Indexers(model.GetTypeInfo(access.Expression, cancellationToken).Type),
				_ => Enumerable.Empty<ISymbol>(),
			};

			public override TriviaKind Classify(SyntaxTrivia trivia) => CS.CSharpExtensions.Kind(trivia) switch {
				CS.SyntaxKind.SingleLineCommentTrivia or CS.SyntaxKind.MultiLineCommentTrivia or CS.SyntaxKind.SingleLineDocumentationCommentTrivia or CS.SyntaxKind.MultiLineDocumentationCommentTrivia => TriviaKind.Comment,
				CS.SyntaxKind.RegionDirectiveTrivia => TriviaKind.RegionStart,
				CS.SyntaxKind.EndRegionDirectiveTrivia => TriviaKind.RegionEnd,
				_ => TriviaKind.Other,
			};

			public override IEnumerable<RoslynTextSpan> GetFoldings(SyntaxNode root)
			{
				foreach (var node in root.DescendantNodesAndSelf()) {
					var usings = node switch { CSS.CompilationUnitSyntax unit => unit.Usings, CSS.BaseNamespaceDeclarationSyntax ns => ns.Usings, _ => default };
					if (usings.Count > 1)
						yield return RoslynTextSpan.FromBounds(usings[0].UsingKeyword.Span.End, usings[^1].Span.End);
					var (open, close) = Braces(node);
					if (!open.IsKind(CS.SyntaxKind.OpenBraceToken) || open.IsMissing || close.IsMissing)
						continue;
					// The fold takes in the line break in front of the brace, so that the header ends in "...". A block that
					// belongs to nothing has no header.
					int start = node is CSS.BlockSyntax { Parent: CSS.BlockSyntax or CSS.GlobalStatementSyntax or CSS.SwitchSectionSyntax } ? open.SpanStart : open.GetPreviousToken().Span.End;
					yield return RoslynTextSpan.FromBounds(start, close.Span.End);
				}
			}

			static (SyntaxToken Open, SyntaxToken Close) Braces(SyntaxNode node) => node switch {
				CSS.BaseTypeDeclarationSyntax type => (type.OpenBraceToken, type.CloseBraceToken),
				CSS.NamespaceDeclarationSyntax ns => (ns.OpenBraceToken, ns.CloseBraceToken),
				CSS.BlockSyntax block => (block.OpenBraceToken, block.CloseBraceToken),
				CSS.AccessorListSyntax accessors => (accessors.OpenBraceToken, accessors.CloseBraceToken),
				CSS.SwitchStatementSyntax statement => (statement.OpenBraceToken, statement.CloseBraceToken),
				CSS.SwitchExpressionSyntax expression => (expression.OpenBraceToken, expression.CloseBraceToken),
				CSS.InitializerExpressionSyntax initializer => (initializer.OpenBraceToken, initializer.CloseBraceToken),
				CSS.AnonymousObjectCreationExpressionSyntax anonymous => (anonymous.OpenBraceToken, anonymous.CloseBraceToken),
				_ => default,
			};

			public override bool IsLiteralArgument(SyntaxNode node)
				=> node is CSS.ArgumentSyntax { NameColon: null, Parent: CSS.ArgumentListSyntax } argument
					&& (argument.Expression is CSS.PrefixUnaryExpressionSyntax unary ? unary.Operand : argument.Expression) is CSS.LiteralExpressionSyntax or CSS.DefaultExpressionSyntax;

			public override (SyntaxNode Node, int End)? GetInferredVariable(SyntaxNode node) => node switch {
				CSS.VariableDeclaratorSyntax { Parent: CSS.VariableDeclarationSyntax { Type.IsVar: true }, Initializer.Value: { } value } variable when !ShowsType(value) => (variable, variable.Identifier.Span.End),
				CSS.ForEachStatementSyntax { Type.IsVar: true } loop => (loop, loop.Identifier.Span.End),
				CSS.SingleVariableDesignationSyntax { Parent: CSS.DeclarationExpressionSyntax { Type.IsVar: true } } variable => (variable, variable.Identifier.Span.End),
				_ => null,
			};

			static bool ShowsType(CSS.ExpressionSyntax value) => value is CSS.ObjectCreationExpressionSyntax or CSS.ArrayCreationExpressionSyntax or CSS.CastExpressionSyntax
				or CSS.LiteralExpressionSyntax or CSS.InterpolatedStringExpressionSyntax or CSS.DefaultExpressionSyntax or CSS.TypeOfExpressionSyntax
				or CSS.AnonymousObjectCreationExpressionSyntax or CSS.BinaryExpressionSyntax { RawKind: (int)CS.SyntaxKind.AsExpression };

			public override string ParameterHint(string name) => name + ":";
			public override string TypeHint(string type) => ": " + type;

			/// <summary>Whether a brace before the token in its line has no end in that line yet. The end that belongs to a brace above may stand for it.</summary>
			static bool IsInOpenBlockOfLine(SyntaxToken token)
			{
				var lines = token.SyntaxTree!.GetText().Lines;
				var line = lines.GetLineFromPosition(token.SpanStart);
				return token.Parent!.AncestorsAndSelf().TakeWhile(node => node.Span.End > line.Start)
					.SelectMany(node => node.ChildTokens())
					.Any(brace => brace.IsKind(CS.SyntaxKind.OpenBraceToken) && brace.SpanStart >= line.Start && brace.SpanStart < token.SpanStart
						&& brace.Parent!.ChildTokens().FirstOrDefault(end => end.IsKind(CS.SyntaxKind.CloseBraceToken)) is var end && (end.IsMissing || end.SpanStart > line.End || end == default));
			}

			public override RoslynTextSpan? GetTypedConstruct(SyntaxNode root, int offset, char typed)
			{
				var token = root.FindToken(offset - 1);
				if (token.Span.End != offset || !token.IsKind(typed == ';' ? CS.SyntaxKind.SemicolonToken : CS.SyntaxKind.CloseBraceToken)
					|| token.Parent is not { } node || node is CSS.InterpolationSyntax)
					return null;
				if (typed == ';') {
					// "if (a) { F();" goes on in its line; the brace that ends the block formats it.
					if (IsInOpenBlockOfLine(token))
						return null;
					// The separators of a "for" end nothing. Broken code is still being written.
					return node.GetLastToken() == token && node is CSS.StatementSyntax or CSS.MemberDeclarationSyntax or CSS.UsingDirectiveSyntax && !node.ContainsDiagnostics ? node.Span : null;
				}
				// A type or a namespace only gets its brace in place: what is inside was formatted as it was written.
				if (node is CSS.BaseTypeDeclarationSyntax or CSS.NamespaceDeclarationSyntax)
					return token.Span;
				var whole = node is CSS.BlockSyntax { Parent: not CSS.BlockSyntax } or CSS.AccessorListSyntax && node.Parent!.GetLastToken() == token ? node.Parent! : node;
				if (whole is CSS.CompilationUnitSyntax)
					return null;
				if (!whole.ContainsDiagnostics)
					return whole.Span;
				// Around code with errors nothing is formatted, but a brace that begins its line still gets its place.
				var text = token.SyntaxTree!.GetText();
				int start = text.Lines.GetLineFromPosition(token.SpanStart).Start;
				return string.IsNullOrWhiteSpace(text.ToString(RoslynTextSpan.FromBounds(start, token.SpanStart))) ? token.Span : null;
			}
		}

		sealed class VisualBasic : SyntaxFeatures
		{
			protected override ArgumentsOf? GetArguments(SyntaxNode node)
				=> node is VBS.ArgumentListSyntax list ? new(list.OpenParenToken, list.CloseParenToken, list.Arguments, list.Arguments.GetSeparators()) : null;

			protected override string? GetArgumentName(SyntaxNode argument) => (argument as VBS.SimpleArgumentSyntax)?.NameColonEquals?.Name.Identifier.ValueText;

			protected override bool IsBody(SyntaxNode node) => node is VBS.MultiLineLambdaExpressionSyntax;

			public override IEnumerable<ISymbol> GetCandidates(SemanticModel model, CallSite call, CancellationToken cancellationToken)
			{
				switch (call.Node) {
					case VBS.InvocationExpressionSyntax { Expression: { } expression }:
						var callable = Callable(model, expression, VB.VisualBasicExtensions.GetMemberGroup(model, expression, cancellationToken), cancellationToken).ToArray();
						return callable.Length > 0 ? callable : Indexers(model.GetTypeInfo(expression, cancellationToken).Type);
					case VBS.ObjectCreationExpressionSyntax creation:
						return Constructors(model.GetTypeInfo(creation, cancellationToken).Type);
					case VBS.AttributeSyntax attribute:
						return Constructors(model.GetTypeInfo(attribute, cancellationToken).Type);
					default:
						return Enumerable.Empty<ISymbol>();
				}
			}

			public override TriviaKind Classify(SyntaxTrivia trivia) => VB.VisualBasicExtensions.Kind(trivia) switch {
				VB.SyntaxKind.CommentTrivia or VB.SyntaxKind.DocumentationCommentTrivia => TriviaKind.Comment,
				VB.SyntaxKind.RegionDirectiveTrivia => TriviaKind.RegionStart,
				VB.SyntaxKind.EndRegionDirectiveTrivia => TriviaKind.RegionEnd,
				_ => TriviaKind.Other,
			};

			public override IEnumerable<RoslynTextSpan> GetFoldings(SyntaxNode root)
			{
				if (root is VBS.CompilationUnitSyntax { Imports: { Count: > 1 } imports })
					yield return RoslynTextSpan.FromBounds(imports[0].ImportsKeyword.Span.End, imports[^1].Span.End);
				foreach (var node in root.DescendantNodes()) {
					// Every block is its first statement, the contents and an "End" statement.
					if (node is VBS.TypeBlockSyntax or VBS.EnumBlockSyntax or VBS.NamespaceBlockSyntax or VBS.MethodBlockBaseSyntax or VBS.PropertyBlockSyntax or VBS.EventBlockSyntax
						or VBS.MultiLineIfBlockSyntax or VBS.ForOrForEachBlockSyntax or VBS.WhileBlockSyntax or VBS.DoLoopBlockSyntax or VBS.UsingBlockSyntax or VBS.SyncLockBlockSyntax
						or VBS.WithBlockSyntax or VBS.TryBlockSyntax or VBS.SelectBlockSyntax or VBS.MultiLineLambdaExpressionSyntax
						&& node.ChildNodes().FirstOrDefault() is { } begin)
						yield return RoslynTextSpan.FromBounds(begin.Span.End, node.Span.End);
				}
			}

			public override bool IsLiteralArgument(SyntaxNode node)
				=> node is VBS.SimpleArgumentSyntax { NameColonEquals: null, Parent.Parent: VBS.InvocationExpressionSyntax or VBS.ObjectCreationExpressionSyntax } argument
					&& (argument.Expression is VBS.UnaryExpressionSyntax unary ? unary.Operand : argument.Expression) is VBS.LiteralExpressionSyntax;

			public override (SyntaxNode Node, int End)? GetInferredVariable(SyntaxNode node) => node switch {
				VBS.ModifiedIdentifierSyntax { Parent: VBS.VariableDeclaratorSyntax { AsClause: null, Initializer.Value: { } value, Parent: VBS.LocalDeclarationStatementSyntax } } name
					when value is not (VBS.LiteralExpressionSyntax or VBS.ObjectCreationExpressionSyntax or VBS.CastExpressionSyntax or VBS.PredefinedCastExpressionSyntax or VBS.ArrayCreationExpressionSyntax or VBS.InterpolatedStringExpressionSyntax)
					=> (name, name.Span.End),
				_ => null,
			};

			public override string ParameterHint(string name) => name + ":=";
			public override string TypeHint(string type) => " As " + type;

			// Visual Basic has no character that ends a statement.
			public override RoslynTextSpan? GetTypedConstruct(SyntaxNode root, int offset, char typed) => null;
		}
	}
}
