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
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>
	/// Rewrites the designer source for an edited ImageList: the conventional
	/// <c>imageList1.ImageStream = (ImageListStreamer)(resources.GetObject("imageList1.ImageStream"))</c> binding and one
	/// <c>imageList1.Images.SetKeyName(i, "key")</c> per named image. A syntax-only, parent-side operation: callers apply the result
	/// together with the resource bytes in one document transaction. An empty key list removes the stream binding and every key.
	/// </summary>
	internal static class ImageListSourceEditing
	{
		const string StreamerType = "System.Windows.Forms.ImageListStreamer";

		public static bool TryRewriteCSharp(string source, string imageListName, string resourceKey, IReadOnlyList<string> keys,
			out string updated, out string error)
		{
			updated = source;
			if (!Validate(imageListName, resourceKey, out error)) return false;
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
			static string Normalize(ExpressionSyntax expression) => expression.ToString().Replace("this.", "", StringComparison.Ordinal);
			var streamTarget = imageListName + ".ImageStream";
			var imagesTarget = imageListName + ".Images";
			var statements = method.Body!.Statements.ToList();
			bool IsStream(StatementSyntax statement) => statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }
				&& Normalize(assignment.Left) == streamTarget;
			bool IsKeyName(StatementSyntax statement) => statement is ExpressionStatementSyntax {
				Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetKeyName" } access } }
				&& Normalize(access.Expression) == imagesTarget;
			var existingStream = statements.FindIndex(IsStream);
			// The stream's own key must be the one being written: another key means another resource this edit does not own.
			if (existingStream >= 0 && !statements[existingStream].ToString().Contains("\"" + resourceKey + "\"", StringComparison.Ordinal)) {
				error = "The image list's ImageStream is bound to a different resource key.";
				return false;
			}
			if (keys.Count == 0) {
				updated = Rebuild(root, method, statements.Where(item => !IsStream(item) && !IsKeyName(item)));
				return true;
			}
			var resourcesName = FindResourcesLocal(method.Body);
			var created = new List<StatementSyntax>();
			if (resourcesName == null) {
				resourcesName = UniqueName(method.Body.DescendantTokens().Select(token => token.ValueText), StringComparer.Ordinal);
				created.Add(SyntaxFactory.ParseStatement("var " + resourcesName + " = new System.ComponentModel.ComponentResourceManager(typeof("
					+ classDeclaration.Identifier.ValueText + "));\n"));
			}
			var creationIndex = statements.FindIndex(item => item is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment }
				&& Normalize(assignment.Left) == imageListName);
			if (existingStream < 0 && creationIndex < 0) {
				error = "The designer source never creates the image list '" + imageListName + "'.";
				return false;
			}
			var stream = existingStream >= 0 ? statements[existingStream] : SyntaxFactory.ParseStatement("this." + streamTarget + " = (("
				+ StreamerType + ")(" + resourcesName + ".GetObject(" + SyntaxFactory.Literal(resourceKey).ToFullString() + ")));\n");
			var names = new List<StatementSyntax>();
			for (var index = 0; index < keys.Count; index++)
				if (!String.IsNullOrEmpty(keys[index]))
					names.Add(SyntaxFactory.ParseStatement("this." + imagesTarget + ".SetKeyName(" + index + ", " + SyntaxFactory.Literal(keys[index]).ToFullString() + ");\n"));
			// Everything but the old key statements, with the stream binding and the keys where the stream was (or right after the creation).
			var kept = new List<StatementSyntax>();
			for (var index = 0; index < statements.Count; index++) {
				if (IsKeyName(statements[index]))
					continue;
				kept.Add(statements[index]);
				if (index == existingStream)
					kept.AddRange(names);
				else if (existingStream < 0 && index == creationIndex) {
					kept.Add(stream);
					kept.AddRange(names);
				}
			}
			updated = Rebuild(root, method, created.Concat(kept));
			error = "";
			return true;
		}

		public static bool TryRewriteVisualBasic(string source, string imageListName, string resourceKey, IReadOnlyList<string> keys,
			out string updated, out string error)
		{
			updated = source;
			if (!Validate(imageListName, resourceKey, out error)) return false;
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
			static string Normalize(VbSyntax.ExpressionSyntax expression) => expression.ToString().Replace("Me.", "", StringComparison.OrdinalIgnoreCase);
			var streamTarget = imageListName + ".ImageStream";
			var imagesTarget = imageListName + ".Images";
			var statements = method.Statements.ToList();
			bool IsStream(VbSyntax.StatementSyntax statement) => statement is VbSyntax.AssignmentStatementSyntax assignment
				&& String.Equals(Normalize(assignment.Left), streamTarget, StringComparison.OrdinalIgnoreCase);
			bool IsKeyName(VbSyntax.StatementSyntax statement) => statement is VbSyntax.ExpressionStatementSyntax {
				Expression: VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetKeyName" } access } }
				&& access.Expression != null && String.Equals(Normalize(access.Expression), imagesTarget, StringComparison.OrdinalIgnoreCase);
			var existingStream = statements.FindIndex(IsStream);
			if (existingStream >= 0 && !statements[existingStream].ToString().Contains("\"" + resourceKey.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"", StringComparison.Ordinal)) {
				error = "The image list's ImageStream is bound to a different resource key.";
				return false;
			}
			if (keys.Count == 0) {
				updated = Rebuild(root, method, statements.Where(item => !IsStream(item) && !IsKeyName(item)));
				return true;
			}
			var resourcesName = FindResourcesLocal(method);
			var created = new List<VbSyntax.StatementSyntax>();
			if (resourcesName == null) {
				resourcesName = UniqueName(method.DescendantTokens().Select(token => token.ValueText), StringComparer.OrdinalIgnoreCase);
				created.Add(Vb.SyntaxFactory.ParseExecutableStatement("Dim " + resourcesName + " As New System.ComponentModel.ComponentResourceManager(GetType("
					+ classBlock.BlockStatement.Identifier.ValueText + "))"));
			}
			var creationIndex = statements.FindIndex(item => item is VbSyntax.AssignmentStatementSyntax assignment
				&& String.Equals(Normalize(assignment.Left), imageListName, StringComparison.OrdinalIgnoreCase));
			if (existingStream < 0 && creationIndex < 0) {
				error = "The designer source never creates the image list '" + imageListName + "'.";
				return false;
			}
			var escapedKey = resourceKey.Replace("\"", "\"\"", StringComparison.Ordinal);
			var stream = existingStream >= 0 ? statements[existingStream] : Vb.SyntaxFactory.ParseExecutableStatement("Me." + streamTarget + " = CType("
				+ resourcesName + ".GetObject(\"" + escapedKey + "\"), " + StreamerType + ")");
			var names = new List<VbSyntax.StatementSyntax>();
			for (var index = 0; index < keys.Count; index++)
				if (!String.IsNullOrEmpty(keys[index]))
					names.Add(Vb.SyntaxFactory.ParseExecutableStatement("Me." + imagesTarget + ".SetKeyName(" + index + ", \"" + keys[index].Replace("\"", "\"\"", StringComparison.Ordinal) + "\")"));
			var kept = new List<VbSyntax.StatementSyntax>();
			for (var index = 0; index < statements.Count; index++) {
				if (IsKeyName(statements[index]))
					continue;
				kept.Add(statements[index]);
				if (index == existingStream)
					kept.AddRange(names);
				else if (existingStream < 0 && index == creationIndex) {
					kept.Add(stream);
					kept.AddRange(names);
				}
			}
			updated = Rebuild(root, method, created.Concat(kept));
			error = "";
			return true;
		}

		/// <summary>Writes only explicitly changed ImageSize/ColorDepth settings. A setting may be replaced when it is one plain
		/// assignment, or appended directly after the proven ImageList creation; any other source shape is rejected unchanged.</summary>
		public static bool TryRewriteCSharpSettings(string source, string imageListName, int? width, int? height, string colorDepth,
			out string updated, out string error)
		{
			updated = source;
			if (!ValidateSettings(imageListName, width, height, colorDepth, out error)) return false;
			var tree = CSharpSyntaxTree.ParseText(source);
			if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) { error = "The designer source has syntax errors."; return false; }
			var root = tree.GetCompilationUnitRoot();
			var methods = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(item => item.Identifier.ValueText == "InitializeComponent" && item.ParameterList.Parameters.Count == 0 && item.Body != null).ToArray();
			var method = methods.Length == 1 ? methods[0] : null;
			if (method == null) { error = "The designer source has no unambiguous InitializeComponent method."; return false; }
			static string Normalize(ExpressionSyntax expression) => expression.ToString().Replace("this.", "", StringComparison.Ordinal);
			var sizeTarget = imageListName + ".ImageSize";
			var depthTarget = imageListName + ".ColorDepth";
			var statements = method.Body!.Statements.ToList();
			bool IsAssignment(StatementSyntax statement, string target) => statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } && Normalize(assignment.Left) == target;
			bool Mentions(StatementSyntax statement, string target) => statement.ToString().Replace("this.", "", StringComparison.Ordinal).Contains(target, StringComparison.Ordinal);
			var sizeMatches = statements.Where(statement => IsAssignment(statement, sizeTarget)).ToList();
			var depthMatches = statements.Where(statement => IsAssignment(statement, depthTarget)).ToList();
			if ((width.HasValue && (sizeMatches.Count > 1 || statements.Any(statement => Mentions(statement, sizeTarget) && !IsAssignment(statement, sizeTarget))))
				|| (!String.IsNullOrEmpty(colorDepth) && (depthMatches.Count > 1 || statements.Any(statement => Mentions(statement, depthTarget) && !IsAssignment(statement, depthTarget))))) {
				error = "The image list's existing size or color-depth setting is not a single plain assignment.";
				return false;
			}
			var creation = statements.FindIndex(statement => statement is ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax assignment } && Normalize(assignment.Left) == imageListName);
			if ((width.HasValue && sizeMatches.Count == 0 || !String.IsNullOrEmpty(colorDepth) && depthMatches.Count == 0) && creation < 0) {
				error = "The designer source never creates the image list '" + imageListName + "'.";
				return false;
			}
			var replacementSize = width.HasValue ? SyntaxFactory.ParseStatement("this." + sizeTarget + " = new System.Drawing.Size(" + width.Value + ", " + height!.Value + ");\n") : null;
			var replacementDepth = !String.IsNullOrEmpty(colorDepth) ? SyntaxFactory.ParseStatement("this." + depthTarget + " = System.Windows.Forms.ColorDepth." + colorDepth + ";\n") : null;
			var rebuilt = new List<StatementSyntax>();
			for (var index = 0; index < statements.Count; index++) {
				if (replacementSize != null && IsAssignment(statements[index], sizeTarget)) rebuilt.Add(replacementSize);
				else if (replacementDepth != null && IsAssignment(statements[index], depthTarget)) rebuilt.Add(replacementDepth);
				else rebuilt.Add(statements[index]);
				if (index == creation) {
					if (replacementSize != null && sizeMatches.Count == 0) rebuilt.Add(replacementSize);
					if (replacementDepth != null && depthMatches.Count == 0) rebuilt.Add(replacementDepth);
				}
			}
			updated = Rebuild(root, method, rebuilt); error = ""; return true;
		}

		/// <summary>Visual Basic counterpart of <see cref="TryRewriteCSharpSettings"/>.</summary>
		public static bool TryRewriteVisualBasicSettings(string source, string imageListName, int? width, int? height, string colorDepth,
			out string updated, out string error)
		{
			updated = source;
			if (!ValidateSettings(imageListName, width, height, colorDepth, out error)) return false;
			var tree = Vb.VisualBasicSyntaxTree.ParseText(source);
			if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) { error = "The designer source has syntax errors."; return false; }
			var root = (VbSyntax.CompilationUnitSyntax)tree.GetRoot();
			var methods = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>().Where(item => item.BlockStatement is VbSyntax.MethodStatementSyntax statement && statement.DeclarationKeyword.IsKind(Vb.SyntaxKind.SubKeyword) && statement.Identifier.ValueText == "InitializeComponent" && statement.ParameterList.Parameters.Count == 0).ToArray();
			var method = methods.Length == 1 ? methods[0] : null;
			if (method == null) { error = "The designer source has no unambiguous InitializeComponent method."; return false; }
			static string Normalize(VbSyntax.ExpressionSyntax expression) => expression.ToString().Replace("Me.", "", StringComparison.OrdinalIgnoreCase);
			var sizeTarget = imageListName + ".ImageSize";
			var depthTarget = imageListName + ".ColorDepth";
			var statements = method.Statements.ToList();
			bool IsAssignment(VbSyntax.StatementSyntax statement, string target) => statement is VbSyntax.AssignmentStatementSyntax assignment && String.Equals(Normalize(assignment.Left), target, StringComparison.OrdinalIgnoreCase);
			bool Mentions(VbSyntax.StatementSyntax statement, string target) => statement.ToString().Replace("Me.", "", StringComparison.OrdinalIgnoreCase).IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0;
			var sizeMatches = statements.Where(statement => IsAssignment(statement, sizeTarget)).ToList();
			var depthMatches = statements.Where(statement => IsAssignment(statement, depthTarget)).ToList();
			if ((width.HasValue && (sizeMatches.Count > 1 || statements.Any(statement => Mentions(statement, sizeTarget) && !IsAssignment(statement, sizeTarget))))
				|| (!String.IsNullOrEmpty(colorDepth) && (depthMatches.Count > 1 || statements.Any(statement => Mentions(statement, depthTarget) && !IsAssignment(statement, depthTarget))))) {
				error = "The image list's existing size or color-depth setting is not a single plain assignment.";
				return false;
			}
			var creation = statements.FindIndex(statement => statement is VbSyntax.AssignmentStatementSyntax assignment && String.Equals(Normalize(assignment.Left), imageListName, StringComparison.OrdinalIgnoreCase));
			if ((width.HasValue && sizeMatches.Count == 0 || !String.IsNullOrEmpty(colorDepth) && depthMatches.Count == 0) && creation < 0) { error = "The designer source never creates the image list '" + imageListName + "'."; return false; }
			var replacementSize = width.HasValue ? Vb.SyntaxFactory.ParseExecutableStatement("Me." + sizeTarget + " = New System.Drawing.Size(" + width.Value + ", " + height!.Value + ")") : null;
			var replacementDepth = !String.IsNullOrEmpty(colorDepth) ? Vb.SyntaxFactory.ParseExecutableStatement("Me." + depthTarget + " = System.Windows.Forms.ColorDepth." + colorDepth) : null;
			var rebuilt = new List<VbSyntax.StatementSyntax>();
			for (var index = 0; index < statements.Count; index++) {
				if (replacementSize != null && IsAssignment(statements[index], sizeTarget)) rebuilt.Add(replacementSize);
				else if (replacementDepth != null && IsAssignment(statements[index], depthTarget)) rebuilt.Add(replacementDepth);
				else rebuilt.Add(statements[index]);
				if (index == creation) {
					if (replacementSize != null && sizeMatches.Count == 0) rebuilt.Add(replacementSize);
					if (replacementDepth != null && depthMatches.Count == 0) rebuilt.Add(replacementDepth);
				}
			}
			updated = Rebuild(root, method, rebuilt); error = ""; return true;
		}

		static bool ValidateSettings(string imageListName, int? width, int? height, string colorDepth, out string error)
		{
			if (!SyntaxFacts.IsValidIdentifier(imageListName ?? "")) { error = "The image list name must be valid."; return false; }
			if (width.HasValue != height.HasValue || width is < 1 or > 256 || height is < 1 or > 256) { error = "The image list size must be between 1 and 256."; return false; }
			if (!String.IsNullOrEmpty(colorDepth) && colorDepth is not ("Depth4Bit" or "Depth8Bit" or "Depth16Bit" or "Depth24Bit" or "Depth32Bit")) { error = "The image list color depth is unknown."; return false; }
			error = ""; return true;
		}

		// A new statement, which has no parent, gets a line of its own with the indentation of the others.
		static string Rebuild(CompilationUnitSyntax root, MethodDeclarationSyntax method, IEnumerable<StatementSyntax> statements)
		{
			var (indentation, newline) = LineOf(root, method.Body!.Statements.FirstOrDefault());
			return root.ReplaceNode(method, method.WithBody(method.Body.WithStatements(SyntaxFactory.List(statements.Select(statement => statement.Parent != null ? statement
				: statement.WithLeadingTrivia(SyntaxFactory.Whitespace(indentation)).WithTrailingTrivia(SyntaxFactory.EndOfLine(newline))))))).ToFullString();
		}

		static string Rebuild(VbSyntax.CompilationUnitSyntax root, VbSyntax.MethodBlockSyntax method, IEnumerable<VbSyntax.StatementSyntax> statements)
		{
			var (indentation, newline) = LineOf(root, method.Statements.FirstOrDefault());
			return root.ReplaceNode(method, method.WithStatements(Vb.SyntaxFactory.List(statements.Select(statement => statement.Parent != null ? statement
				: statement.WithLeadingTrivia(Vb.SyntaxFactory.Whitespace(indentation)).WithTrailingTrivia(Vb.SyntaxFactory.EndOfLine(newline)))))).ToFullString();
		}

		static (string Indentation, string Newline) LineOf(SyntaxNode root, SyntaxNode? statement)
		{
			var text = root.ToFullString();
			var start = statement?.SpanStart ?? 0;
			var line = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1;
			var indentation = text.Substring(line, start - line);
			return (String.IsNullOrWhiteSpace(indentation) ? indentation : "", text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
		}

		/// <summary>The name of the form's own <c>ComponentResourceManager</c> local (Visual Studio's <c>resources</c>), or null.</summary>
		static string? FindResourcesLocal(BlockSyntax body) => body.Statements.OfType<LocalDeclarationStatementSyntax>()
			.SelectMany(local => local.Declaration.Variables.Where(variable => local.Declaration.Type.ToString().EndsWith("ComponentResourceManager", StringComparison.Ordinal)
				|| variable.Initializer?.Value.ToString().Contains("ComponentResourceManager", StringComparison.Ordinal) == true))
			.Select(variable => variable.Identifier.ValueText).FirstOrDefault();

		static string? FindResourcesLocal(VbSyntax.MethodBlockSyntax method) => method.Statements.OfType<VbSyntax.LocalDeclarationStatementSyntax>()
			.SelectMany(local => local.Declarators.Where(declarator => declarator.ToString().Contains("ComponentResourceManager", StringComparison.Ordinal)))
			.SelectMany(declarator => declarator.Names).Select(name => name.Identifier.ValueText).FirstOrDefault();

		static string UniqueName(IEnumerable<string> existing, StringComparer comparer)
		{
			var set = existing.ToHashSet(comparer);
			for (var suffix = 0;; suffix++) {
				var candidate = suffix == 0 ? "resources" : "resources" + suffix;
				if (!set.Contains(candidate)) return candidate;
			}
		}

		static bool Validate(string imageListName, string resourceKey, out string error)
		{
			if (!SyntaxFacts.IsValidIdentifier(imageListName ?? "") || String.IsNullOrWhiteSpace(resourceKey)) {
				error = "The image list name and resource key must be valid.";
				return false;
			}
			error = "";
			return true;
		}
	}
}
