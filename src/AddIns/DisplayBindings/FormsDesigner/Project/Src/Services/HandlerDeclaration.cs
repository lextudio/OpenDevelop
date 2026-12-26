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
	/// <summary>Finds the method of an event handler in the source of a form, by its declaration: a call, a comment or a longer name does not count.</summary>
	internal static class HandlerDeclaration
	{
		/// <summary>The name of the class that InitializeComponent is in, or null.</summary>
		public static string FormClass(string designerSource, bool visualBasic)
			=> Methods(designerSource, visualBasic).FirstOrDefault(method => NameComparer(visualBasic).Equals(method.Name.ValueText, "InitializeComponent")).Class;

		/// <summary>Where the user goes on to write in the method of the class: its first statement, or the empty line in it. Line and column begin
		/// with 1; both are 0 when the method is not there. Of several, the one with the two parameters of an event is taken.</summary>
		public static (int Line, int Column) FindPlace(string source, string className, string handlerName, bool visualBasic)
		{
			var names = NameComparer(visualBasic);
			var method = Methods(source, visualBasic).Where(item => names.Equals(item.Class, className) && names.Equals(item.Name.ValueText, handlerName))
				.OrderBy(item => item.Parameters == 2 ? 0 : 1).FirstOrDefault();
			if (method.Class == null) return (0, 0);
			var text = method.Name.SyntaxTree.GetText();
			var (first, end) = Body(method.Name.Parent);
			var place = first?.SpanStart ?? method.Name.SpanStart;
			if (first == null && end is { } closing) {
				// The line above the end, when nothing is on it.
				var line = text.Lines.GetLineFromPosition(closing.SpanStart).LineNumber - 1;
				if (line > text.Lines.GetLineFromPosition(method.Name.SpanStart).LineNumber && String.IsNullOrWhiteSpace(text.Lines[line].ToString()))
					place = text.Lines[line].End;
			}
			var position = text.Lines.GetLinePosition(place);
			return (position.Line + 1, position.Character + 1);
		}

		/// <summary>The first statement of a method, and the brace or the "End Sub" after the last one.</summary>
		static (SyntaxNode First, SyntaxToken? End) Body(SyntaxNode method) => method switch {
			MethodDeclarationSyntax { Body: { } body } => (body.Statements.FirstOrDefault(), body.CloseBraceToken),
			VbSyntax.MethodStatementSyntax { Parent: VbSyntax.MethodBlockSyntax block } => (block.Statements.FirstOrDefault(), block.EndBlockStatement.GetFirstToken()),
			_ => (null, null)
		};

		static StringComparer NameComparer(bool visualBasic) => visualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

		static (string Class, SyntaxToken Name, int Parameters)[] Methods(string source, bool visualBasic)
		{
			if (visualBasic)
				return Vb.VisualBasicSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<VbSyntax.MethodStatementSyntax>()
					.Where(method => method.Parent?.Parent is VbSyntax.ClassBlockSyntax)
					.Select(method => (((VbSyntax.ClassBlockSyntax)method.Parent.Parent).ClassStatement.Identifier.ValueText, method.Identifier, method.ParameterList?.Parameters.Count ?? 0)).ToArray();
			return CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
				.Where(method => method.Parent is ClassDeclarationSyntax)
				.Select(method => (((ClassDeclarationSyntax)method.Parent).Identifier.ValueText, method.Identifier, method.ParameterList.Parameters.Count)).ToArray();
		}
	}
}
