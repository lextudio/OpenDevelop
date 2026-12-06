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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.TextMate;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Implementation of IEditorControlService, allows other addins to create editors or access the options without
	/// requiring a reference to AvalonEdit.AddIn.
	/// </summary>
	public class AvalonEditorControlService : IEditorControlService
	{
		public ITextEditorOptions GlobalOptions {
			get { return CodeEditorOptions.Instance; }
		}
		
		public ITextEditor CreateEditor(out object control)
		{
			SharpDevelopTextEditor editor = new SharpDevelopTextEditor();
			control = editor;
			return new CodeCompletionEditorAdapter(editor);
		}
		
		public string GetLanguageId(IDocument document)
		{
			if (document == null || string.IsNullOrEmpty(document.FileName))
				return null;
			return TextMateGrammarService.GetLanguageId(Path.GetExtension(document.FileName));
		}

		public bool ApplySyntaxHighlighting(TextEditor editor, string extension)
		{
			var transformers = editor.TextArea.TextView.LineTransformers;
			foreach (var old in transformers.OfType<TextMateHighlightingColorizer>().ToList()) {
				transformers.Remove(old);
				old.Dispose();
			}
			if (string.IsNullOrEmpty(extension))
				return false;
			if (extension[0] != '.')
				extension = "." + extension;
			var colorizer = TextMateGrammarService.TryCreate(editor.Document, editor.TextArea.TextView, extension);
			if (colorizer == null)
				return false;
			transformers.Insert(0, colorizer);
			return true;
		}

		public IHighlighter CreateHighlighter(IDocument document)
		{
			// Language colouring comes from TextMate, which has no IHighlighter form; only highlighters contributed
			// by add-ins (semantic ones) take part, so a plain document yields a highlighter without colours.
			var highlighters = SD.AddInTree.BuildItems<IHighlighter>(HighlighterDoozer.AddInPath, document, false);
			return new MultiHighlighter(document, highlighters.ToArray());
		}
	}

	public class HighlighterDoozer : IDoozer
	{
		internal const string AddInPath = "/SharpDevelop/ViewContent/AvalonEdit/Highlighters";
		
		public bool HandleConditions {
			get { return false; }
		}
		
		public object BuildItem(BuildItemArgs args)
		{
			if (!(args.Parameter is IDocument))
				throw new ArgumentException("Caller must be IDocument!");
			Codon codon = args.Codon;
			if (!codon.Properties["extensions"].Split(';').Contains(Path.GetExtension(((IDocument)args.Parameter).FileName)))
				return null;
			return Activator.CreateInstance(codon.AddIn.FindType(codon.Properties["class"]), args.Parameter);
		}
	}

}
