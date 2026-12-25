// Copyright (c) 2026 OpenDevelop contributors
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.

using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>
	/// Produces the conventional WinForms <c>ComponentResourceManager.GetObject</c> binding for a
	/// newly created image resource. This is intentionally a syntax-only, parent-side operation:
	/// callers must apply its result together with the resource bytes in one document transaction.
	/// </summary>
	internal static class ResourceImageSourceBinding
	{
		public static bool TryAddCSharpBinding(string source, string componentName, string propertyName,
			string propertyTypeName, string resourceKey, out string updated, out string error)
		{
			updated = source;
			if (!ValidateArguments(componentName, propertyName, propertyTypeName, resourceKey, out error)) return false;
			var tree = CSharpSyntaxTree.ParseText(source);
			if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) {
				error = "The designer source has syntax errors.";
				return false;
			}
			var root = tree.GetCompilationUnitRoot();
			var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(item =>
				item.Identifier.ValueText == "InitializeComponent" && item.ParameterList.Parameters.Count == 0 && item.Body != null).ToArray();
			var method = methods.Length == 1 ? methods[0] : null;
			var classDeclaration = method?.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
			if (method == null || classDeclaration == null) {
				error = "The designer source has no unambiguous InitializeComponent method.";
				return false;
			}
			var target = CSharpTarget(componentName, propertyName);
			if (method.Body!.DescendantNodes().OfType<AssignmentExpressionSyntax>().Any(item => item.Left.ToString() == target)) {
				error = "The image property already has a source assignment.";
				return false;
			}
			var resourcesName = UniqueCSharpResourcesName(method.Body);
			var resourceDeclaration = SyntaxFactory.ParseStatement("var " + resourcesName
				+ " = new System.ComponentModel.ComponentResourceManager(typeof(" + classDeclaration.Identifier.ValueText + "));\n");
			var assignment = SyntaxFactory.ParseStatement(target + " = ((" + propertyTypeName + ")(" + resourcesName
				+ ".GetObject(" + SyntaxFactory.Literal(resourceKey).ToFullString() + ")));\n");
			var statements = method.Body.Statements.Insert(0, resourceDeclaration);
			var insertAt = statements.TakeWhile(item => !IsCSharpResumeLayout(item)).Count();
			statements = statements.Insert(insertAt, assignment);
			updated = root.ReplaceNode(method, method.WithBody(method.Body.WithStatements(statements))).ToFullString();
			error = "";
			return true;
		}

		public static bool TryAddVisualBasicBinding(string source, string componentName, string propertyName,
			string propertyTypeName, string resourceKey, out string updated, out string error)
		{
			updated = source;
			if (!ValidateArguments(componentName, propertyName, propertyTypeName, resourceKey, out error)) return false;
			var tree = Vb.VisualBasicSyntaxTree.ParseText(source);
			if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) {
				error = "The designer source has syntax errors.";
				return false;
			}
			var root = (VbSyntax.CompilationUnitSyntax)tree.GetRoot();
			var methods = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().Where(item =>
				item.BlockStatement is VbSyntax.MethodStatementSyntax statement
				&& statement.DeclarationKeyword.IsKind(Vb.SyntaxKind.SubKeyword) && statement.Identifier.ValueText == "InitializeComponent"
				&& statement.ParameterList.Parameters.Count == 0).ToArray();
			var method = methods.Length == 1 ? methods[0] : null;
			var classBlock = method?.Ancestors().OfType<VbSyntax.ClassBlockSyntax>().FirstOrDefault();
			if (method == null || classBlock == null) {
				error = "The designer source has no unambiguous InitializeComponent method.";
				return false;
			}
			var target = VisualBasicTarget(componentName, propertyName);
			if (method.Statements.OfType<VbSyntax.AssignmentStatementSyntax>().Any(item => item.Left.ToString() == target)) {
				error = "The image property already has a source assignment.";
				return false;
			}
			var resourcesName = UniqueVisualBasicResourcesName(method);
			var declaration = Vb.SyntaxFactory.ParseExecutableStatement("Dim " + resourcesName + " As New System.ComponentModel.ComponentResourceManager(GetType("
				+ classBlock.BlockStatement.Identifier.ValueText + "))");
			var escapedKey = resourceKey.Replace("\"", "\"\"", StringComparison.Ordinal);
			var assignment = Vb.SyntaxFactory.ParseExecutableStatement(target + " = CType(" + resourcesName + ".GetObject(\"" + escapedKey + "\"), " + propertyTypeName + ")");
			var statements = method.Statements.Insert(0, declaration);
			var insertAt = statements.TakeWhile(item => !IsVisualBasicResumeLayout(item)).Count();
			statements = statements.Insert(insertAt, assignment);
			updated = root.ReplaceNode(method, method.WithStatements(statements)).ToFullString();
			error = "";
			return true;
		}

		/// <summary>Assigns <paramref name="expression"/> to a property in InitializeComponent, or removes the assignment when it is empty.
		/// Nothing else of the text changes. The form itself has the component name "".</summary>
		public static string SetAssignment(string source, bool visualBasic, string componentName, string propertyName, string expression)
		{
			var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var root = (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(source) : CSharpSyntaxTree.ParseText(source)).GetRoot();
			var statements = root.DescendantNodes().Select(node => node switch {
				MethodDeclarationSyntax { Identifier.ValueText: "InitializeComponent", Body: { } body } => body.Statements.Cast<SyntaxNode>().ToList(),
				VbSyntax.MethodBlockSyntax { BlockStatement: VbSyntax.MethodStatementSyntax method } block when method.Identifier.ValueText.Equals("InitializeComponent", comparison)
					=> block.Statements.Cast<SyntaxNode>().ToList(),
				_ => null
			}).FirstOrDefault(found => found != null) ?? throw new InvalidOperationException("The designer source has no InitializeComponent method.");
			var target = componentName.Length == 0 ? propertyName : componentName + "." + propertyName;
			var existing = statements.Select(statement => (Statement: statement, Sides: Sides(statement))).Where(item => item.Sides.Left != null).ToList();
			var assignment = existing.LastOrDefault(item => Name(item.Sides.Left).Equals(target, comparison));
			if (assignment.Statement != null) {
				if (!string.IsNullOrEmpty(expression))
					return source.Substring(0, assignment.Sides.Right.SpanStart) + expression + source.Substring(assignment.Sides.Right.Span.End);
				return RemoveStatement(source, assignment.Statement);
			}
			if (string.IsNullOrEmpty(expression)) return source;
			// After the last value of the same component, spelled as that one is.
			var sibling = componentName.Length == 0
				? existing.LastOrDefault(item => Name(item.Sides.Left) is var name && !name.Contains('.') && item.Sides.Right is not (ObjectCreationExpressionSyntax or VbSyntax.ObjectCreationExpressionSyntax) || Name(item.Sides.Left) is "ClientSize" or "Size")
				: existing.LastOrDefault(item => Name(item.Sides.Left).Equals(componentName, comparison) || Name(item.Sides.Left).StartsWith(componentName + ".", comparison));
			if (sibling.Statement == null) throw new InvalidOperationException("The designer source assigns nothing to " + (componentName.Length == 0 ? "the form." : componentName + "."));
			var prefix = sibling.Sides.Left.ToString();
			prefix = prefix.StartsWith("this.", StringComparison.Ordinal) ? "this." : prefix.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? "Me." : "";
			var at = sibling.Statement.SpanStart;
			var line = at == 0 ? 0 : source.LastIndexOf('\n', at - 1) + 1;
			var indentation = source.Substring(line, at - line);
			if (!string.IsNullOrWhiteSpace(indentation)) indentation = "";
			return source.Insert(sibling.Statement.Span.End, (source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + indentation
				+ prefix + target + " = " + expression + (visualBasic ? "" : ";"));

			static (SyntaxNode Left, SyntaxNode Right) Sides(SyntaxNode statement) => statement switch {
				ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax csharp } => (csharp.Left, csharp.Right),
				VbSyntax.AssignmentStatementSyntax basic => (basic.Left, basic.Right),
				_ => (null, null)
			};
			static string Name(SyntaxNode left)
			{
				var text = left.ToString();
				return text.StartsWith("this.", StringComparison.Ordinal) ? text.Substring(5) : text.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? text.Substring(3) : text;
			}
		}

		/// <summary>Takes a statement out of the text: its whole line, unless something else is on it.</summary>
		internal static string RemoveStatement(string source, SyntaxNode statement)
		{
			var (start, end) = (statement.SpanStart, statement.Span.End);
			var lineStart = start == 0 ? 0 : source.LastIndexOf('\n', start - 1) + 1;
			var lineEnd = source.IndexOf('\n', end);
			if (lineEnd >= 0 && string.IsNullOrWhiteSpace(source.Substring(lineStart, start - lineStart)) && string.IsNullOrWhiteSpace(source.Substring(end, lineEnd - end)))
				(start, end) = (lineStart, lineEnd + 1);
			return source.Remove(start, end - start);
		}

		static bool ValidateArguments(string componentName, string propertyName, string propertyTypeName, string resourceKey, out string error)
		{
			if ((componentName != "$this" && !IsIdentifier(componentName)) || !IsIdentifier(propertyName)
				|| !IsSupportedPropertyType(propertyTypeName) || String.IsNullOrWhiteSpace(resourceKey)) {
				error = "The component name, property name, type, and resource key must be valid.";
				return false;
			}
			error = "";
			return true;
		}

		static bool IsIdentifier(string value) => !String.IsNullOrEmpty(value) && SyntaxFacts.IsValidIdentifier(value);
		static bool IsSupportedPropertyType(string value) => value is "System.Drawing.Image" or "System.Drawing.Bitmap" or "System.Drawing.Icon";
		static string CSharpTarget(string componentName, string propertyName) => componentName == "$this" ? "this." + propertyName : "this." + componentName + "." + propertyName;
		static string VisualBasicTarget(string componentName, string propertyName) => componentName == "$this" ? "Me." + propertyName : "Me." + componentName + "." + propertyName;
		static string UniqueCSharpResourcesName(BlockSyntax body) => UniqueResourcesName(body.DescendantTokens().Select(token => token.ValueText), StringComparer.Ordinal);
		static string UniqueVisualBasicResourcesName(VbSyntax.MethodBlockSyntax method) => UniqueResourcesName(method.DescendantTokens().Select(token => token.ValueText), StringComparer.OrdinalIgnoreCase);
		static string UniqueResourcesName(System.Collections.Generic.IEnumerable<string> names, StringComparer comparer)
		{
			var set = names.ToHashSet(comparer);
			for (var suffix = 0;; suffix++) {
				var candidate = suffix == 0 ? "resources" : "resources" + suffix;
				if (!set.Contains(candidate)) return candidate;
			}
		}
		static bool IsCSharpResumeLayout(StatementSyntax statement) => statement.ToString().Contains("ResumeLayout", StringComparison.Ordinal);
		static bool IsVisualBasicResumeLayout(VbSyntax.StatementSyntax statement) => statement.ToString().Contains("ResumeLayout", StringComparison.OrdinalIgnoreCase);
	}
}
