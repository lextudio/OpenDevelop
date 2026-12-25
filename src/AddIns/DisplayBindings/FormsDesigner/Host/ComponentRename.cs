using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// Renames the uses of a component's field in the sources of the form that the user writes (Form1.cs), as Visual Studio does.
/// Other files of the project are not in the snapshot.
/// </summary>
static class ComponentRename
{
	/// <summary>The new texts by file, without the files that do not change and the designer file.</summary>
	/// <exception cref="ArgumentException">The form has another member of the new name, or it is not a name.</exception>
	public static IReadOnlyDictionary<DesignerSourceFileSnapshot, string> Rename(IReadOnlyList<DesignerSourceFileSnapshot> files,
		DesignerSourceFileSnapshot designer, bool visualBasic, string oldName, string newName)
	{
		var comparison = visualBasic ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var root = (visualBasic ? Vb.VisualBasicSyntaxTree.ParseText(designer.Text) : CSharpSyntaxTree.ParseText(designer.Text)).GetRoot();
		var field = root.DescendantNodes().FirstOrDefault(node => node switch {
			VariableDeclaratorSyntax csharp => csharp.Parent?.Parent is FieldDeclarationSyntax && csharp.Identifier.ValueText.Equals(oldName, comparison),
			VbSyntax.ModifiedIdentifierSyntax basic => basic.Parent?.Parent is VbSyntax.FieldDeclarationSyntax && basic.Identifier.ValueText.Equals(oldName, comparison),
			_ => false
		});
		if (field == null)
			return new Dictionary<DesignerSourceFileSnapshot, string>();
		// The name in metadata: a nested class follows a plus sign.
		var className = string.Concat(field.Ancestors().Select(node => node switch {
			ClassDeclarationSyntax type => type.Identifier.ValueText + "+",
			BaseNamespaceDeclarationSyntax space => space.Name + ".",
			VbSyntax.ClassBlockSyntax type => type.ClassStatement.Identifier.ValueText + "+",
			VbSyntax.NamespaceBlockSyntax space => space.NamespaceStatement.Name + ".",
			_ => null
		}).Where(name => name != null).Reverse()).TrimEnd('+');
		var changed = MemberRename.Rename(files.ToDictionary(file => file.FileName, file => file.Text), visualBasic, className, oldName, newName, generated: false);
		return files.Where(file => file != designer && changed.ContainsKey(file.FileName)).ToDictionary(file => file, file => changed[file.FileName]);
	}
}
