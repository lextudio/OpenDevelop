using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.FormsDesigner.Host;

public sealed partial class DesignerHostService
{
	/// <summary>The first syntax error in the code of the design with its line, or null. The loader takes what it understands of such code:
	/// the form would lack controls without a word, and an edit would go into the broken file.</summary>
	static string? SyntaxErrorIn(DesignerDocumentSnapshot snapshot)
	{
		var file = snapshot.Files.FirstOrDefault(IsDesignerFile);
		if (file == null) return null;
		SyntaxTree tree = IsVisualBasicDocument(snapshot)
			? Vb.VisualBasicSyntaxTree.ParseText(file.Text, new Vb.VisualBasicParseOptions(Vb.LanguageVersion.Latest))
			: CSharpSyntaxTree.ParseText(file.Text, new CSharpParseOptions(LanguageVersion.Preview));
		var errors = tree.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error);
		// The code of the user in the same file does not matter for the design, and is often half typed.
		if (snapshot.DesignerFileName == snapshot.PrimaryFileName) {
			var method = tree.GetRoot().DescendantNodes().FirstOrDefault(node => node is MethodDeclarationSyntax { Identifier.ValueText: "InitializeComponent" }
				|| node is VbSyntax.MethodBlockSyntax block && block.SubOrFunctionStatement.Identifier.ValueText.Equals("InitializeComponent", StringComparison.OrdinalIgnoreCase));
			errors = errors.Where(item => method?.Span.IntersectsWith(item.Location.SourceSpan) == true);
		}
		return errors.OrderBy(item => item.Location.SourceSpan.Start).FirstOrDefault() is { } error
			? $"{Path.GetFileName(file.FileName)}({error.Location.GetLineSpan().StartLinePosition.Line + 1}): {error.Id}: {error.GetMessage()}" : null;
	}
}
