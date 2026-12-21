// Copyright (c) 2026 LeXtudio Inc.
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSS = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBS = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace Debugger.AddIn.Service
{
	/// <summary>A name used on a line of the stopped method. <see cref="IsMember"/>: a field or an auto-property, not a local or a parameter.</summary>
	public sealed record NameOnLine(int Line, string Name, bool IsMember);

	/// <summary>
	/// What the text alone says about the method the program is stopped in: the variables its lines use, up to the current
	/// statement, and the lines this call cannot run any more. Only syntax is read, so it needs no project and runs nothing.
	/// </summary>
	public sealed class StoppedMethod
	{
		readonly SourceText text;
		readonly SyntaxNode root;
		readonly SyntaxNode body;
		readonly SyntaxNode method;
		readonly SyntaxToken stop;
		readonly SyntaxNode statement;
		readonly bool isVisualBasic;

		StoppedMethod(SourceText text, SyntaxNode root, SyntaxToken stop, bool isVisualBasic)
		{
			this.text = text;
			this.root = root;
			this.stop = stop;
			this.isVisualBasic = isVisualBasic;
			if (isVisualBasic) {
				method = stop.Parent?.AncestorsAndSelf().FirstOrDefault(n => n is VBS.MethodBlockBaseSyntax or VBS.LambdaExpressionSyntax);
				body = method;
				statement = stop.Parent?.AncestorsAndSelf().FirstOrDefault(n => n is VBS.StatementSyntax);
				return;
			}
			method = stop.Parent?.AncestorsAndSelf().FirstOrDefault(IsMethod);
			body = method switch {
				CSS.BaseMethodDeclarationSyntax m => (SyntaxNode)m.Body ?? m.ExpressionBody,
				CSS.AccessorDeclarationSyntax a => (SyntaxNode)a.Body ?? a.ExpressionBody,
				CSS.LocalFunctionStatementSyntax l => (SyntaxNode)l.Body ?? l.ExpressionBody,
				CSS.AnonymousFunctionExpressionSyntax f => f.Body,
				CSS.PropertyDeclarationSyntax p => p.ExpressionBody,
				CSS.IndexerDeclarationSyntax i => i.ExpressionBody,
				// Top-level statements.
				CSS.CompilationUnitSyntax unit => unit,
				_ => null,
			};
			statement = stop.Parent?.AncestorsAndSelf().TakeWhile(n => n != body).OfType<CSS.StatementSyntax>().FirstOrDefault();
		}

		/// <summary>
		/// The method <paramref name="source"/> has at the 1-based position, or null when the file is neither C# nor Visual Basic
		/// or the position is in no method, or in code <paramref name="symbols"/> switch off, so that they are not those of the build.
		/// </summary>
		public static StoppedMethod Find(string fileName, string source, int line, int column, IEnumerable<string> symbols = null)
		{
			bool isVisualBasic = string.Equals(Path.GetExtension(fileName), ".vb", StringComparison.OrdinalIgnoreCase);
			if (!isVisualBasic && !string.Equals(Path.GetExtension(fileName), ".cs", StringComparison.OrdinalIgnoreCase))
				return null;
			var text = SourceText.From(source);
			if (line < 1 || line > text.Lines.Count)
				return null;
			var root = isVisualBasic
				? VB.VisualBasicSyntaxTree.ParseText(text).GetRoot()
				: CS.CSharpSyntaxTree.ParseText(text, new CS.CSharpParseOptions(CS.LanguageVersion.Preview, preprocessorSymbols: symbols)).GetRoot();
			var textLine = text.Lines[line - 1];
			int position = Math.Min(textLine.Start + Math.Max(0, column - 1), textLine.End);
			// Without a column, or on the indentation, the line's first code is meant.
			while (position < textLine.End && char.IsWhiteSpace(text[position]))
				position++;
			if (root.FindTrivia(position).RawKind is (int)CS.SyntaxKind.DisabledTextTrivia or (int)VB.SyntaxKind.DisabledTextTrivia)
				return null;
			var found = new StoppedMethod(text, root, root.FindToken(position), isVisualBasic);
			return found.body == null ? null : found;
		}

		static bool IsMethod(SyntaxNode node) => node is CSS.BaseMethodDeclarationSyntax or CSS.AccessorDeclarationSyntax or CSS.LocalFunctionStatementSyntax
			or CSS.AnonymousFunctionExpressionSyntax or CSS.PropertyDeclarationSyntax { ExpressionBody: not null } or CSS.IndexerDeclarationSyntax { ExpressionBody: not null }
			or CSS.CompilationUnitSyntax;

		int LineOf(int position) => text.Lines.GetLineFromPosition(position).LineNumber + 1;

		#region Names

		/// <summary>
		/// The variables each line uses, from the method's start to the current statement, once per line and in their order. A name
		/// that belongs to another scope than the one the program is in (the counter of a loop that ended) is left out, and so is what
		/// the current statement is about to declare.
		/// </summary>
		public IReadOnlyList<NameOnLine> GetNames()
		{
			var comparer = isVisualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
			int end = statement == null ? stop.Span.End : isVisualBasic || stop.Parent == statement || !IsCompound(statement)
				? Math.Max(stop.Span.End, isVisualBasic ? stop.Parent.AncestorsAndSelf().OfType<VBS.StatementSyntax>().First().Span.End : HeaderEnd(statement))
				: stop.Span.End;
			// In a lambda or a local function also those of the methods around it, which it may capture.
			var outermost = method.AncestorsAndSelf().Last(n => n == method || n is not CSS.CompilationUnitSyntax && IsMethod(n) || n is CSS.GlobalStatementSyntax or VBS.MethodBlockBaseSyntax);
			if (outermost is CSS.GlobalStatementSyntax)
				outermost = root;
			var scopes = outermost.DescendantNodes(n => n == outermost || !IsNested(n) || n.Span.Contains(method.Span))
				.Select(n => (Node: n, Token: DeclaredName(n))).Where(d => d.Token != default)
				.ToLookup(d => d.Token.ValueText, d => (d.Token, Scope: ScopeOf(d.Node)), comparer);
			var members = FindMembers(comparer);
			var result = new List<NameOnLine>();
			var tokens = method.DescendantTokens(n => n == method || !IsNested(n)).TakeWhile(t => t.SpanStart < end);
			if (method is CSS.CompilationUnitSyntax unit)
				tokens = tokens.Where(t => t.Parent.AncestorsAndSelf().Any(n => n is CSS.GlobalStatementSyntax));
			foreach (var token in tokens) {
				string name = token.ValueText;
				if (string.IsNullOrEmpty(name) || token.Parent == null)
					continue;
				var declarations = scopes[name].ToList();
				bool declares = declarations.Any(d => d.Token == token);
				bool isMember = false;
				if (declares) {
					// Its value is not there before the statement has run.
					if (statement != null && statement.Span.Contains(token.SpanStart) && token.SpanStart >= CurrentStart && method.Span.Contains(statement.Span))
						continue;
				} else if (!IsRead(token, out bool throughThis)) {
					continue;
				} else {
					isMember = throughThis || declarations.All(d => !d.Scope.Span.Contains(token.SpanStart));
					if (isMember && !members.Contains(name))
						continue;
				}
				if (!isMember) {
					var scope = declarations.Where(d => d.Scope.Span.Contains(token.SpanStart)).OrderBy(d => d.Scope.Span.Length).Select(d => d.Scope).FirstOrDefault();
					if (scope == null || !scope.Span.Contains(stop.SpanStart))
						continue;
				}
				var item = new NameOnLine(LineOf(token.SpanStart), name, isMember);
				if (!result.Any(r => r.Line == item.Line && comparer.Equals(r.Name, item.Name)))
					result.Add(item);
			}
			return result;
		}

		int CurrentStart => isVisualBasic ? statement.SpanStart : IsCompound(statement) ? stop.SpanStart : statement.SpanStart;

		static bool IsNested(SyntaxNode node) => node is CSS.AnonymousFunctionExpressionSyntax or CSS.LocalFunctionStatementSyntax or CSS.BaseTypeDeclarationSyntax or VBS.LambdaExpressionSyntax;

		static bool IsCompound(SyntaxNode node) => HeaderEnd(node) != node.Span.End;

		/// <summary>Where the statement's own line of code ends: before the statements inside it.</summary>
		static int HeaderEnd(SyntaxNode node)
		{
			var inner = node.ChildNodes().FirstOrDefault(n => n is CSS.StatementSyntax or CSS.SwitchSectionSyntax && node is not CSS.LocalFunctionStatementSyntax);
			return inner?.SpanStart ?? node.Span.End;
		}

		static SyntaxToken DeclaredName(SyntaxNode node) => node switch {
			CSS.ParameterSyntax p => p.Identifier,
			CSS.VariableDeclaratorSyntax v => v.Identifier,
			CSS.SingleVariableDesignationSyntax d => d.Identifier,
			CSS.ForEachStatementSyntax f => f.Identifier,
			CSS.CatchDeclarationSyntax c => c.Identifier,
			VBS.ModifiedIdentifierSyntax m => m.Identifier,
			VBS.CatchStatementSyntax { IdentifierName: { } name } => name.Identifier,
			VBS.ForStatementSyntax { ControlVariable: VBS.IdentifierNameSyntax name } => name.Identifier,
			VBS.ForEachStatementSyntax { ControlVariable: VBS.IdentifierNameSyntax name } => name.Identifier,
			_ => default,
		};

		static SyntaxNode ScopeOf(SyntaxNode declaration)
		{
			foreach (var node in declaration.AncestorsAndSelf()) {
				if (IsMethod(node) || node is VBS.MethodBlockBaseSyntax or VBS.LambdaExpressionSyntax)
					return node;
				if (node is CSS.BlockSyntax or CSS.CommonForEachStatementSyntax or CSS.ForStatementSyntax or CSS.WhileStatementSyntax or CSS.SwitchSectionSyntax
					or CSS.CatchClauseSyntax or CSS.UsingStatementSyntax or CSS.FixedStatementSyntax
					or VBS.ForOrForEachBlockSyntax or VBS.WhileBlockSyntax or VBS.DoLoopBlockSyntax or VBS.UsingBlockSyntax or VBS.CatchBlockSyntax
					or VBS.TryBlockSyntax or VBS.FinallyBlockSyntax or VBS.MultiLineIfBlockSyntax or VBS.ElseIfBlockSyntax or VBS.ElseBlockSyntax or VBS.CaseBlockSyntax or VBS.WithBlockSyntax)
					return node;
			}
			return declaration;
		}

		/// <summary>Whether the token stands for a variable's value: no type, method, label, argument name or another object's member.</summary>
		static bool IsRead(SyntaxToken token, out bool throughThis)
		{
			throughThis = false;
			if (token.Parent is VBS.IdentifierNameSyntax vb) {
				if (vb.Parent is VBS.MemberAccessExpressionSyntax access && access.Name == vb) {
					throughThis = access.Expression is VBS.MeExpressionSyntax;
					return throughThis && access.Parent is not VBS.InvocationExpressionSyntax;
				}
				return vb.Parent is VBS.ExpressionSyntax or VBS.ArgumentSyntax or VBS.EqualsValueSyntax or VBS.ExecutableStatementSyntax or VBS.InterpolationSyntax
						or VBS.IfStatementSyntax or VBS.ElseIfStatementSyntax or VBS.WhileStatementSyntax or VBS.WhileOrUntilClauseSyntax or VBS.SelectStatementSyntax
						or VBS.ForStatementSyntax or VBS.ForEachStatementSyntax or VBS.ForStepClauseSyntax or VBS.UsingStatementSyntax or VBS.CaseClauseSyntax or VBS.CollectionInitializerSyntax
					&& vb.Parent is not (VBS.TypeSyntax or VBS.NameOfExpressionSyntax or VBS.ObjectCreationExpressionSyntax);
			}
			if (token.Parent is not CSS.IdentifierNameSyntax name)
				return false;
			if (name.Parent is CSS.MemberAccessExpressionSyntax member && member.Name == name) {
				throughThis = member.Expression is CSS.ThisExpressionSyntax;
				return throughThis && member.Parent is not CSS.InvocationExpressionSyntax;
			}
			if (name.Parent is CSS.AssignmentExpressionSyntax { Parent: CSS.InitializerExpressionSyntax { RawKind: (int)CS.SyntaxKind.ObjectInitializerExpression } } set && set.Left == name)
				return false;
			// The name in "x => ..." is a declaration, and nameof(x) reads nothing.
			if (name.Parent is CSS.ArgumentSyntax { Parent.Parent: CSS.InvocationExpressionSyntax { Expression: CSS.IdentifierNameSyntax { Identifier.ValueText: "nameof" } } })
				return false;
			if (name.Parent is CSS.InvocationExpressionSyntax call && call.Expression == name)
				return false;
			return name.Parent is not (CSS.NameColonSyntax or CSS.NameEqualsSyntax or CSS.MemberBindingExpressionSyntax or CSS.QualifiedNameSyntax or CSS.TypeArgumentListSyntax
				or CSS.VariableDeclarationSyntax or CSS.ParameterSyntax or CSS.ObjectCreationExpressionSyntax or CSS.DeclarationExpressionSyntax or CSS.DeclarationPatternSyntax
				or CSS.ArrayTypeSyntax or CSS.NullableTypeSyntax or CSS.TypeOfExpressionSyntax or CSS.CatchDeclarationSyntax or CSS.GotoStatementSyntax or CSS.AttributeSyntax
				or CSS.SubpatternSyntax or CSS.ExpressionColonSyntax);
		}

		/// <summary>
		/// The fields and auto-properties the type declares in this file: reading one runs no code of the program. A property another type can
		/// override or implement is none of them, as its getter may be written there.
		/// </summary>
		HashSet<string> FindMembers(StringComparer comparer)
		{
			var result = new HashSet<string>(comparer);
			if (isVisualBasic) {
				var block = method.Ancestors().OfType<VBS.TypeBlockSyntax>().FirstOrDefault(b => b is not VBS.InterfaceBlockSyntax);
				foreach (var member in block?.Members ?? default) {
					if (member is VBS.FieldDeclarationSyntax field)
						result.UnionWith(field.Declarators.SelectMany(d => d.Names).Select(n => n.Identifier.ValueText));
					else if (member is VBS.PropertyStatementSyntax property && !property.Modifiers.Any(m => (VB.SyntaxKind)m.RawKind is VB.SyntaxKind.MustOverrideKeyword
						or VB.SyntaxKind.OverridableKeyword or VB.SyntaxKind.OverridesKeyword))
						result.Add(property.Identifier.ValueText);
				}
				return result;
			}
			var type = method.Ancestors().OfType<CSS.TypeDeclarationSyntax>().FirstOrDefault();
			foreach (var member in type?.Members ?? default) {
				if (member is CSS.FieldDeclarationSyntax field)
					result.UnionWith(field.Declaration.Variables.Select(v => v.Identifier.ValueText));
				else if (member is CSS.PropertyDeclarationSyntax { ExpressionBody: null, AccessorList: { } accessors } property && type is not CSS.InterfaceDeclarationSyntax
					&& !property.Modifiers.Any(m => (CS.SyntaxKind)m.RawKind is CS.SyntaxKind.AbstractKeyword or CS.SyntaxKind.VirtualKeyword or CS.SyntaxKind.OverrideKeyword
						or CS.SyntaxKind.ExternKeyword or CS.SyntaxKind.PartialKeyword)
					&& accessors.Accessors.FirstOrDefault(a => a.RawKind == (int)CS.SyntaxKind.GetAccessorDeclaration) is { Body: null, ExpressionBody: null })
					result.Add(property.Identifier.ValueText);
			}
			return result;
		}

		#endregion

		#region Lines that will not run

		[Flags]
		enum Exits { None = 0, Next = 1, Break = 2, Continue = 4, Leave = 8, GotoCase = 16 }

		HashSet<SyntaxNode> reached;

		/// <summary>
		/// The 1-based lines of the method that this call cannot reach any more from the current statement, whatever the values: before
		/// it unless a loop leads back, the other branches of what it is in, and what follows a return or a throw. Empty in Visual Basic,
		/// in a method with labels or conditional compilation (the build's symbols are not all known), and in an expression body.
		/// </summary>
		public IReadOnlyList<int> GetUnreachableLines()
		{
			if (isVisualBasic || body is not (CSS.BlockSyntax or CSS.CompilationUnitSyntax))
				return Array.Empty<int>();
			if (body.DescendantNodes(n => n == body || !IsNested(n)).Any(n => n is CSS.LabeledStatementSyntax))
				return Array.Empty<int>();
			if (body.DescendantTrivia().Any(t => t.RawKind == (int)CS.SyntaxKind.IfDirectiveTrivia))
				return Array.Empty<int>();
			// On the opening brace nothing has run yet.
			if (body is CSS.BlockSyntax block && stop == block.OpenBraceToken)
				return Array.Empty<int>();
			reached = new HashSet<SyntaxNode>();
			SyntaxNode at;
			Exits exits;
			if (body is CSS.BlockSyntax methodBlock && stop == methodBlock.CloseBraceToken) {
				at = body;
				exits = Exits.Next;
			} else if (stop.Parent is CSS.BlockSyntax inner && stop == inner.CloseBraceToken) {
				at = inner;
				exits = Exits.Next;
			} else {
				at = stop.Parent.AncestorsAndSelf().FirstOrDefault(n => n is CSS.StatementSyntax or CSS.CatchClauseSyntax or CSS.SwitchSectionSyntax);
				if (at == null || !body.Span.Contains(at.Span))
					return Array.Empty<int>();
				if (at is CSS.SwitchSectionSyntax)
					at = at.Parent;
				exits = Run(at);
				// A filter that says no hands the exception to the clauses after it.
				if (at is CSS.CatchClauseSyntax { Parent: CSS.TryStatementSyntax tried } clause && clause.Filter?.Span.Contains(stop.SpanStart) == true)
					foreach (var next in tried.Catches.Where(c => c.SpanStart > clause.SpanStart))
						exits |= Run(next);
			}
			while (at != body) {
				exits = Leave(at, exits);
				at = at.Parent;
			}
			var unreached = new SortedSet<int>();
			var kept = new HashSet<int>();
			Collect(body, unreached, kept);
			unreached.ExceptWith(kept);
			return unreached.ToList();
		}

		/// <summary>What can follow in <paramref name="child"/>'s parent once the child has ended in one of the ways of <paramref name="exits"/>.</summary>
		Exits Leave(SyntaxNode child, Exits exits)
		{
			switch (child.Parent) {
				case CSS.BlockSyntax block:
					return RunFrom(block.Statements, block.Statements.IndexOf((CSS.StatementSyntax)child) + 1, exits);
				case CSS.GlobalStatementSyntax:
					return exits;
				case CSS.CompilationUnitSyntax unit:
					var following = unit.Members.OfType<CSS.GlobalStatementSyntax>().Where(g => g.SpanStart > child.SpanStart).Select(g => g.Statement).ToList();
					return RunFrom(following, 0, exits);
				case CSS.SwitchSectionSyntax section:
					return RunFrom(section.Statements, section.Statements.IndexOf((CSS.StatementSyntax)child) + 1, exits);
				case CSS.SwitchStatementSyntax switchStatement:
					if (exits.HasFlag(Exits.GotoCase))
						exits |= Run(switchStatement);
					return After(exits & ~Exits.GotoCase, Exits.Break);
				case CSS.StatementSyntax loop when IsLoop(loop):
					// Round again: all of the loop, its condition included.
					if ((exits & (Exits.Next | Exits.Continue)) != 0)
						return Run(loop) | (exits & (Exits.Leave | Exits.GotoCase)) | (exits.HasFlag(Exits.Break) ? Exits.Next : 0);
					return After(exits, Exits.Break);
				case CSS.TryStatementSyntax tryStatement:
					// Anything in the block may throw, so its handlers stay possible.
					if (child == tryStatement.Block)
						foreach (var clause in tryStatement.Catches)
							exits |= Run(clause);
					if (tryStatement.Finally != null && child != tryStatement.Finally)
						Run(tryStatement.Finally);
					// What led here may have been a jump, which goes on afterwards.
					if (child == tryStatement.Finally) {
						var marked = reached;
						reached = new HashSet<SyntaxNode>();
						exits |= Run(tryStatement.Block);
						foreach (var clause in tryStatement.Catches)
							exits |= Run(clause);
						reached = marked;
					}
					return exits;
				default:
					return exits;
			}
		}

		static bool IsLoop(SyntaxNode node) => node is CSS.CommonForEachStatementSyntax or CSS.ForStatementSyntax or CSS.WhileStatementSyntax or CSS.DoStatementSyntax;

		/// <summary>A jump of the kind <paramref name="taken"/> ends here and the program goes on after the statement.</summary>
		static Exits After(Exits exits, Exits taken) => (exits & taken) != 0 ? (exits & ~taken) | Exits.Next : exits;

		Exits RunFrom(IReadOnlyList<CSS.StatementSyntax> statements, int index, Exits exits)
		{
			for (; index < statements.Count && exits.HasFlag(Exits.Next); index++)
				exits = (exits & ~Exits.Next) | Run(statements[index]);
			return exits;
		}

		/// <summary>Marks what runs when <paramref name="node"/> is entered at its start, and returns how it can end.</summary>
		Exits Run(SyntaxNode node)
		{
			reached.Add(node);
			switch (node) {
				case CSS.BlockSyntax block:
					return RunFrom(block.Statements, 0, Exits.Next);
				case CSS.IfStatementSyntax choice:
					return Run(choice.Statement) | (choice.Else != null ? Run(choice.Else.Statement) : Exits.Next);
				case CSS.SwitchStatementSyntax switchStatement: {
					var exits = switchStatement.Sections.SelectMany(s => s.Labels).Any(l => l is CSS.DefaultSwitchLabelSyntax) ? Exits.None : Exits.Next;
					foreach (var section in switchStatement.Sections) {
						reached.Add(section);
						exits |= RunFrom(section.Statements, 0, Exits.Next);
					}
					return After(exits & ~Exits.GotoCase, Exits.Break);
				}
				case CSS.StatementSyntax loop when IsLoop(loop): {
					var exits = Run(LoopBody(loop));
					bool endless = loop is CSS.WhileStatementSyntax { Condition.RawKind: (int)CS.SyntaxKind.TrueLiteralExpression }
						or CSS.DoStatementSyntax { Condition.RawKind: (int)CS.SyntaxKind.TrueLiteralExpression }
						or CSS.ForStatementSyntax { Condition: null or { RawKind: (int)CS.SyntaxKind.TrueLiteralExpression } };
					// A do whose body always leaves never gets to its condition.
					bool ends = !endless && (loop is not CSS.DoStatementSyntax || (exits & (Exits.Next | Exits.Continue)) != 0);
					return (exits & (Exits.Leave | Exits.GotoCase)) | (ends || exits.HasFlag(Exits.Break) ? Exits.Next : 0);
				}
				case CSS.TryStatementSyntax tryStatement: {
					var exits = Run(tryStatement.Block);
					foreach (var clause in tryStatement.Catches)
						exits |= Run(clause);
					if (tryStatement.Finally != null)
						Run(tryStatement.Finally);
					return exits;
				}
				case CSS.CatchClauseSyntax clause:
					return Run(clause.Block);
				case CSS.FinallyClauseSyntax last:
					return Run(last.Block);
				case CSS.UsingStatementSyntax s:
					return Run(s.Statement);
				case CSS.LockStatementSyntax s:
					return Run(s.Statement);
				case CSS.FixedStatementSyntax s:
					return Run(s.Statement);
				case CSS.CheckedStatementSyntax s:
					return Run(s.Block);
				case CSS.UnsafeStatementSyntax s:
					return Run(s.Block);
				case CSS.BreakStatementSyntax:
					return Exits.Break;
				case CSS.ContinueStatementSyntax:
					return Exits.Continue;
				case CSS.GotoStatementSyntax:
					return Exits.GotoCase;
				case CSS.ReturnStatementSyntax or CSS.ThrowStatementSyntax:
				case CSS.YieldStatementSyntax { RawKind: (int)CS.SyntaxKind.YieldBreakStatement }:
					return Exits.Leave;
				default:
					return Exits.Next;
			}
		}

		static CSS.StatementSyntax LoopBody(CSS.StatementSyntax loop) => loop switch {
			CSS.CommonForEachStatementSyntax l => l.Statement,
			CSS.ForStatementSyntax l => l.Statement,
			CSS.WhileStatementSyntax l => l.Statement,
			CSS.DoStatementSyntax l => l.Statement,
			_ => null,
		};

		/// <summary>Sorts the lines of what is under <paramref name="node"/> into those that can still run and those that cannot.</summary>
		void Collect(SyntaxNode node, SortedSet<int> unreached, HashSet<int> kept)
		{
			foreach (var child in node.ChildNodes()) {
				if (child is CSS.GlobalStatementSyntax or CSS.ElseClauseSyntax) {
					Collect(child, unreached, kept);
					continue;
				}
				if (child is not (CSS.StatementSyntax or CSS.SwitchSectionSyntax or CSS.CatchClauseSyntax or CSS.FinallyClauseSyntax))
					continue;
				if (child is CSS.LocalFunctionStatementSyntax) {
					// Something else may call it.
					AddLines(child.Span, kept);
					continue;
				}
				bool isReached = reached.Contains(child);
				if (!isReached && !child.DescendantNodes(n => !IsNested(n)).Any(reached.Contains) && !child.Span.Contains(stop.SpanStart)) {
					AddLines(child.Span, unreached);
				} else {
					if (IsCompound(child) || child is CSS.BlockSyntax || child is CSS.SwitchSectionSyntax or CSS.CatchClauseSyntax or CSS.FinallyClauseSyntax) {
						// Its own line, unless only something inside it can run.
						if (child is not CSS.BlockSyntax)
							AddLines(TextSpan.FromBounds(child.SpanStart, Math.Max(child.SpanStart, child.GetFirstToken().Span.End)), isReached || child is not CSS.StatementSyntax ? kept : unreached);
						Collect(child, unreached, kept);
					} else {
						AddLines(child.Span, kept);
					}
				}
				// A lambda made by a statement that ran can still be called, and a query still be read.
				foreach (var nested in child.DescendantNodes(n => !IsNested(n))) {
					if (nested is CSS.AnonymousFunctionExpressionSyntax { Block: { Statements.Count: > 0 } lambda })
						AddLines(TextSpan.FromBounds(lambda.Statements[0].SpanStart, lambda.Statements.Last().Span.End), kept);
					else if (nested is CSS.AnonymousFunctionExpressionSyntax { ExpressionBody: { } expression })
						AddLines(expression.Span, kept);
					else if (nested is CSS.QueryExpressionSyntax query)
						AddLines(query.Body.Span, kept);
				}
			}
		}

		void AddLines(TextSpan span, ICollection<int> lines)
		{
			for (int line = LineOf(span.Start); line <= LineOf(span.End); line++)
				if (!lines.Contains(line) && !string.IsNullOrWhiteSpace(text.Lines[line - 1].ToString()))
					lines.Add(line);
		}

		#endregion
	}
}
