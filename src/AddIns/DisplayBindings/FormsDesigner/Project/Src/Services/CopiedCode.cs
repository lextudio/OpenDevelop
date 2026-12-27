#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>The names that components get when they are added.</summary>
	static class NewComponentName
	{
		/// <summary>What stands before the number in the name of a new component: "button", or "Button" in Visual Basic, as in Visual Studio.</summary>
		internal static string Prefix(string type, bool visualBasic)
		{
			var shortType = type[(type.LastIndexOf('.') + 1)..];
			return (visualBasic ? char.ToUpperInvariant(shortType[0]) : char.ToLowerInvariant(shortType[0])) + shortType[1..];
		}

		/// <summary>The name of a menu or tool bar item after its text, as in Visual Studio: "&amp;Save As..." is saveAsToolStripMenuItem. A
		/// number follows only when the name is in use. Without a letter in the text, as for the separator "-", it is null.</summary>
		internal static string? FromText(string text, string type, bool visualBasic, ISet<string> used)
		{
			var stem = "";
			var startsWord = false;
			foreach (var character in text) {
				if (char.IsWhiteSpace(character)) startsWord = true;
				else {
					// No name starts with a digit.
					if (char.IsLetter(character) || char.IsDigit(character) && stem.Length > 0)
						stem += stem.Length == 0 && !visualBasic ? char.ToLowerInvariant(character)
							: stem.Length == 0 || startsWord ? char.ToUpperInvariant(character) : character;
					startsWord = false;
				}
			}
			if (stem.Length == 0) return null;
			var baseName = stem + type[(type.LastIndexOf('.') + 1)..];
			var name = baseName;
			for (var index = 1; used.Contains(name); index++)
				name = baseName + index;
			return name;
		}
	}

	/// <summary>An expression of the designer file in no particular language: what designers write, and nothing else.</summary>
	/// <param name="Kind">null, string, char, bool, number, new, array, member, call, cast, or, neg, typeof, or component.</param>
	/// <param name="Text">The value, the member, or the name of the component, which is empty for the form.</param>
	/// <param name="Type">The full name of the type that is created, cast to or asked for a member.</param>
	internal sealed record CopiedValue(string Kind, string? Text = null, string? Type = null, IReadOnlyList<CopiedValue>? Items = null)
	{
		/// <summary>It can come from another program: names, constants and the calls that designers write are all that gets into the code.</summary>
		public bool IsValid => Kind switch {
			"null" => true,
			"string" => Text != null,
			"char" => Text?.Length == 1,
			"bool" => Text is "true" or "false",
			"number" => Type is "int" or "uint" or "long" or "ulong" or "float" or "double" or "decimal" && Text != null && Regex.IsMatch(Text, @"\A[0-9]+(\.[0-9]+)?(E[+-]?[0-9]+)?\z"),
			"new" or "array" => CopiedCode.IsName(Type) && Items != null,
			"member" => CopiedCode.IsName(Type) && CopiedCode.IsName(Text),
			"call" => Items != null && (Type == "System.Drawing.Color" && Text is "FromArgb" or "FromName" or "FromKnownColor" || Type is "System.TimeSpan" or "System.DateTime" && Text == "Parse"),
			"cast" => CopiedCode.IsName(Type) && Items?.Count == 1,
			"or" => Items?.Count == 2,
			"neg" => Items?.Count == 1,
			"typeof" => CopiedCode.IsName(Type),
			"component" => Text is "" || CopiedCode.IsName(Text),
			_ => false
		} && Items?.Any(item => item?.IsValid != true) != true;
	}

	/// <summary>An object that is made only for the component: a column, or a local variable such as a tree node or a cell style.</summary>
	/// <param name="IsComponent">It has a field of the form.</param>
	internal sealed record CopiedPart(string Name, bool IsComponent, CopiedValue Value);

	/// <param name="Owner">The part that the statement is about, or empty for the component.</param>
	/// <param name="Member">What it sets, or the collection that it adds to with <paramref name="Method"/>.</param>
	internal sealed record CopiedStatement(string Owner, string Member, string? Method, IReadOnlyList<CopiedValue> Values);

	/// <summary>What InitializeComponent does with a component beyond the values that the Properties pad edits as text: the items of its
	/// collections, the components that it refers to, and values of other types.</summary>
	/// <param name="Unknown">The members whose code is something else.</param>
	internal sealed record CopiedCode(IReadOnlyList<CopiedPart> Parts, IReadOnlyList<CopiedStatement> Statements, IReadOnlyList<string> Unknown)
	{
		/// <summary>The value that a copied component cannot have, because the form that takes it has no such component.</summary>
		sealed class MissingComponentException : Exception;

		public bool IsValid => Parts?.All(part => part is { Value.IsValid: true } && IsName(part.Name) && !part.Name.Contains('.') && part.Value.Kind == "new") == true
			&& Statements?.All(item => item != null && (item.Owner == "" || Parts.Any(part => part.Name == item.Owner)) && IsName(item.Member) && item.Method is null or "Add" or "AddRange"
				&& (item.Method != null || item.Values?.Count == 1) && item.Values?.All(value => value?.IsValid == true) == true) == true
			&& Unknown?.All(name => name != null) == true;

		public static bool IsName(string? text) => text != null && Regex.IsMatch(text, @"\A[\p{L}_][\p{L}\p{N}_]*(\.[\p{L}_][\p{L}\p{N}_]*)*\z");

		/// <param name="components">All components of the form; those that <paramref name="isPart"/> names exist only inside another one.</param>
		/// <param name="has">Whether the copy has this property of the component already.</param>
		/// <param name="isCopied">Whether a component is copied too, with its place in its container.</param>
		/// <param name="textOf">The text that the form's .resx files have for a key.</param>
		public static CopiedCode Read(string source, bool visualBasic, string component, string form, IReadOnlyCollection<string> components, Func<string, bool> isPart,
			Func<string, bool> has, Func<string, bool> isCopied, Func<string, string?> textOf, Func<string, IEnumerable<(string Property, ResxEntry Entry)>> localized)
		{
			var names = visualBasic ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
			var known = components.Where(name => name.Length > 0 && !names.Equals(name, form)).ToHashSet(names);
			var statements = InitializeComponent(source, visualBasic);
			var locals = statements.SelectMany(Locals).ToList();
			var reader = new Reader(known, locals.Select(local => local.Name).ToHashSet(names), form, names, textOf);
			var parts = new Dictionary<string, CopiedPart>(names);
			var result = new SortedDictionary<int, CopiedStatement>();
			var unknown = new List<string>();
			var open = new Queue<string>([component]);
			while (open.TryDequeue(out var owner)) {
				var isTheComponent = owner == component;
				for (var index = 0; index < statements.Count; index++) {
					if (Edit(statements[index]) is not { } edit || !edit.Target.StartsWith(owner + ".", names == StringComparer.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) continue;
					// "split.Panel1" is a component of its own.
					if (known.Any(other => other.Length > owner.Length && (names.Equals(edit.Target, other) || edit.Target.StartsWith(other + ".", StringComparison.OrdinalIgnoreCase)))) continue;
					var member = edit.Target[(owner.Length + 1)..];
					if (isTheComponent && edit.Method == null && (has(member) || member is "Name" or "Location" or "Size") || member == "DataBindings") continue;
					var values = edit.Values.Select(reader.Read).ToList();
					if (values.Any(value => value == null)) {
						unknown.Add(member);
						continue;
					}
					var references = values.SelectMany(value => Components(value!)).ToList();
					// Children come with their place in the container.
					if (edit.Method != null && references.Count > 0 && references.All(isCopied)) continue;
					result[index] = new CopiedStatement(isTheComponent ? "" : parts[owner].Name, member, edit.Method, values!);
					references.ForEach(Take);
				}
			}
			// In a localizable form a column has its text and its width in the .resx.
			var fromResources = parts.Values.Where(part => part.IsComponent).SelectMany(part => localized(part.Name), (part, value) => (part.Name, value.Property, Value: Localized(value.Entry))).ToList();
			unknown.AddRange(fromResources.Where(item => item.Value == null).Select(item => item.Property));
			return new CopiedCode(parts.Values.ToList(), [.. result.Values, .. fromResources.Where(item => item.Value != null).Select(item => new CopiedStatement(item.Name, item.Property, null, [item.Value!]))],
				unknown.Distinct().ToList());

			void Take(string name)
			{
				if (parts.ContainsKey(name) || names.Equals(name, component)) return;
				var local = locals.FirstOrDefault(item => names.Equals(item.Name, name));
				var isLocal = local.Name != null;
				if (!isLocal && !(isPart(name) && !isCopied(name))) return;
				var made = isLocal ? local.Value : statements.Select(Edit).FirstOrDefault(edit => edit is { Method: null } && names.Equals(edit.Value.Target, name))?.Values[0];
				if (made == null || reader.Read(made) is not { Kind: "new" } value) return;
				parts[name] = new CopiedPart(isLocal ? local.Name! : name, !isLocal, value);
				open.Enqueue(name);
				foreach (var other in Components(value)) Take(other);
			}
		}

		static CopiedValue? Localized(ResxEntry entry)
		{
			var value = entry.Type.Split(',')[0] switch {
				"" or "System.String" => new CopiedValue("string", entry.Value),
				"System.Boolean" => new CopiedValue("bool", entry.Value.Trim().ToLowerInvariant()),
				"System.Int32" when entry.Value.Trim() is var number => number.StartsWith('-') ? new CopiedValue("neg", Items: [new("number", number[1..], "int")]) : new CopiedValue("number", number, "int"),
				_ => null
			};
			return value?.IsValid == true ? value : null;
		}

		static IEnumerable<string> Components(CopiedValue value)
			=> (value.Kind == "component" ? [value.Text!] : Enumerable.Empty<string>()).Concat((value.Items ?? []).SelectMany(Components));

		/// <summary>Gives the new component <paramref name="component"/> the same.</summary>
		/// <param name="find">The name that a component of the copy has on this form, or null.</param>
		/// <param name="used">The names that this form has; the new ones are added.</param>
		/// <param name="left">Gets what this form cannot take.</param>
		public string Write(string source, bool visualBasic, string component, Func<string, string?> find, ISet<string> used, ICollection<string> left)
		{
			foreach (var member in Unknown) left.Add(component + "." + member);
			if (Statements.Count == 0) return source;
			var statements = InitializeComponent(source, visualBasic);
			var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var container = component.Split('.')[0];
			var own = statements.Where(statement => Edit(statement) is { } edit && edit.Target.StartsWith(container + ".", comparison)).ToList();
			var created = statements.Where(statement => Edit(statement) is { Method: null } edit && edit.Values[0] is ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax or VbSyntax.ObjectCreationExpressionSyntax
				&& !edit.Target.Contains('.')).ToList();
			var creation = created.FirstOrDefault(statement => Edit(statement)!.Value.Target.Equals(container, comparison));
			if (creation == null) return source;
			// What a statement names has been created before it.
			var anchor = own.Concat(created).MaxBy(statement => statement.SpanStart)!;
			var self = creation.ToString() is var text && text.StartsWith("this.", StringComparison.Ordinal) ? "this." : text.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? "Me." : "";

			used.UnionWith(statements.SelectMany(Locals).Select(local => local.Name));
			var names = new Dictionary<string, string>(StringComparer.Ordinal);
			var order = Ordered();
			foreach (var part in order) {
				var stem = part.Name.TrimEnd("0123456789".ToCharArray());
				if (stem.Length == 0) stem = "item";
				// Not a name that the user gave.
				else if (part.IsComponent && NewComponentName.Prefix(part.Value.Type!, visualBasic) is var prefix && stem.Equals(prefix, StringComparison.OrdinalIgnoreCase)) stem = prefix;
				var number = 1;
				while (!used.Add(stem + number)) number++;
				names[part.Name] = stem + number;
			}
			var writer = new Writer(visualBasic, name => name.Length == 0 ? visualBasic ? "Me" : "this"
				: names.TryGetValue(name, out var part) ? (Parts.First(item => item.Name == name).IsComponent ? self : "") + part
				: find(name) is { } found ? self + found : throw new MissingComponentException());

			var (creations, fields, lines) = (new List<string>(), new List<string>(), new List<string>());
			var end = visualBasic ? "" : ";";
			foreach (var part in order) {
				var type = writer.TypeName(part.Value.Type!);
				string value;
				try {
					value = writer.Write(part.Value);
				} catch (MissingComponentException) {
					left.Add(component + "." + part.Name);
					names.Remove(part.Name);
					continue;
				}
				if (part.IsComponent) {
					creations.Add(self + names[part.Name] + " = " + value + end);
					fields.Add(visualBasic ? $"Friend WithEvents {names[part.Name]} As {type}" : $"private {type} {names[part.Name]};");
				} else
					lines.Add(visualBasic ? $"Dim {names[part.Name]} As {type} = {value}" : $"{type} {names[part.Name]} = {value};");
			}
			foreach (var statement in Statements) {
				if (statement.Owner.Length > 0 && !names.ContainsKey(statement.Owner)) continue;
				var target = (statement.Owner.Length == 0 ? self + component : (Parts.First(part => part.Name == statement.Owner).IsComponent ? self : "") + names[statement.Owner]) + "." + statement.Member;
				// The design host has written it already.
				if (statement.Owner.Length == 0 && statement.Method == null && own.Any(line => Edit(line) is { Method: null } edit && edit.Target.Equals(component + "." + statement.Member, comparison))) continue;
				try {
					// The Name of a column is that of its field.
					var isName = statement is { Method: null, Member: "Name" } && Parts.Any(part => part.Name == statement.Owner && part.IsComponent);
					var values = isName ? writer.Write(new CopiedValue("string", names[statement.Owner])) : string.Join(", ", statement.Values.Select(writer.Write));
					lines.Add(target + (statement.Method == null ? " = " + values : "." + statement.Method + "(" + values + ")") + end);
				} catch (MissingComponentException) {
					left.Add(component + "." + statement.Member);
				}
			}

			var inserts = new List<(int At, string Text)> { (anchor.Span.End, Below(anchor, lines)) };
			if (creations.Count > 0) {
				inserts.Add((creation.Span.End, Below(creation, creations)));
				var type = creation.Ancestors().First(node => node is ClassDeclarationSyntax or VbSyntax.ClassBlockSyntax);
				var declarations = type.ChildNodes().Where(node => node is FieldDeclarationSyntax or VbSyntax.FieldDeclarationSyntax).ToList();
				var field = declarations.LastOrDefault(node => node.DescendantTokens().Any(token => token.ValueText.Equals(container, comparison))) ?? declarations.Last();
				inserts.Add((field.Span.End, Below(field, fields)));
			}
			// Of two texts for one place, the creations come first.
			foreach (var (at, added) in inserts.Select((insert, index) => (insert, index)).OrderByDescending(item => item.insert.At).ThenBy(item => item.index).Select(item => item.insert))
				source = source.Insert(at, added);
			return source;

			// A tree node stands after those that it is made of.
			List<CopiedPart> Ordered()
			{
				var done = new HashSet<string>(StringComparer.Ordinal);
				var parts = new List<CopiedPart>();
				foreach (var part in Parts) Visit(part);
				return parts;

				void Visit(CopiedPart part)
				{
					if (!done.Add(part.Name)) return;
					foreach (var name in Components(part.Value))
						if (Parts.FirstOrDefault(other => other.Name == name) is { } inner) Visit(inner);
					parts.Add(part);
				}
			}

			string Below(SyntaxNode node, List<string> added)
			{
				var line = node.SpanStart == 0 ? 0 : source.LastIndexOf('\n', node.SpanStart - 1) + 1;
				var indentation = source[line..node.SpanStart];
				if (!string.IsNullOrWhiteSpace(indentation)) indentation = "";
				var newLine = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
				return string.Concat(added.Select(item => newLine + indentation + item));
			}
		}

		static List<SyntaxNode> InitializeComponent(string source, bool visualBasic)
			=> (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(source) : CSharpSyntaxTree.ParseText(source)).GetRoot().DescendantNodes().Select(node => node switch {
				MethodDeclarationSyntax { Identifier.ValueText: "InitializeComponent", Body: { } body } => body.Statements.Cast<SyntaxNode>().ToList(),
				VbSyntax.MethodBlockSyntax { BlockStatement: VbSyntax.MethodStatementSyntax method } block when method.Identifier.ValueText.Equals("InitializeComponent", StringComparison.OrdinalIgnoreCase)
					=> block.Statements.Cast<SyntaxNode>().ToList(),
				_ => null
			}).FirstOrDefault(found => found != null) ?? [];

		static IEnumerable<(string Name, SyntaxNode? Value)> Locals(SyntaxNode statement) => statement switch {
			LocalDeclarationStatementSyntax local => local.Declaration.Variables.Select(variable => (variable.Identifier.ValueText, (SyntaxNode?)variable.Initializer?.Value)),
			VbSyntax.LocalDeclarationStatementSyntax local => local.Declarators.SelectMany(item => item.Names, (item, name) => (name.Identifier.ValueText,
				(SyntaxNode?)item.Initializer?.Value ?? (item.AsClause as VbSyntax.AsNewClauseSyntax)?.NewExpression)),
			_ => []
		};

		/// <summary>An assignment, or a call that adds to a collection, with what it names without "this".</summary>
		static (string Target, string? Method, List<SyntaxNode> Values)? Edit(SyntaxNode statement)
		{
			switch (statement) {
				case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression } set } when PathOf(set.Left) is { } target:
					return (target, null, [set.Right]);
				case VbSyntax.AssignmentStatementSyntax { RawKind: (int)Vb.SyntaxKind.SimpleAssignmentStatement } set when PathOf(set.Left) is { } target:
					return (target, null, [set.Right]);
				case ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" or "AddRange" } called } call } when PathOf(called.Expression) is { } target:
					return (target, called.Name.Identifier.ValueText, call.ArgumentList.Arguments.Select(argument => (SyntaxNode)argument.Expression).ToList());
				case VbSyntax.ExpressionStatementSyntax { Expression: VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Expression: { } collection } called } call }
					when called.Name.Identifier.ValueText is var method && (method.Equals("Add", StringComparison.OrdinalIgnoreCase) || method.Equals("AddRange", StringComparison.OrdinalIgnoreCase)) && PathOf(collection) is { } target:
					return (target, method.Length == 3 ? "Add" : "AddRange", call.ArgumentList?.Arguments.OfType<VbSyntax.SimpleArgumentSyntax>().Select(argument => (SyntaxNode)argument.Expression).ToList() ?? []);
				default:
					return null;
			}
		}

		/// <summary>"button1.Text" for "this.button1.Text"; null for anything but names, and empty for the form.</summary>
		static string? PathOf(SyntaxNode node) => node switch {
			ThisExpressionSyntax or VbSyntax.MeExpressionSyntax => "",
			IdentifierNameSyntax name => name.Identifier.ValueText,
			VbSyntax.IdentifierNameSyntax name => name.Identifier.ValueText,
			AliasQualifiedNameSyntax { Alias.Identifier.ValueText: "global", Name: IdentifierNameSyntax name } => name.Identifier.ValueText,
			MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } access when PathOf(access.Expression) is { } owner => Join(owner, name.Identifier.ValueText),
			VbSyntax.MemberAccessExpressionSyntax { Expression: VbSyntax.GlobalNameSyntax, Name: VbSyntax.IdentifierNameSyntax name } => name.Identifier.ValueText,
			VbSyntax.MemberAccessExpressionSyntax { Expression: { } inner, Name: VbSyntax.IdentifierNameSyntax name } when PathOf(inner) is { } owner => Join(owner, name.Identifier.ValueText),
			VbSyntax.QualifiedNameSyntax name => name.ToString().Replace("Global.", "", StringComparison.OrdinalIgnoreCase),
			_ => null
		};

		static string Join(string owner, string name) => owner.Length == 0 ? name : owner + "." + name;

		/// <summary>The full name of a type that the code may name without its namespace; the Toolbox controls and what belongs to them are looked up.</summary>
		static string FullName(string written)
		{
			var name = written.Replace("global::", "", StringComparison.Ordinal).Replace("Global.", "", StringComparison.OrdinalIgnoreCase).Trim();
			if (keywords.FirstOrDefault(word => word.CSharp == name || word.Basic.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Type: { } type }) return type;
			if (name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)) return name;
			var dot = name.IndexOf('.');
			foreach (var (space, assembly) in new[] { ("System.Windows.Forms.", "System.Windows.Forms"), ("System.Drawing.", "System.Drawing.Primitives"), ("System.Drawing.", "System.Drawing.Common"), ("System.", "System.Private.CoreLib") })
				if (System.Type.GetType(space + (dot < 0 ? name : name[..dot]) + ", " + assembly, false, true)?.FullName is { } found)
					return found + (dot < 0 ? "" : name[dot..]);
			return name;
		}

		static readonly (string CSharp, string Basic, string Type)[] keywords = [
			("object", "Object", "System.Object"), ("string", "String", "System.String"), ("bool", "Boolean", "System.Boolean"), ("char", "Char", "System.Char"),
			("byte", "Byte", "System.Byte"), ("sbyte", "SByte", "System.SByte"), ("short", "Short", "System.Int16"), ("ushort", "UShort", "System.UInt16"),
			("int", "Integer", "System.Int32"), ("uint", "UInteger", "System.UInt32"), ("long", "Long", "System.Int64"), ("ulong", "ULong", "System.UInt64"),
			("float", "Single", "System.Single"), ("double", "Double", "System.Double"), ("decimal", "Decimal", "System.Decimal")];

		sealed class Reader(HashSet<string> components, HashSet<string> locals, string form, StringComparer names, Func<string, string?> textOf)
		{
			/// <summary>Null for code that designers do not write.</summary>
			public CopiedValue? Read(SyntaxNode node)
			{
				switch (node) {
					case ParenthesizedExpressionSyntax inner: return Read(inner.Expression);
					case VbSyntax.ParenthesizedExpressionSyntax inner: return Read(inner.Expression);
					case LiteralExpressionSyntax literal: return Constant(literal.Token.Value);
					case VbSyntax.LiteralExpressionSyntax literal: return Constant(literal.Token.Value);
					case ObjectCreationExpressionSyntax { Initializer: null } made: return With("new", null, made.Type, made.ArgumentList?.Arguments.Select(item => item.Expression) ?? []);
					case VbSyntax.ObjectCreationExpressionSyntax { Initializer: null } made: return With("new", null, made.Type, Arguments(made.ArgumentList));
					case ArrayCreationExpressionSyntax { Type.RankSpecifiers.Count: 1 } array when array.Initializer != null || Size(array.Type.RankSpecifiers[0].Sizes.FirstOrDefault()) == 0:
						return With("array", null, array.Type.ElementType, array.Initializer?.Expressions ?? []);
					case VbSyntax.ArrayCreationExpressionSyntax { Initializer: { } initializer } array when array.ArrayBounds == null || initializer.Initializers.Count > 0 || array.ArrayBounds.Arguments.Count == 0 || array.ArrayBounds.ToString().Replace(" ", "") == "(-1)":
						return With("array", null, array.Type, initializer.Initializers);
					case CastExpressionSyntax cast: return With("cast", null, cast.Type, [cast.Expression]);
					case VbSyntax.CastExpressionSyntax cast: return With("cast", null, cast.Type, [cast.Expression]);
					case VbSyntax.PredefinedCastExpressionSyntax cast when conversions.TryGetValue(cast.Keyword.ValueText, out var type):
						return Read(cast.Expression) is { } converted ? new CopiedValue("cast", Type: type, Items: [converted]) : null;
					case TypeOfExpressionSyntax type: return With("typeof", null, type.Type, []);
					case VbSyntax.GetTypeExpressionSyntax type: return With("typeof", null, type.Type, []);
					case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression } minus: return Negative(minus.Operand);
					case VbSyntax.UnaryExpressionSyntax { RawKind: (int)Vb.SyntaxKind.UnaryMinusExpression } minus: return Negative(minus.Operand);
					case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.BitwiseOrExpression } or: return Or(or.Left, or.Right);
					case VbSyntax.BinaryExpressionSyntax { RawKind: (int)Vb.SyntaxKind.OrExpression } or: return Or(or.Left, or.Right);
					case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } joined: return Joined(joined.Left, joined.Right);
					case VbSyntax.BinaryExpressionSyntax { RawKind: (int)Vb.SyntaxKind.ConcatenateExpression or (int)Vb.SyntaxKind.AddExpression } joined: return Joined(joined.Left, joined.Right);
					case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax called } call:
						return Called(called.Expression, called.Name.Identifier.ValueText, call.ArgumentList.Arguments.Select(item => item.Expression).ToList<SyntaxNode>());
					case VbSyntax.InvocationExpressionSyntax call when PathOf(call.Expression) is { } path && path.Split('.')[^1].ToUpperInvariant() is "CHRW" or "CHR":
						return Arguments(call.ArgumentList).ToList() is [VbSyntax.LiteralExpressionSyntax { Token.Value: int code and >= 0 and < 0x10000 }] ? new CopiedValue("string", ((char)code).ToString()) : null;
					case VbSyntax.InvocationExpressionSyntax { Expression: VbSyntax.MemberAccessExpressionSyntax { Expression: { } owner } called } call:
						return Called(owner, called.Name.Identifier.ValueText, Arguments(call.ArgumentList).ToList());
				}
				if (PathOf(node) is not { } name) return null;
				if (name.Length == 0 || names.Equals(name, form)) return new CopiedValue("component", "");
				if (components.TryGetValue(name, out var known) || locals.TryGetValue(name, out known)) return new CopiedValue("component", known);
				if (node.Language == LanguageNames.VisualBasic && Characters(name.Split('.')[^1]) is { } characters) return new CopiedValue("string", characters);
				var dot = name.LastIndexOf('.');
				if (dot < 0 || node.DescendantNodesAndSelf().Any(part => part is ThisExpressionSyntax or VbSyntax.MeExpressionSyntax) || components.Contains(name[..name.IndexOf('.')]) || locals.Contains(name[..name.IndexOf('.')])) return null;
				return new CopiedValue("member", name[(dot + 1)..], FullName(name[..dot])) is { IsValid: true } member ? member : null;
			}

			static string? Characters(string name) => name.ToUpperInvariant() switch { "VBCRLF" or "VBNEWLINE" => "\r\n", "VBLF" => "\n", "VBCR" => "\r", "VBTAB" => "\t", _ => null };

			static int Size(SyntaxNode? node) => node is LiteralExpressionSyntax { Token.Value: int size } ? size : -1;

			static IEnumerable<SyntaxNode> Arguments(VbSyntax.ArgumentListSyntax? list) => list?.Arguments.OfType<VbSyntax.SimpleArgumentSyntax>().Select(item => (SyntaxNode)item.Expression) ?? [];

			CopiedValue? With(string kind, string? text, SyntaxNode type, IEnumerable<SyntaxNode> items)
			{
				var values = items.Select(Read).ToList();
				return values.All(value => value != null) && new CopiedValue(kind, text, FullName(type.ToString()), values!) is { IsValid: true } result ? result : null;
			}

			CopiedValue? Negative(SyntaxNode operand) => Read(operand) is { } positive ? new CopiedValue("neg", Items: [positive]) : null;

			CopiedValue? Or(SyntaxNode left, SyntaxNode right) => Read(left) is { } first && Read(right) is { } second ? new CopiedValue("or", Items: [first, second]) : null;

			/// <summary>A long text, or one with line breaks, is written in pieces.</summary>
			CopiedValue? Joined(SyntaxNode left, SyntaxNode right)
				=> Read(left) is { Kind: "string" or "char" } first && Read(right) is { Kind: "string" or "char" } second ? new CopiedValue("string", first.Text + second.Text) : null;

			CopiedValue? Called(SyntaxNode owner, string method, List<SyntaxNode> arguments)
			{
				if (method == "GetString" && arguments is [LiteralExpressionSyntax { Token.Value: string } or VbSyntax.LiteralExpressionSyntax { Token.Value: string }])
					return Read(arguments[0]) is { Text: { } key } && textOf(key) is { } text ? new CopiedValue("string", text) : null;
				return PathOf(owner) is { Length: > 0 } ? With("call", method, owner, arguments) : null;
			}

			static CopiedValue? Constant(object? value) => value switch {
				null => new CopiedValue("null"),
				string text => new CopiedValue("string", text),
				char character => new CopiedValue("char", character.ToString()),
				bool yes => new CopiedValue("bool", yes ? "true" : "false"),
				float number => Number(number.ToString("R", CultureInfo.InvariantCulture), "float"),
				double number => Number(number.ToString("R", CultureInfo.InvariantCulture), "double"),
				decimal number => Number(number.ToString(CultureInfo.InvariantCulture), "decimal"),
				int or uint or long or ulong => Number(Convert.ToString(value, CultureInfo.InvariantCulture)!, value switch { int => "int", uint => "uint", long => "long", _ => "ulong" }),
				_ => null
			};

			static CopiedValue Number(string text, string type) => new("number", text, type);

			static readonly Dictionary<string, string> conversions = new(StringComparer.OrdinalIgnoreCase) {
				["CByte"] = "System.Byte", ["CSByte"] = "System.SByte", ["CShort"] = "System.Int16", ["CUShort"] = "System.UInt16", ["CInt"] = "System.Int32", ["CUInt"] = "System.UInt32",
				["CLng"] = "System.Int64", ["CULng"] = "System.UInt64", ["CSng"] = "System.Single", ["CDbl"] = "System.Double", ["CDec"] = "System.Decimal", ["CStr"] = "System.String",
				["CBool"] = "System.Boolean", ["CChar"] = "System.Char", ["CObj"] = "System.Object"
			};
		}

		sealed class Writer(bool visualBasic, Func<string, string> component)
		{
			public string TypeName(string type) => keywords.FirstOrDefault(word => word.Type == type) is { Type: not null } word ? visualBasic ? word.Basic : word.CSharp : type;

			public string Write(CopiedValue value)
			{
				string All() => string.Join(", ", value.Items!.Select(Write));
				switch (value.Kind) {
					case "null": return visualBasic ? "Nothing" : "null";
					case "string": return visualBasic ? BasicText(value.Text!) : SymbolDisplay.FormatLiteral(value.Text!, true);
					case "char": return visualBasic ? char.IsControl(value.Text![0]) ? Character(value.Text[0]) : "\"" + value.Text.Replace("\"", "\"\"") + "\"c" : SymbolDisplay.FormatLiteral(value.Text![0], true);
					case "bool": return visualBasic ? value.Text == "true" ? "True" : "False" : value.Text!;
					case "number": return value.Text + (visualBasic ? value.Type switch { "uint" => "UI", "long" => "L", "ulong" => "UL", "float" => "!", "double" => "R", "decimal" => "D", _ => "" }
						: value.Type switch { "uint" => "U", "long" => "L", "ulong" => "UL", "float" => "F", "double" => "D", "decimal" => "M", _ => "" });
					case "new": return (visualBasic ? "New " : "new ") + TypeName(value.Type!) + "(" + All() + ")";
					case "array": return visualBasic ? $"New {TypeName(value.Type!)}() {{{All()}}}" : value.Items!.Count == 0 ? $"new {TypeName(value.Type!)}[0]" : $"new {TypeName(value.Type!)}[] {{ {All()} }}";
					case "member": return value.Type + "." + value.Text;
					case "call": return value.Type + "." + value.Text + "(" + All() + ")";
					case "cast": return visualBasic ? $"CType({All()}, {TypeName(value.Type!)})" : $"(({TypeName(value.Type!)})({All()}))";
					case "or": return "(" + Write(value.Items![0]) + (visualBasic ? " Or " : " | ") + Write(value.Items[1]) + ")";
					case "neg": return "-" + Write(value.Items![0]);
					case "typeof": return (visualBasic ? "GetType(" : "typeof(") + TypeName(value.Type!) + ")";
					default: return component(value.Text!);
				}
			}

			static string Character(char character) => "Global.Microsoft.VisualBasic.ChrW(" + ((int)character).ToString(CultureInfo.InvariantCulture) + ")";

			/// <summary>Visual Basic has no escapes in a text.</summary>
			static string BasicText(string text)
			{
				var pieces = Regex.Matches(text, @"[\x00-\x1f\x7f\x85\u2028\u2029]|[^\x00-\x1f\x7f\x85\u2028\u2029]+")
					.Select(piece => piece.Value is [var first] && (char.IsControl(first) || first is '\u2028' or '\u2029') ? Character(first) : "\"" + piece.Value.Replace("\"", "\"\"").Replace("\u201c", "\u201c\u201c").Replace("\u201d", "\u201d\u201d") + "\"").ToList();
				return pieces.Count == 0 ? "\"\"" : string.Join(" & ", pieces);
			}
		}
	}
}
