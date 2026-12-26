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

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>A value that a copied component has from a .resx file, such as its image or the images of an ImageList.</summary>
	/// <param name="Type">The type that the code casts the value to.</param>
	/// <param name="Entry">The value in the form's own .resx, or null when the code names a resource of the project.</param>
	/// <param name="Expression">That code.</param>
	/// <param name="Keys">The names of the images of an ImageList, by their numbers.</param>
	internal sealed record CopiedResource(string Property, string Type, ResxEntry? Entry, string? Expression = null, IReadOnlyDictionary<int, string>? Keys = null)
	{
		/// <summary>It can come from another program: nothing but names may get into the code.</summary>
		public bool IsValid => IsName(Property) && IsName(Type)
			&& (Entry == null ? Expression != null && IsName(Expression.StartsWith("global::", StringComparison.Ordinal) ? Expression[8..] : Expression)
				: Entry is { Type: not null, Value: not null, MimeType: ResxImageResourceEditor.ByteArrayMimeType or ResxImageResourceEditor.BinaryObjectMimeType })
			&& Keys?.Any(key => key.Key < 0 || key.Value == null) != true;

		static bool IsName(string? text) => text != null && Regex.IsMatch(text, @"\A[\p{L}_][\p{L}\p{N}_]*(\.[\p{L}_][\p{L}\p{N}_]*)*\z");
	}

	/// <summary>Takes the values that components have in .resx files along with a copy, each as an entry of its own. This changes texts only: the caller
	/// applies the code and the .resx together.</summary>
	internal static class CopiedResources
	{
		/// <summary>The values of a component, given all the .resx files of the form, of which a later one hides an earlier one.</summary>
		/// <param name="typeOf">The full name of the type of a property, or null.</param>
		public static IReadOnlyList<CopiedResource> Read(string source, bool visualBasic, string component, IReadOnlyList<byte[]> resources,
			Func<string, string?> typeOf, Func<string, bool> isProjectResource)
		{
			var result = new List<CopiedResource>();
			var statements = Statements(source, visualBasic);
			foreach (var statement in statements) {
				if (Sides(statement) is not { } sides || Property(sides.Left, component, visualBasic) is not { } property) continue;
				var type = CastType(sides.Right);
				if (KeyOf(sides.Right) is { } key) {
					if (EntryOf(key) is { MimeType.Length: > 0 } entry)
						Add(new CopiedResource(property, typeOf(property) ?? FullName(type ?? entry.Type.Split(',')[0]), entry,
							Keys: property == "ImageStream" ? ImageKeys(statements, component, visualBasic) : null));
				} else if (isProjectResource(WithoutCast(sides.Right).ToString()))
					Add(new CopiedResource(property, typeOf(property) ?? FullName(type ?? "System.Drawing.Image"), null, WithoutCast(sides.Right).ToString()));
			}
			// In a localizable form one call sets all of them.
			if (LocalizedKey(statements, component, visualBasic) is { } prefix)
				foreach (var name in resources.SelectMany(ResxImageResourceEditor.Names).Where(name => name.StartsWith(prefix + ".", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal))
					if (EntryOf(name) is { MimeType.Length: > 0 } entry && name[(prefix.Length + 1)..] is var property && result.All(item => item.Property != property))
						Add(new CopiedResource(property, typeOf(property) ?? FullName(entry.Type.Split(',')[0]), entry));
			return result;

			ResxEntry? EntryOf(string key) => CopiedResources.EntryOf(resources, key);

			void Add(CopiedResource resource)
			{
				if (resource.IsValid) result.Add(resource);
			}
		}

		/// <summary>Gives the new component <paramref name="component"/> the values. <paramref name="left"/> gets those that this form cannot take.</summary>
		public static string Write(string source, bool visualBasic, string component, IEnumerable<CopiedResource> values, ref byte[] resx,
			Func<string, bool> isProjectResource, ICollection<string> left)
		{
			foreach (var value in values.Where(item => item.IsValid)) {
				if (value.Entry == null) {
					if (isProjectResource(value.Expression!)) source = Assign(source, visualBasic, component, value.Property, value.Expression!);
					else left.Add(component + "." + value.Property);
					continue;
				}
				var localized = value.Property == "ImageStream" ? null : LocalizedKey(Statements(source, visualBasic), component, visualBasic);
				var key = (localized ?? component) + "." + value.Property;
				resx = ResxImageResourceEditor.SetEntry(resx, key, value.Entry);
				if (localized != null) continue;
				var expression = ExpressionLike(source, visualBasic, value.Type, key);
				if (expression == null) {
					source = WithResourceManager(source, visualBasic, out var manager);
					expression = visualBasic ? $"CType({manager}.GetObject({Literal(key, true)}), {value.Type})" : $"(({value.Type})({manager}.GetObject({Literal(key, false)})))";
				}
				source = Assign(source, visualBasic, component, value.Property, expression);
				if (value.Keys?.Count > 0) source = WithImageKeys(source, visualBasic, component, value.Keys);
			}
			return source;
		}

		/// <summary>A panel of a SplitContainer has no assignment of its own that shows how the file writes one, but its container has.</summary>
		static string Assign(string source, bool visualBasic, string component, string property, string expression)
		{
			var dot = component.IndexOf('.');
			return dot < 0 ? ResourceImageSourceBinding.SetAssignment(source, visualBasic, component, property, expression)
				: ResourceImageSourceBinding.SetAssignment(source, visualBasic, component[..dot], component[(dot + 1)..] + "." + property, expression);
		}

		/// <summary>The expression for a key as the file already writes it for a value of the same type, or null.</summary>
		static string? ExpressionLike(string source, bool visualBasic, string type, string key)
		{
			foreach (var statement in Statements(source, visualBasic))
				if (Sides(statement) is { } sides && CastType(sides.Right) is { } cast && FullName(cast) == type && KeyLiteral(sides.Right) is { } literal) {
					var text = sides.Right.ToString();
					var at = literal.SpanStart - sides.Right.SpanStart;
					return text[..at] + Literal(key, visualBasic) + text[(at + literal.Span.Length)..];
				}
			return null;
		}

		/// <summary>The code with a ComponentResourceManager in InitializeComponent: the one that is there, or a new one.</summary>
		public static string WithResourceManager(string source, bool visualBasic, out string name)
		{
			var statements = Statements(source, visualBasic);
			if (statements.Count == 0) throw new InvalidOperationException("The designer source has nothing in InitializeComponent.");
			var locals = statements.SelectMany(statement => statement switch {
				LocalDeclarationStatementSyntax local => local.Declaration.Variables.Select(variable => (variable.Identifier.ValueText, local.ToString())),
				VbSyntax.LocalDeclarationStatementSyntax local => local.Declarators.SelectMany(item => item.Names).Select(item => (item.Identifier.ValueText, local.ToString())),
				_ => []
			}).Select(local => (Name: local.Item1, Text: local.Item2)).ToList();
			if (locals.FirstOrDefault(local => local.Text.Contains("ComponentResourceManager", StringComparison.Ordinal)).Name is { } existing) {
				name = existing;
				return source;
			}
			var number = 0;
			string free;
			do free = "resources" + (number++ == 0 ? "" : number.ToString(System.Globalization.CultureInfo.InvariantCulture));
			while (locals.Any(local => local.Name.Equals(free, StringComparison.OrdinalIgnoreCase)));
			name = free;
			var first = statements[0];
			var form = first.Ancestors().Select(node => node switch {
				ClassDeclarationSyntax type => type.Identifier.ValueText,
				VbSyntax.ClassBlockSyntax type => type.ClassStatement.Identifier.ValueText,
				_ => null
			}).First(text => text != null);
			const string manager = "System.ComponentModel.ComponentResourceManager";
			var line = source.LastIndexOf('\n', Math.Max(0, first.SpanStart - 1)) + 1;
			var indentation = source[line..first.SpanStart];
			if (!string.IsNullOrWhiteSpace(indentation)) (line, indentation) = (first.SpanStart, "");
			// A comment that heads the first component stays with it.
			while (line > first.FullSpan.Start && source.LastIndexOf('\n', Math.Max(0, line - 2)) + 1 is var above && above < line && above >= first.FullSpan.Start) line = above;
			return source.Insert(line, indentation + (visualBasic ? $"Dim {name} As {manager} = New {manager}(GetType({form}))"
				: $"{manager} {name} = new {manager}(typeof({form}));") + NewLine(source));
		}

		static IReadOnlyDictionary<int, string> ImageKeys(IEnumerable<SyntaxNode> statements, string component, bool visualBasic)
		{
			var result = new SortedDictionary<int, string>();
			foreach (var statement in statements)
				if (Call(statement) is { } call && Same(call.Target, component + ".Images.SetKeyName", visualBasic) && call.Arguments is [var index, var key]
					&& Constant(index) is int number && Constant(key) is string text)
					result[number] = text;
			return result;
		}

		static string WithImageKeys(string source, bool visualBasic, string component, IReadOnlyDictionary<int, string> keys)
		{
			var stream = Statements(source, visualBasic).Last(statement => Sides(statement) is { } sides && Same(sides.Left, component + ".ImageStream", visualBasic));
			var line = source.LastIndexOf('\n', Math.Max(0, stream.SpanStart - 1)) + 1;
			var indentation = source[line..stream.SpanStart];
			if (!string.IsNullOrWhiteSpace(indentation)) indentation = "";
			var target = Sides(stream)!.Value.Left.ToString();
			target = target[..^"ImageStream".Length] + "Images.SetKeyName(";
			return source.Insert(stream.Span.End, string.Concat(keys.OrderBy(key => key.Key).Select(key => NewLine(source) + indentation + target
				+ key.Key.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", " + Literal(key.Value, visualBasic) + ")" + (visualBasic ? "" : ";"))));
		}

		/// <summary>The texts, numbers and so on that a component of a localizable form has in the .resx files.</summary>
		public static IEnumerable<(string Property, ResxEntry Entry)> LocalizedValues(string source, bool visualBasic, string component, IReadOnlyList<byte[]> resources)
			=> LocalizedKey(Statements(source, visualBasic), component, visualBasic) is not { } prefix ? []
				: resources.SelectMany(ResxImageResourceEditor.Names).Where(name => name.StartsWith(prefix + ".", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)
					.Select(name => (name[(prefix.Length + 1)..], EntryOf(resources, name)!)).Where(item => item.Item2 != null);

		/// <summary>The entry that counts: a later file hides an earlier one.</summary>
		public static ResxEntry? EntryOf(IReadOnlyList<byte[]> resources, string key)
			=> resources.Reverse().Select(resx => ResxImageResourceEditor.EntryOf(resx, key)).FirstOrDefault(entry => entry != null);

		/// <summary>What the entries of a component begin with, when the form is localizable.</summary>
		static string? LocalizedKey(IEnumerable<SyntaxNode> statements, string component, bool visualBasic)
			=> statements.Select(Call).Where(call => call is { Arguments.Count: 2 } && call.Value.Target.ToString().EndsWith(".ApplyResources", Comparison(visualBasic))
				&& Same(call.Value.Arguments[0], component, visualBasic)).Select(call => Constant(call!.Value.Arguments[1]) as string).FirstOrDefault(key => key != null);

		static List<SyntaxNode> Statements(string source, bool visualBasic)
			=> (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(source) : CSharpSyntaxTree.ParseText(source)).GetRoot().DescendantNodes().Select(node => node switch {
				MethodDeclarationSyntax { Identifier.ValueText: "InitializeComponent", Body: { } body } => body.Statements.Cast<SyntaxNode>().ToList(),
				VbSyntax.MethodBlockSyntax { BlockStatement: VbSyntax.MethodStatementSyntax method } block when method.Identifier.ValueText.Equals("InitializeComponent", StringComparison.OrdinalIgnoreCase)
					=> block.Statements.Cast<SyntaxNode>().ToList(),
				_ => null
			}).FirstOrDefault(found => found != null) ?? [];

		static (SyntaxNode Left, SyntaxNode Right)? Sides(SyntaxNode statement) => statement switch {
			ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax csharp } => (csharp.Left, csharp.Right),
			VbSyntax.AssignmentStatementSyntax basic => (basic.Left, basic.Right),
			_ => null
		};

		static (SyntaxNode Target, List<SyntaxNode> Arguments)? Call(SyntaxNode statement) => statement switch {
			ExpressionStatementSyntax { Expression: InvocationExpressionSyntax csharp } => (csharp.Expression, csharp.ArgumentList.Arguments.Select(item => (SyntaxNode)item.Expression).ToList()),
			VbSyntax.ExpressionStatementSyntax { Expression: VbSyntax.InvocationExpressionSyntax { Expression: { } target } basic }
				=> (target, basic.ArgumentList?.Arguments.OfType<VbSyntax.SimpleArgumentSyntax>().Select(item => (SyntaxNode)item.Expression).ToList() ?? []),
			_ => null
		};

		/// <summary>The property of the component that <paramref name="left"/> names; null when it names something else.</summary>
		static string? Property(SyntaxNode left, string component, bool visualBasic)
		{
			var name = WithoutSelf(left.ToString());
			var dot = name.LastIndexOf('.');
			return dot > 0 && name[..dot].Equals(component, Comparison(visualBasic)) ? name[(dot + 1)..] : null;
		}

		static SyntaxNode WithoutCast(SyntaxNode expression) => expression switch {
			ParenthesizedExpressionSyntax inner => WithoutCast(inner.Expression),
			CastExpressionSyntax cast => WithoutCast(cast.Expression),
			VbSyntax.ParenthesizedExpressionSyntax inner => WithoutCast(inner.Expression),
			VbSyntax.CastExpressionSyntax cast => WithoutCast(cast.Expression),
			_ => expression
		};

		static string? CastType(SyntaxNode expression) => expression switch {
			ParenthesizedExpressionSyntax inner => CastType(inner.Expression),
			CastExpressionSyntax cast => cast.Type.ToString(),
			VbSyntax.ParenthesizedExpressionSyntax inner => CastType(inner.Expression),
			VbSyntax.CastExpressionSyntax cast => cast.Type.ToString(),
			_ => null
		};

		/// <summary>The key in <c>resources.GetObject("key")</c>, with or without a cast.</summary>
		static SyntaxNode? KeyLiteral(SyntaxNode expression) => WithoutCast(expression) switch {
			InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetObject" }, ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax key }] } => key,
			VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetObject" },
				ArgumentList.Arguments: [VbSyntax.SimpleArgumentSyntax { Expression: VbSyntax.LiteralExpressionSyntax key }] } => key,
			_ => null
		};

		static string? KeyOf(SyntaxNode expression) => KeyLiteral(expression) is { } key ? Constant(key) as string : null;

		static object? Constant(SyntaxNode node) => node switch {
			LiteralExpressionSyntax csharp => csharp.Token.Value,
			VbSyntax.LiteralExpressionSyntax basic => basic.Token.Value,
			_ => null
		};

		/// <summary>The code can leave out a namespace that it imports.</summary>
		static string FullName(string type) => (type.StartsWith("global::", StringComparison.Ordinal) ? type[8..] : type) switch {
			"Image" or "Bitmap" or "Icon" => "System.Drawing." + type,
			"ImageListStreamer" or "AxHost.State" => "System.Windows.Forms." + type,
			var name => name
		};

		static string Literal(string text, bool visualBasic) => visualBasic ? Vb.SymbolDisplay.FormatPrimitive(text, true, false)! : SymbolDisplay.FormatLiteral(text, true);
		static string NewLine(string source) => source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		static StringComparison Comparison(bool visualBasic) => visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		static bool Same(SyntaxNode node, string target, bool visualBasic) => WithoutSelf(node.ToString()).Equals(target, Comparison(visualBasic));
		static string WithoutSelf(string text) => text.StartsWith("this.", StringComparison.Ordinal) ? text[5..] : text.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? text[3..] : text;
	}
}
