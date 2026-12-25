// Roslyn-based WinForms designer detection for Visual Basic - the VB counterpart of
// CSharpFormsClaim. In the out-of-process
// architecture (the default since 2026-08) the parent only needs to (a) decide whether a
// .vb file is designable and (b) locate its .Designer.vb companion; the child-side
// SnapshotDesignerLoader/DesignerHostService do all real VB parsing, component loading
// and source rewriting.

using System;
using System.Collections.Generic;
using System.ComponentModel.Design.Serialization;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop.Workbench;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>Whether a .vb file is a form, a user control or a component the Windows Forms designer opens.</summary>
	public sealed class VbFormsClaim : DesignerClaimTest
	{
		public override bool Matches(FileName fileName, string text)
		{
			// The design view attaches to the primary partial (Foo.vb); the generated
			// Foo.Designer.vb is a companion that should stay a plain source view - otherwise
			// opening the .Designer.vb file from the project browser spawns a second design
			// view over the same form.
			if (fileName.ToString().EndsWith(".Designer.vb", StringComparison.OrdinalIgnoreCase))
				return false;

			// Syntactic-only check (no semantic model/compilation needed just to decide whether
			// to attach). The classic split convention puts the base type in Foo.vb but
			// InitializeComponent in Foo.Designer.vb - a single partial DECLARATION rarely has
			// both, so gather class declarations (grouped by name) across BOTH files before
			// deciding, mirroring CSharpFormsClaim's resolution.
			var texts = new List<string> { text };
			var designerPath = Path.Combine(
				Path.GetDirectoryName(fileName.ToString()) ?? "",
				Path.GetFileNameWithoutExtension(fileName.ToString()) + ".Designer.vb");
			if (File.Exists(designerPath)) {
				try {
					texts.Add(File.ReadAllText(designerPath));
				} catch (IOException) {
					// Fall through with just the primary file's text.
				}
			}
			return IsDesignableAcrossParts(texts);
		}

		static bool IsDesignableAcrossParts(IReadOnlyList<string> sourceTexts)
		{
			var classDeclsByName = sourceTexts
				.SelectMany(text => VisualBasicSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassBlockSyntax>())
				.GroupBy(c => c.BlockStatement.Identifier.ValueText);

			foreach (var parts in classDeclsByName) {
				var initialize = parts.SelectMany(c => c.Members.OfType<MethodBlockSyntax>())
					.FirstOrDefault(m => m.BlockStatement is MethodStatementSyntax method
						&& method.DeclarationKeyword.IsKind(SyntaxKind.SubKeyword)
						&& method.Identifier.ValueText == "InitializeComponent"
						&& method.ParameterList.Parameters.Count == 0);
				bool baseIsFormOrControl = parts.Any(c => c.Inherits
					.SelectMany(inherits => inherits.Types)
					.Any(t => t.ToString().EndsWith("Form", StringComparison.Ordinal)
					       || t.ToString().EndsWith("UserControl", StringComparison.Ordinal)
					       || t.ToString().EndsWith("Component", StringComparison.Ordinal)));
				if (initialize != null && (baseIsFormOrControl || (parts.Any(c => c.Inherits.Count > 0) && SetsFormSize(initialize))))
					return true;
			}
			return false;
		}

		/// <summary>A form derived from another form of the project may have any base name, such as Form1; see <see cref="CSharpFormsClaim"/>.</summary>
		static bool SetsFormSize(MethodBlockSyntax initialize)
			=> initialize.Statements.OfType<AssignmentStatementSyntax>()
				.Any(item => item.Left.ToString().ToUpperInvariant() is "ME.AUTOSCALEMODE" or "AUTOSCALEMODE" or "ME.CLIENTSIZE" or "CLIENTSIZE");

	}

	public class VbDesignerLoaderProvider : IDesignerLoaderProvider
	{
		public DesignerLoader CreateLoader(FormsDesignerViewContent viewContent)
		{
		// No in-process VB loader exists; the VB backend is child-owned only.
		throw new NotSupportedException(
			"The Visual Basic WinForms designer requires the out-of-process host.");
		}

		/// <summary>
		/// The classic WinForms convention: "Foo.vb" designs alongside a co-located
		/// "Foo.Designer.vb" holding the generated field declarations and InitializeComponent.
		/// </summary>
		public IReadOnlyList<OpenedFile> GetSourceFiles(FormsDesignerViewContent viewContent, out OpenedFile designerCodeFile)
		{
			var primaryFileName = viewContent.PrimaryFileName;
			var files = new List<OpenedFile> { viewContent.PrimaryFile };

			var designerPath = FileName.Create(Path.Combine(
				Path.GetDirectoryName(primaryFileName) ?? "",
				Path.GetFileNameWithoutExtension(primaryFileName) + ".Designer.vb"));

			OpenedFile designerFile = null;
			if (File.Exists(designerPath)) {
				designerFile = SD.FileService.GetOrCreateOpenedFile(designerPath);
				files.Add(designerFile);
			}

			designerCodeFile = designerFile ?? viewContent.PrimaryFile;
			return files;
		}
	}
}
