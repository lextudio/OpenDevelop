#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Services
{
	/// <summary>A setting of the project, and the expression that reads its class (<c>global::App.Properties.Settings.Default</c>).</summary>
	internal sealed record ProjectSetting(string Name, string TypeName, string Owner)
	{
		public string Expression => Owner + "." + Name;
	}

	/// <summary>
	/// The properties that the designer code takes from the project's settings, written as Visual Studio does: an assignment and, for a
	/// component that can be bound, a <c>DataBindings.Add</c> before it, which also stores what the user changes at run time.
	/// </summary>
	internal static class SettingsBindingSource
	{
		/// <summary>The settings of a class, with the full names of their types.</summary>
		public static IEnumerable<ProjectSetting> Settings(ProjectResourceClass type, string? rootNamespace)
		{
			var owner = (type.IsVisualBasic ? "Global." + (string.IsNullOrEmpty(rootNamespace) ? "" : rootNamespace + ".") : "global::") + type.ClassName + ".Default";
			return type.Defaults.Select(item => new ProjectSetting(item.Key, FullTypeName(item.Value.TypeName), owner));
		}

		/// <summary>The generated code has the keywords of its language.</summary>
		static string FullTypeName(string name) => name.ToLowerInvariant() switch {
			"string" => "System.String", "bool" or "boolean" => "System.Boolean", "char" => "System.Char",
			"byte" => "System.Byte", "sbyte" => "System.SByte", "short" => "System.Int16", "ushort" => "System.UInt16",
			"int" or "integer" => "System.Int32", "uint" or "uinteger" => "System.UInt32", "long" => "System.Int64", "ulong" => "System.UInt64",
			"float" or "single" => "System.Single", "double" => "System.Double", "decimal" => "System.Decimal", "date" => "System.DateTime",
			_ => name
		};

		/// <summary>The setting of each property that has one, by component and property. The form itself has the component name "".</summary>
		public static Dictionary<(string Component, string Property), string> Read(string source, bool visualBasic, IReadOnlyCollection<ProjectResourceClass> classes)
		{
			var result = new Dictionary<(string, string), string>();
			foreach (var node in Parse(source, visualBasic).DescendantNodes()) {
				var (left, right) = node switch {
					AssignmentExpressionSyntax csharp => (csharp.Left, csharp.Right),
					VbSyntax.AssignmentStatementSyntax basic => ((SyntaxNode)basic.Left, (SyntaxNode)basic.Right),
					_ => (null, null)
				};
				if (left == null || right == null) continue;
				var expression = right.ToString();
				if (!expression.Contains(".Default.", Comparison(visualBasic))) continue;
				if (classes.Where(type => type.IsSettings).Select(type => type.MemberOf(expression)).FirstOrDefault(member => member != null) is not { } setting) continue;
				var target = WithoutSelf(left.ToString());
				var dot = target.LastIndexOf('.');
				result[(dot < 0 ? "" : target.Substring(0, dot), target.Substring(dot + 1))] = setting;
			}
			return result;
		}

		/// <summary>Takes a property from a setting or, with null, from nowhere. A binding that the property had goes away: it can have only
		/// one. Nothing else of the text changes.</summary>
		public static string Set(string source, bool visualBasic, string componentName, string propertyName, ProjectSetting? setting, bool bindable)
		{
			foreach (var statement in Bindings(source, visualBasic, componentName, propertyName).OrderByDescending(node => node.SpanStart))
				source = ResourceImageSourceBinding.RemoveStatement(source, statement);
			source = ResourceImageSourceBinding.SetAssignment(source, visualBasic, componentName, propertyName, setting?.Expression ?? "");
			if (setting == null || !bindable) return source;

			var target = componentName.Length == 0 ? propertyName : componentName + "." + propertyName;
			var assignment = Parse(source, visualBasic).DescendantNodes().Last(node => node switch {
				ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax csharp } => Same(csharp.Left, target, visualBasic),
				VbSyntax.AssignmentStatementSyntax basic => Same(basic.Left, target, visualBasic),
				_ => false
			});
			var at = assignment.SpanStart;
			var line = at == 0 ? 0 : source.LastIndexOf('\n', at - 1) + 1;
			var indentation = source.Substring(line, at - line);
			if (!string.IsNullOrWhiteSpace(indentation)) indentation = "";
			var text = assignment.ToString();
			var self = text.StartsWith("this.", StringComparison.Ordinal) ? "this." : text.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? "Me." : "";
			var binding = $"{self}{(componentName.Length == 0 ? "" : componentName + ".")}DataBindings.Add({(visualBasic ? "New" : "new")} System.Windows.Forms.Binding(\"{propertyName}\", "
				+ $"{setting.Owner}, \"{setting.Name}\", {(visualBasic ? "True" : "true")}, System.Windows.Forms.DataSourceUpdateMode.OnPropertyChanged)){(visualBasic ? "" : ";")}";
			return source.Insert(at, binding + (source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + indentation);
		}

		/// <summary>The statements that bind the property, with a new Binding or with its arguments directly.</summary>
		static IEnumerable<SyntaxNode> Bindings(string source, bool visualBasic, string componentName, string propertyName)
		{
			var add = (componentName.Length == 0 ? "" : componentName + ".") + "DataBindings.Add";
			foreach (var node in Parse(source, visualBasic).DescendantNodes()) {
				var (target, statement) = node switch {
					InvocationExpressionSyntax { Parent: ExpressionStatementSyntax parent } csharp => (csharp.Expression, parent),
					VbSyntax.InvocationExpressionSyntax { Parent: VbSyntax.ExpressionStatementSyntax parent } basic => ((SyntaxNode)basic.Expression, (SyntaxNode)parent),
					_ => (null, null)
				};
				if (target == null || statement == null || !Same(target, add, visualBasic)) continue;
				// The first text in the call is the name of the property, in both forms.
				var bound = node.DescendantNodes().Select(item => item switch {
					LiteralExpressionSyntax csharp => csharp.Token.Value as string,
					VbSyntax.LiteralExpressionSyntax basic => basic.Token.Value as string,
					_ => null
				}).FirstOrDefault(text => text != null);
				if (string.Equals(bound, propertyName, Comparison(visualBasic))) yield return statement;
			}
		}

		/// <summary>The code after the source and the member of a property's binding, with the comma before it, or "".</summary>
		public static string FurtherArguments(string source, bool visualBasic, string componentName, string propertyName)
			=> Bindings(source, visualBasic, componentName, propertyName).Select(FurtherSpan).FirstOrDefault(span => span != null) is { } found
				? source.Substring(found.Start, found.Length) : "";

		/// <summary>Replaces that code. The text comes from the clipboard: anything but arguments is left out.</summary>
		public static string SetFurtherArguments(string source, bool visualBasic, string componentName, string propertyName, string arguments)
		{
			if (!arguments.TrimStart().StartsWith(',')) return source;
			var list = "(a, b, c" + arguments + ")";
			SyntaxNode parsed = visualBasic ? Vb.SyntaxFactory.ParseArgumentList(list) : SyntaxFactory.ParseArgumentList(list);
			if (parsed.ContainsDiagnostics || Bindings(source, visualBasic, componentName, propertyName).Select(FurtherSpan).FirstOrDefault(span => span != null) is not { } span)
				return source;
			return source.Substring(0, span.Start) + arguments + source.Substring(span.End);
		}

		/// <summary>What follows the third argument of a <c>DataBindings.Add</c> or of the new Binding in it.</summary>
		static TextSpan? FurtherSpan(SyntaxNode statement)
		{
			foreach (var node in statement.DescendantNodes()) {
				var arguments = node switch {
					ArgumentListSyntax csharp => csharp.Arguments.Cast<SyntaxNode>().ToList(),
					VbSyntax.ArgumentListSyntax basic => basic.Arguments.Cast<SyntaxNode>().ToList(),
					_ => null
				};
				if (arguments?.Count >= 3) return TextSpan.FromBounds(arguments[2].Span.End, arguments[^1].Span.End);
			}
			return null;
		}

		static SyntaxNode Parse(string source, bool visualBasic)
			=> (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(source) : CSharpSyntaxTree.ParseText(source)).GetRoot();
		static StringComparison Comparison(bool visualBasic) => visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		static bool Same(SyntaxNode node, string target, bool visualBasic) => WithoutSelf(node.ToString()).Equals(target, Comparison(visualBasic));
		static string WithoutSelf(string text) => text.StartsWith("this.", StringComparison.Ordinal) ? text.Substring(5)
			: text.StartsWith("Me.", StringComparison.OrdinalIgnoreCase) ? text.Substring(3) : text;
	}
}
