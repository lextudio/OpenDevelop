// Roslyn-based WinForms designer detection for C#. In the out-of-process architecture (the only
// one since 2026-08, see doc/technotes/winforms-designer.md) the parent only needs to (a) decide
// whether a .cs file is designable and (b) locate its .Designer.cs companion; the child-side
// SnapshotDesignerLoader/DesignerHostService do all real C# parsing, component loading and
// source rewriting. This is the C# counterpart of VbFormsClaim.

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
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace ICSharpCode.FormsDesigner
{
	/// <summary>Whether a .cs file is a form, a user control or a component the Windows Forms designer opens.</summary>
	public sealed class CSharpFormsClaim : DesignerClaimTest
	{
		public override bool Matches(FileName fileName, string text)
		{
			// The design view attaches to the primary partial (Foo.cs); the generated
			// Foo.Designer.cs is a companion that should stay a plain source view - otherwise
			// opening the .Designer.cs file from the project browser spawns a second design
			// view over the same form.
			if (fileName.ToString().EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
				return false;

			// Syntactic-only check (no semantic model/compilation needed just to decide whether
			// to attach). The classic split convention puts the base type in Foo.cs but
			// InitializeComponent in Foo.Designer.cs - a single partial DECLARATION rarely has
			// both, so gather class declarations (grouped by name) across BOTH files before
			// deciding, mirroring VbFormsClaim's resolution.
			var texts = new List<string> { text };
			var designerPath = Path.Combine(
				Path.GetDirectoryName(fileName.ToString()) ?? "",
				Path.GetFileNameWithoutExtension(fileName.ToString()) + ".Designer.cs");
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
				.SelectMany(text => CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
				.GroupBy(c => c.Identifier.ValueText);

			foreach (var parts in classDeclsByName) {
				var initialize = parts.SelectMany(c => c.Members.OfType<MethodDeclarationSyntax>())
					.FirstOrDefault(m => m.Identifier.ValueText == "InitializeComponent"
						&& m.ParameterList.Parameters.Count == 0);
				bool baseIsFormOrControl = parts.Any(c => c.BaseList?.Types
					.Any(t => t.ToString().EndsWith("Form", StringComparison.Ordinal)
					       || t.ToString().EndsWith("UserControl", StringComparison.Ordinal)
					       || t.ToString().EndsWith("Component", StringComparison.Ordinal)) == true);
				if (initialize != null && (baseIsFormOrControl || (parts.Any(c => c.BaseList != null) && SetsFormSize(initialize))))
					return true;
			}
			return false;
		}

		/// <summary>A form derived from another form of the project may have any base name, such as Form1. Its InitializeComponent sets
		/// what only forms and user controls have, which the hand-written ones of other frameworks do not.</summary>
		static bool SetsFormSize(MethodDeclarationSyntax initialize)
			=> initialize.DescendantNodes().OfType<AssignmentExpressionSyntax>()
				.Any(item => item.Left.ToString() is "this.AutoScaleMode" or "AutoScaleMode" or "this.ClientSize" or "ClientSize");

	}

	public class CSharpDesignerLoaderProvider : IDesignerLoaderProvider
	{
		public DesignerLoader CreateLoader(FormsDesignerViewContent viewContent)
		{
			// No in-process C# loader exists anymore; the C# backend is child-owned only.
			throw new NotSupportedException(
				"The C# WinForms designer requires the out-of-process host.");
		}

		/// <summary>
		/// The classic WinForms convention: "Foo.cs" designs alongside a co-located
		/// "Foo.Designer.cs" holding the generated field declarations and InitializeComponent.
		/// </summary>
		public IReadOnlyList<OpenedFile> GetSourceFiles(FormsDesignerViewContent viewContent, out OpenedFile designerCodeFile)
		{
			var primaryFileName = viewContent.PrimaryFileName;
			var files = new List<OpenedFile> { viewContent.PrimaryFile };

			var designerPath = FileName.Create(Path.Combine(
				Path.GetDirectoryName(primaryFileName) ?? "",
				Path.GetFileNameWithoutExtension(primaryFileName) + ".Designer.cs"));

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
