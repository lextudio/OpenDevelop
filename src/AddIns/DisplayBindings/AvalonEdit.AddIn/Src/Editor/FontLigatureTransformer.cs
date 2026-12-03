// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.Collections.Generic;

using ICSharpCode.AvalonEdit.Rendering;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Applies the editor's font-ligature preference to every visual line. AvalonEdit only fills
	/// missing typography properties when another element already set them, so a line transformer
	/// is the seam that lets the option reach WPF's TextFormatter.
	/// </summary>
	sealed class FontLigatureTransformer : IVisualLineTransformer
	{
		readonly Options.CodeEditorOptions options;

		public FontLigatureTransformer(Options.CodeEditorOptions options)
		{
			this.options = options;
		}

		public void Transform(ITextRunConstructionContext context, IList<VisualLineElement> elements)
		{
			var typography = new EditorTypographyProperties(options.EnableFontLigatures);
			foreach (VisualLineElement element in elements) {
				element.TextRunProperties.SetTypographyProperties(typography);
			}
		}

		sealed class EditorTypographyProperties : DefaultTextRunTypographyProperties
		{
			readonly bool ligatures;

			public EditorTypographyProperties(bool ligatures)
			{
				this.ligatures = ligatures;
			}

			// OpenMono's 55 programming sequences live in calt (ContextualAlternates); the other
			// two cover fonts whose ligatures are registered as standard/contextual ligatures.
			public override bool StandardLigatures => ligatures;
			public override bool ContextualLigatures => ligatures;
			public override bool ContextualAlternates => ligatures;
		}
	}
}
