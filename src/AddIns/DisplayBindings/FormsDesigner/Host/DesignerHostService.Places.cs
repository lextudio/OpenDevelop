using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>Where a new statement stands in InitializeComponent: with the lines of its component and before the calls that resume the
/// layout, as Visual Studio writes it. A size or an Anchor that is set after those calls has another effect in the running program.</summary>
sealed partial class DesignerHostService
{
	/// <summary>InitializeComponent with a new statement about the component.</summary>
	/// <param name="elementId">Empty for the form.</param>
	/// <param name="hookup">An event hookup is the last line of its component. Everything else stands before the hookups, so that setting a
	/// property does not raise an event yet.</param>
	T WithStatement<T>(T method, string elementId, SyntaxNode statement, bool hookup = false) where T : SyntaxNode
	{
		var statements = StatementsOf(method);
		// What the statement mentions must have been created before.
		var mentioned = statement.DescendantNodes().Select(node => node switch {
			IdentifierNameSyntax name => name.Identifier.ValueText,
			VbSyntax.IdentifierNameSyntax name => name.Identifier.ValueText,
			_ => null
		}).OfType<string>().ToHashSet(NameComparer);
		var first = statements.FindLastIndex(item => CreatedBy(item).Any(mentioned.Contains)) + 1;

		int index;
		if (elementId.Length == 0) {
			index = hookup ? -1 : statements.FindIndex(item => NormalizeTarget(TargetOf(item)) is "Controls.Add" or "Controls.AddRange");
			if (index < first) index = EndOfLines(statements, item => hookup || !IsHookup(item));
			// The comment above the form's lines stays above them.
			else if (index < statements.Count && HasComment(statements[index]) && (index == 0 || !IsOfForm(statements[index - 1]))) {
				statement = statement.WithLeadingTrivia(statements[index].GetLeadingTrivia());
				statements[index] = statements[index].WithoutLeadingTrivia();
			}
		} else {
			// "splitContainer1.Panel1" is set among the lines of splitContainer1.
			var owner = elementId.Split('.')[0];
			index = statements.FindLastIndex(item => !IsEnd(item) && (hookup || !IsHookup(item))
				&& NormalizeTarget(TargetOf(item)).StartsWith(owner + ".", NameComparison)) + 1;
			if (index == 0) {
				// It has only been created: its lines begin above those of the form.
				index = statements.FindIndex(IsOfForm);
				if (index < first) index = EndOfLines(statements);
				if (HeadingLike(statements, owner) is { } heading)
					statement = statement.WithLeadingTrivia(IsVisualBasic ? Vb.SyntaxFactory.ParseLeadingTrivia(heading) : SyntaxFactory.ParseLeadingTrivia(heading));
			}
		}
		statements.Insert(Math.Max(index, first), statement);
		return WithStatements(method, statements);
	}

	/// <summary>InitializeComponent with new statements at the end of the form's lines, before the calls that resume the layout.</summary>
	static T WithStatementsAtEnd<T>(T method, params SyntaxNode[] added) where T : SyntaxNode
	{
		var statements = StatementsOf(method);
		statements.InsertRange(EndOfLines(statements), added);
		return WithStatements(method, statements);
	}

	StringComparer NameComparer => IsVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	static T WithStatements<T>(T method, IEnumerable<SyntaxNode> statements) where T : SyntaxNode
		=> (T)(SyntaxNode)(method switch {
			VbSyntax.MethodBlockSyntax vb => vb.WithStatements(Vb.SyntaxFactory.List(statements.Cast<VbSyntax.StatementSyntax>())),
			MethodDeclarationSyntax cs => cs.WithBody(cs.Body!.WithStatements(SyntaxFactory.List(statements.Cast<StatementSyntax>()))),
			_ => throw new ArgumentException("Not a method.", nameof(method))
		});

	/// <summary>The place after the last statement that is not one of the calls which end the method.</summary>
	static int EndOfLines(List<SyntaxNode> statements, Func<SyntaxNode, bool>? counts = null)
	{
		var last = statements.FindLastIndex(item => !IsEnd(item) && (counts == null || counts(item)));
		if (last >= 0) return last + 1;
		// The form has no lines yet, only calls such as SuspendLayout and ResumeLayout.
		var end = statements.FindIndex(item => TargetOf(item).Split('.').Last() is "ResumeLayout" or "PerformLayout" or "EndInit");
		return end < 0 ? statements.Count : end;
	}

	static bool IsEnd(SyntaxNode statement)
		=> TargetOf(statement).Split('.').Last() is "ResumeLayout" or "PerformLayout" or "SuspendLayout" or "BeginInit" or "EndInit";

	static bool IsHookup(SyntaxNode statement) => statement is VbSyntax.AddRemoveHandlerStatementSyntax
		or ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } };

	/// <summary>Whether the statement sets something of the form itself: "this.Text = ...", but not "this.button1 = new ...".</summary>
	bool IsOfForm(SyntaxNode statement)
	{
		var target = NormalizeTarget(TargetOf(statement));
		if (IsEnd(statement) || target.Length == 0) return false;
		return target.StartsWith("Controls.", NameComparison) || IsPropertyOfForm(target);
	}

	bool IsPropertyOfForm(string name) => GetHost().RootComponent.GetType().GetMember(name, MemberTypes.Property,
		BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | (IsVisualBasic ? BindingFlags.IgnoreCase : 0)).Length > 0;

	/// <summary>The names of the components and local variables that the statement creates.</summary>
	IEnumerable<string> CreatedBy(SyntaxNode statement)
	{
		switch (statement) {
			case LocalDeclarationStatementSyntax local:
				return local.Declaration.Variables.Select(variable => variable.Identifier.ValueText);
			case VbSyntax.LocalDeclarationStatementSyntax local:
				return local.Declarators.SelectMany(declarator => declarator.Names).Select(name => name.Identifier.ValueText);
			case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax } or VbSyntax.AssignmentStatementSyntax:
				var target = NormalizeTarget(TargetOf(statement));
				return target.IndexOfAny(['.', '(', '[']) < 0 && !IsPropertyOfForm(target) ? [target] : [];
			default:
				return [];
		}
	}

	/// <summary>The comment above the lines of a component, as the file has it above those of another one or of the form: its name between two
	/// empty comments. Null when the file has none.</summary>
	static string? HeadingLike(IEnumerable<SyntaxNode> statements, string name)
	{
		foreach (var statement in statements) {
			var lines = statement.GetLeadingTrivia().Where(IsComment).Select(trivia => trivia.ToString()).TakeLast(3).ToArray();
			if (lines.Length < 3 || lines[0].Trim() is not ("//" or "'") || lines[2].Trim() != lines[0].Trim()) continue;
			var text = lines[1].TrimEnd();
			var start = lines[0].Trim().Length;
			while (start < text.Length && text[start] == ' ') start++;
			if (start < text.Length && SyntaxFacts.IsValidIdentifier(text[start..])) return $"{lines[0]}\n{text[..start]}{name}\n{lines[2]}\n";
		}
		return null;
	}

	static bool IsComment(SyntaxTrivia trivia) => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(Vb.SyntaxKind.CommentTrivia);

	static bool HasComment(SyntaxNode statement) => statement.GetLeadingTrivia().Any(IsComment);

	/// <summary>What the statement sets, hooks up or calls, as it is written.</summary>
	internal static string TargetOf(SyntaxNode statement) => statement switch {
		ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax set } => set.Left.ToString(),
		ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call } => call.Expression.ToString(),
		VbSyntax.AssignmentStatementSyntax set => set.Left.ToString(),
		VbSyntax.AddRemoveHandlerStatementSyntax hookup => hookup.EventExpression.ToString(),
		VbSyntax.ExpressionStatementSyntax { Expression: VbSyntax.InvocationExpressionSyntax call } => call.Expression.ToString(),
		_ => ""
	};
}
