using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// Renames the uses of a component's field in the sources of the form that the user writes (Form1.cs), as Visual Studio does.
/// The compiler decides what is a use: a local variable, a member of another class, a comment and a string stay. The sources
/// alone are enough for that, since the field and its uses are both in them; other files of the project are not in the snapshot.
/// </summary>
static class ComponentRename
{
	/// <summary>The new texts by file, without the files that do not change and the designer file.</summary>
	/// <exception cref="ArgumentException">The form has another member of the new name.</exception>
	public static IReadOnlyDictionary<DesignerSourceFileSnapshot, string> Rename(IReadOnlyList<DesignerSourceFileSnapshot> files,
		DesignerSourceFileSnapshot designer, bool visualBasic, string oldName, string newName)
	{
		var trees = files.ToDictionary(file => file, file => visualBasic
			? Vb.VisualBasicSyntaxTree.ParseText(file.Text) : CSharpSyntaxTree.ParseText(file.Text));
		var references = new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) };
		Compilation compilation = visualBasic
			? Vb.VisualBasicCompilation.Create("Rename", trees.Values, references, new Vb.VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
			: CSharpCompilation.Create("Rename", trees.Values, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
		var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

		var designerModel = compilation.GetSemanticModel(trees[designer]);
		var component = trees[designer].GetRoot().DescendantNodes()
			.Where(node => node is VariableDeclaratorSyntax or VbSyntax.ModifiedIdentifierSyntax)
			.Select(node => designerModel.GetDeclaredSymbol(node))
			.FirstOrDefault(symbol => symbol?.ContainingType != null && symbol.Kind is SymbolKind.Field or SymbolKind.Property
				&& symbol.Name.Equals(oldName, comparison));
		var result = new Dictionary<DesignerSourceFileSnapshot, string>();
		if (component == null)
			return result;
		// A change of case only, which Visual Basic does not see, meets the component itself.
		if (component.ContainingType.GetMembers(newName).Any(member => !SymbolEqualityComparer.Default.Equals(member, component) && !member.IsImplicitlyDeclared))
			throw new ArgumentException(component.ContainingType.Name + " already has a member named " + newName + ".", nameof(newName));

		foreach (var (file, tree) in trees) {
			if (file == designer)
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
				if (!identifier.ValueText.Equals(oldName, comparison) || !IsComponent(model, name, component))
					continue;
				// A local variable or a parameter of the new name would take the place of the component.
				var hidden = IsUnqualified(name) && model.LookupSymbols(name.SpanStart, name: newName)
					.Any(symbol => symbol.Kind is SymbolKind.Local or SymbolKind.Parameter or SymbolKind.RangeVariable);
				changes.Add(new TextChange(identifier.Span, (hidden ? visualBasic ? "Me." : "this." : "") + newName));
			}
			if (changes.Count > 0)
				result.Add(file, SourceText.From(file.Text).WithChanges(changes).ToString());
		}
		return result;
	}

	static bool IsComponent(SemanticModel model, SyntaxNode name, ISymbol component)
	{
		// Handles button1.Click: only a component of this class can stand there.
		if (name is VbSyntax.WithEventsEventContainerSyntax)
			return true;
		var info = model.GetSymbolInfo(name);
		return SymbolEqualityComparer.Default.Equals(info.Symbol, component)
			|| info.CandidateSymbols.Contains(component, SymbolEqualityComparer.Default);
	}

	static bool IsUnqualified(SyntaxNode name) => name.Parent switch {
		MemberAccessExpressionSyntax access => access.Expression == name,
		MemberBindingExpressionSyntax => false,
		VbSyntax.MemberAccessExpressionSyntax access => access.Expression == name,
		_ => name is not VbSyntax.WithEventsEventContainerSyntax
	};
}
