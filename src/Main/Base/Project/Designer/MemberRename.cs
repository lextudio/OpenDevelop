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

namespace ICSharpCode.SharpDevelop.Designer
{
	/// <summary>
	/// Renames the uses of a member in C# or Visual Basic sources, for a designer that renames the element the member stands for.
	/// The compiler decides what is a use: a local variable, a member of another class, a comment and a string stay. The sources
	/// alone are enough for that. The member need not be in them: the field of a XAML element is in code that the last build
	/// generated, which has the old name, or none.
	/// </summary>
	public static class MemberRename
	{
		/// <summary>The new texts of the files that change, by the key of the file.</summary>
		/// <param name="className">The full name of the class, without the root namespace of a Visual Basic project.</param>
		/// <param name="generated">Whether the class gets the member from generated code. A member of that name in
		/// <paramref name="sources"/> is then something else, and nothing is renamed.</param>
		/// <exception cref="ArgumentException">The new name is not a name in this language, or the class has a member of that name.</exception>
		public static IReadOnlyDictionary<string, string> Rename(IReadOnlyDictionary<string, string> sources, bool visualBasic,
			string className, string oldName, string newName, bool generated)
		{
			var result = new Dictionary<string, string>();
			var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			var trees = sources.ToDictionary(source => source.Key, source => Parse(source.Value, visualBasic));
			var compilation = Compile(trees.Values, visualBasic);
			var type = compilation.GetTypeByMetadataName(className);
			var member = type?.GetMembers(oldName).FirstOrDefault(candidate => !candidate.IsImplicitlyDeclared);
			if (generated) {
				if (member != null)
					return result;
				compilation = compilation.AddSyntaxTrees(Parse(Declaration(className, oldName, visualBasic), visualBasic));
				type = compilation.GetTypeByMetadataName(className);
				member = type?.GetMembers(oldName).FirstOrDefault(candidate => !candidate.IsImplicitlyDeclared);
			}
			if (type == null || member == null)
				return result;
			if (!(visualBasic ? Vb.SyntaxFacts.IsValidIdentifier(newName) && Vb.SyntaxFacts.GetKeywordKind(newName) == Vb.SyntaxKind.None
				: SyntaxFacts.IsValidIdentifier(newName) && SyntaxFacts.GetKeywordKind(newName) == SyntaxKind.None))
				throw new ArgumentException("'" + newName + "' is not a valid name.");
			// A change of case only, which Visual Basic does not see, meets the member itself.
			if (type.GetMembers(newName).Any(other => !SymbolEqualityComparer.Default.Equals(other, member) && !other.IsImplicitlyDeclared))
				throw new ArgumentException(type.Name + " already has a member named " + newName + ".");

			foreach (var (key, tree) in trees) {
				if (sources[key].IndexOf(oldName, comparison) < 0)
					continue;
				var model = compilation.GetSemanticModel(tree);
				var changes = new List<TextChange>();
				foreach (var name in tree.GetRoot().DescendantNodes(descendIntoTrivia: true)) {
					var identifier = name switch {
						IdentifierNameSyntax csharp => csharp.Identifier,
						VbSyntax.IdentifierNameSyntax basic => basic.Identifier,
						VbSyntax.WithEventsEventContainerSyntax handles => handles.Identifier,
						_ => default
					};
					if (!identifier.ValueText.Equals(oldName, comparison) || !IsMember(model, name, member))
						continue;
					// A local variable or a parameter of the new name would take the place of the member.
					var hidden = IsUnqualified(name) && model.LookupSymbols(name.SpanStart, name: newName)
						.Any(symbol => symbol.Kind is SymbolKind.Local or SymbolKind.Parameter or SymbolKind.RangeVariable);
					changes.Add(new TextChange(identifier.Span, (hidden ? visualBasic ? "Me." : "this." : "") + newName));
				}
				if (!generated)
					changes.AddRange(member.Locations.Where(location => location.SourceTree == tree).Select(location => new TextChange(location.SourceSpan, newName)));
				if (changes.Count > 0)
					result.Add(key, SourceText.From(sources[key]).WithChanges(changes.OrderBy(change => change.Span.Start)).ToString());
			}
			return result;
		}

		static SyntaxTree Parse(string text, bool visualBasic)
			=> visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(text) : CSharpSyntaxTree.ParseText(text);

		static Compilation Compile(IEnumerable<SyntaxTree> trees, bool visualBasic)
		{
			var references = new[] { typeof(object), typeof(Enumerable) }.Select(type => MetadataReference.CreateFromFile(type.Assembly.Location));
			return visualBasic
				? Vb.VisualBasicCompilation.Create("Rename", trees, references, new Vb.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
				: CSharpCompilation.Create("Rename", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		}

		static string Declaration(string className, string name, bool visualBasic)
		{
			var dot = className.LastIndexOf('.');
			var (space, type) = (dot < 0 ? null : className.Substring(0, dot), className.Substring(dot + 1));
			return visualBasic
				? (space == null ? "" : "Namespace " + space + "\n") + "Partial Class " + type + "\nFriend WithEvents " + name + " As Object\nEnd Class\n" + (space == null ? "" : "End Namespace\n")
				: (space == null ? "" : "namespace " + space + " {\n") + "partial class " + type + " { internal object " + name + "; }\n" + (space == null ? "" : "}\n");
		}

		static bool IsMember(SemanticModel model, SyntaxNode name, ISymbol member)
		{
			// Handles button1.Click: only a member of this class can stand there.
			if (name is VbSyntax.WithEventsEventContainerSyntax)
				return name.Ancestors().OfType<VbSyntax.ClassBlockSyntax>().FirstOrDefault() is { } block
					&& SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(block), member.ContainingType);
			var info = model.GetSymbolInfo(name);
			return SymbolEqualityComparer.Default.Equals(info.Symbol, member)
				|| info.CandidateSymbols.Contains(member, SymbolEqualityComparer.Default);
		}

		static bool IsUnqualified(SyntaxNode name) => name.Parent switch {
			MemberAccessExpressionSyntax access => access.Expression == name,
			MemberBindingExpressionSyntax => false,
			VbSyntax.MemberAccessExpressionSyntax access => access.Expression == name,
			_ => name is not VbSyntax.WithEventsEventContainerSyntax
		};
	}
}
