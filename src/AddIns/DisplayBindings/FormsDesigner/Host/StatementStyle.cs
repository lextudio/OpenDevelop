using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// What goes back to the IDE differs from the file only in the statements that were edited. The edits lay out all of
/// InitializeComponent; here each statement that still says the same gets back the text it had in the file, with its blank lines and
/// comments. A new or changed statement has "this." or "Me." where the file has it.
/// </summary>
/// <param name="isMember">Whether the class of the form declares this name.</param>
/// <param name="isInherited">Whether the class that the form derives from has a member of this name.</param>
sealed class StatementStyle(Func<string, bool> isMember, Func<string, bool> isInherited)
{
	/// <summary>One statement of the file: its text, and what it was when the edits began.</summary>
	sealed record Original(SyntaxNode Given, int Index, string Target);

	/// <param name="given">InitializeComponent as it is in the file.</param>
	/// <param name="takenIn">The same as the edits found it; in Visual Basic the case of names can differ.</param>
	/// <param name="edited">The same after the edits.</param>
	/// <param name="root">The file that <paramref name="edited"/> is in.</param>
	/// <returns>The text of the file.</returns>
	public string Apply(SyntaxNode given, SyntaxNode takenIn, SyntaxNode edited, SyntaxNode root)
	{
		var text = root.ToFullString();
		var statements = StatementsOf(edited);
		var before = StatementsOf(given);
		var found = StatementsOf(takenIn);
		if (statements.Count == 0 || before.Count != found.Count) return text;

		var originals = before.Select((statement, index) => new Original(statement, index, TargetOf(found[index]))).ToList();
		var unused = originals.GroupBy(item => KeyOf(found[item.Index])).ToDictionary(group => group.Key, group => new Queue<Original>(group));
		var kept = statements.Select(statement => unused.TryGetValue(KeyOf(statement), out var same) && same.Count > 0 ? same.Dequeue() : null).ToArray();
		var last = kept.Select(item => item?.Index).LastOrDefault();
		var changed = originals.Except(kept.OfType<Original>()).Where(item => item.Target.Length > 0).ToLookup(item => item.Target);
		var locals = LocalsOf(edited);
		var qualified = before.Count(HasSelf);
		var isQualified = qualified > 0 && qualified >= before.Count(item => !HasSelf(item) && NamesOwn(item, locals).Any());

		var first = statements[0].FullSpan.Start;
		var eol = text.Contains("\r\n") ? "\r\n" : "\n";
		var indent = statements[0].GetLeadingTrivia().ToFullString().Split('\n')[^1];
		var result = new StringBuilder(text, 0, first, text.Length + 1024);
		// The place in the file of the statement written last; two that follow each other there may stand on one line.
		var previous = -1;
		for (var index = 0; index < statements.Count; index++) {
			var statement = statements[index];
			string line;
			if (kept[index] is { } same) {
				line = SameComments(statement, same.Given) ? same.Given.ToFullString()
					: statement.GetLeadingTrivia().ToFullString() + same.Given.ToString() + same.Given.GetTrailingTrivia().ToFullString();
				if (same.Index != previous + 1) line = OnLineOfItsOwn(line);
				previous = same.Index;
			} else {
				var old = changed[TargetOf(statement)].FirstOrDefault();
				var leading = (old != null && SameComments(statement, old.Given) ? old.Given : statement).GetLeadingTrivia().ToFullString();
				var withSelf = old != null && (HasSelf(old.Given) || NamesOwn(old.Given, locals).Any()) ? HasSelf(old.Given) : isQualified;
				line = OnLineOfItsOwn(leading + (withSelf ? WithSelf(statement, locals) : WithoutSelf(statement)) + statement.GetTrailingTrivia().ToFullString());
				previous = old?.Index ?? -2;
			}
			result.Append(line);
		}
		var end = statements[^1].FullSpan.End;
		// The line of the closing brace, and what stands above it.
		var (close, closeGiven) = (EndOf(edited), EndOf(given));
		if (result[^1] != '\n' && last != before.Count - 1) result.Append(eol);
		if (Comments(close.LeadingTrivia) == Comments(closeGiven.LeadingTrivia)) {
			result.Append(closeGiven.LeadingTrivia.ToFullString());
			end = close.SpanStart;
		}
		return result.Append(text, end, text.Length - end).ToString();

		string OnLineOfItsOwn(string line)
			=> result.Length == 0 || result[^1] == '\n' ? line : eol + (line.Length > 0 && line[0] is ' ' or '\t' ? "" : indent) + line;
	}

	static SyntaxToken EndOf(SyntaxNode method) => method switch {
		MethodDeclarationSyntax { Body: { } body } => body.CloseBraceToken,
		VbSyntax.MethodBlockSyntax block => block.EndBlockStatement.GetFirstToken(),
		_ => default
	};

	static List<SyntaxNode> StatementsOf(SyntaxNode method) => DesignerHostService.StatementsOf(method);

	/// <summary>What the statement sets or calls, without "this.".</summary>
	static string TargetOf(SyntaxNode statement) => DesignerHostService.TargetOf(statement) is { Length: > 0 } target
		? statement.GetType().Name + (statement is ExpressionStatementSyntax set ? set.Expression.RawKind : 0) + ":" + DesignerHostService.NormalizeTarget(target) : "";

	/// <summary>What the statement says, without its layout and without "this.".</summary>
	static string KeyOf(SyntaxNode statement) => String.Join('\n', statement.DescendantTokens()
		.Where(token => !(IsSelf(token.Parent) || token.Parent is { } access && Self(access) != null && token == OperatorOf(access)))
		.Select(token => token.Text).Where(text => text.Trim().Length > 0));

	static SyntaxToken OperatorOf(SyntaxNode access) => access switch {
		MemberAccessExpressionSyntax csharp => csharp.OperatorToken,
		VbSyntax.MemberAccessExpressionSyntax basic => basic.OperatorToken,
		_ => default
	};

	/// <summary>The "this" of "this.name".</summary>
	static SyntaxNode? Self(SyntaxNode access) => access switch {
		MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax self } => self,
		VbSyntax.MemberAccessExpressionSyntax { Expression: VbSyntax.MeExpressionSyntax self } => self,
		_ => null
	};

	static bool IsSelf(SyntaxNode? node) => node?.Parent is { } access && Self(access) == node;

	static bool HasSelf(SyntaxNode statement) => statement.DescendantNodes().Any(node => Self(node) != null);

	static HashSet<string> LocalsOf(SyntaxNode method) => new(method.DescendantNodes().Select(node => node switch {
		VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
		ParameterSyntax parameter => parameter.Identifier.ValueText,
		VbSyntax.ModifiedIdentifierSyntax variable => variable.Identifier.ValueText,
		_ => ""
	}), method.Language == LanguageNames.VisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

	/// <summary>The names in the statement that could have "this." in front of them.</summary>
	IEnumerable<SyntaxNode> NamesOwn(SyntaxNode statement, HashSet<string> locals)
	{
		var target = LeftmostName(statement);
		return statement.DescendantNodes().Where(node => NameOf(node) is { Length: > 0 } name && !locals.Contains(name)
			&& (ComponentNames.StandsAlone(node) || node.Parent is InvocationExpressionSyntax)
			// What the form inherits can have the name of a type: "AutoScaleMode = AutoScaleMode.Font".
			&& (isMember(name) || node == target && isInherited(name)));
	}

	static string NameOf(SyntaxNode node) => node switch {
		IdentifierNameSyntax name => name.Identifier.ValueText,
		VbSyntax.IdentifierNameSyntax name => name.Identifier.ValueText,
		_ => ""
	};

	/// <summary>The first name of what the statement sets or calls: "Controls" in "Controls.Add(button1)".</summary>
	static SyntaxNode? LeftmostName(SyntaxNode statement)
	{
		SyntaxNode? node = statement switch {
			ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax set } => set.Left,
			ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call } => call,
			VbSyntax.AssignmentStatementSyntax set => set.Left,
			VbSyntax.AddRemoveHandlerStatementSyntax hookup => hookup.EventExpression,
			VbSyntax.ExpressionStatementSyntax call => call.Expression,
			_ => null
		};
		while (true) {
			SyntaxNode? inner = node switch {
				MemberAccessExpressionSyntax access => access.Expression,
				InvocationExpressionSyntax call => call.Expression,
				ElementAccessExpressionSyntax element => element.Expression,
				VbSyntax.MemberAccessExpressionSyntax access => access.Expression,
				VbSyntax.InvocationExpressionSyntax call => call.Expression,
				_ => null
			};
			if (inner == null) return node;
			node = inner;
		}
	}

	string WithSelf(SyntaxNode statement, HashSet<string> locals)
		=> statement.ReplaceNodes(NamesOwn(statement, locals), (_, node) => node switch {
			IdentifierNameSyntax name => SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression,
				SyntaxFactory.ThisExpression(), name.WithoutTrivia()).WithTriviaFrom(name),
			VbSyntax.IdentifierNameSyntax name => Vb.SyntaxFactory.SimpleMemberAccessExpression(Vb.SyntaxFactory.MeExpression(),
				Vb.SyntaxFactory.Token(Vb.SyntaxKind.DotToken), name.WithoutTrivia()).WithTriviaFrom(name),
			_ => node
		}).ToString();

	static string WithoutSelf(SyntaxNode statement) => (statement.Language == LanguageNames.VisualBasic
		? new MeQualifierRewriter().Visit(statement) : new ThisQualifierRewriter().Visit(statement))!.ToString();

	static bool SameComments(SyntaxNode one, SyntaxNode other) => Comments(one.GetLeadingTrivia()) == Comments(other.GetLeadingTrivia());

	static string Comments(SyntaxTriviaList trivia)
		=> String.Join('\n', trivia.Select(item => item.ToFullString().Trim()).Where(item => item.Length > 0));
}
