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
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using ICSharpCode.AvalonEdit.AddIn.Options;
using ICSharpCode.AvalonEdit.AddIn.Snippets;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Indentation;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.AvalonEdit;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.Editor.Commands;
using Microsoft.VisualStudio.Text.Editor;
using OpenDevelop.EditorConfigResolver;
using Microsoft.VisualStudio.Text.Editor.OptionsExtensionMethods;

namespace ICSharpCode.AvalonEdit.AddIn
{
	/// <summary>
	/// Wraps the CodeEditor class to provide the ITextEditor interface.
	/// </summary>
	sealed class CodeEditorAdapter : CodeCompletionEditorAdapter
	{
		readonly CodeEditor codeEditor;
		ITextEditorOptions options;
		
		public CodeEditorAdapter(CodeEditor codeEditor, CodeEditorView textEditor) : base(textEditor)
		{
			if (codeEditor == null)
				throw new ArgumentNullException("codeEditor");
			this.codeEditor = codeEditor;
			options = CodeEditorOptions.Instance;
		}
		
		public override FileName FileName {
			get { return codeEditor.FileName; }
		}
		
		ILanguageBinding languageBinding;
		
		public override ILanguageBinding Language {
			get { return languageBinding; }
		}
		
		List<ITextEditorExtension> extensions;
		const string extensionsPath = "/SharpDevelop/ViewContent/TextEditor/Extensions";
		
		public override ITextEditor PrimaryView {
			get { return codeEditor.PrimaryTextEditorAdapter; }
		}
		
		internal void FileNameChanged()
		{
			DetachExtensions();
			codeEditor.PrimaryTextEditor?.RemoveParserFolding();
			ResetEditorConfigIndentation();
			AttachFreshExtensionsAndApplyEditorConfig();
			
			languageBinding = SD.LanguageService.GetLanguageByFileName(PrimaryView.FileName);
			
			// update properties set by languageBinding
			this.TextEditor.TextArea.IndentationStrategy = new OptionControlledIndentationStrategy(this, languageBinding.FormattingStrategy);
		}
		
		EditorConfigIndentationOptions editorConfigOptions;

		/// <summary>
		/// Builds the extensions anew and attaches them, then puts the document's .editorconfig layer on top of whatever they
		/// installed. Always fresh instances, as on a file name change: an extension is never attached twice after one Detach.
		/// After the extensions: an ITextEditorExtension may install its own ITextEditorOptions service and replace
		/// TextEditor.Options when it attaches (the legacy C# policy extension did; it is not built in this fork). The
		/// .editorconfig of the document must win over such a layer, so this one goes on top.
		/// </summary>
		void AttachFreshExtensionsAndApplyEditorConfig()
		{
			extensions = AddInTree.BuildItems<ITextEditorExtension>(extensionsPath, this, false);
			AttachExtensions();
			ApplyEditorConfigIndentation();
		}

		/// <summary>
		/// Applies a newly resolved configuration (CodeEditor.EditorConfiguration) to this editor with the same sequence as a
		/// file name change, minus the language binding. The text of the document is not touched.
		/// </summary>
		internal void ReapplyEditorConfigIndentation()
		{
			DetachExtensions();
			ResetEditorConfigIndentation();
			AttachFreshExtensionsAndApplyEditorConfig();
		}

		/// <summary>Removes the document's .editorconfig layer: the editor goes back to the shared global options.</summary>
		internal void ResetEditorConfigIndentation()
		{
			if (editorConfigOptions == null)
				return;
			var textView = this.TextEditor.TextArea.TextView;
			if (textView.GetService<ITextEditorOptions>() == editorConfigOptions)
				textView.Services.RemoveService(typeof(ITextEditorOptions));
			this.TextEditor.Options = CodeEditorOptions.Instance;
			editorConfigOptions.Dispose();
			editorConfigOptions = null;
			if (this.GetService(typeof(ITextView)) is ITextView view) {
				view.Options.ClearOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId);
				view.Options.ClearOptionValue(DefaultOptions.IndentSizeOptionId);
				view.Options.ClearOptionValue(DefaultOptions.TabSizeOptionId);
			}
			options = this.GetService<ITextEditorOptions>() ?? CodeEditorOptions.Instance;
		}

		/// <summary>
		/// Puts the document's .editorconfig indentation (indent_style, indent_size, tab_width) on this editor only. A document
		/// whose configuration defines none of them keeps the global options object untouched. It never throws: a problem here
		/// must not stop the file from opening.
		/// </summary>
		void ApplyEditorConfigIndentation()
		{
			var configuration = codeEditor.EditorConfiguration;
			// Whether a defined property takes effect can depend on the Tools > Options style (tab_width only matters on tabs), and
			// that can change later, so the layer exists whenever the configuration defines any of the three.
			if (configuration == null || (configuration.IndentStyle == null && configuration.IndentSize == null && configuration.TabWidth == null))
				return;
			try {
				var overlay = new EditorConfigIndentationOptions(configuration, this.TextEditor.Options, options);
				editorConfigOptions = overlay;
				this.TextEditor.Options = overlay.TextEditorOptions;
				var textView = this.TextEditor.TextArea.TextView;
				textView.Services.RemoveService(typeof(ITextEditorOptions));
				textView.Services.AddService(typeof(ITextEditorOptions), overlay);
				options = overlay;
				// Extensions written against the VS editor API read the view-scoped options (global parent, local value here).
				// A change of the baseline can add or remove what the configuration fixes, so the local values follow it.
				overlay.IndentationChanged += (sender, e) => SyncViewIndentationOptions(overlay.Indentation);
				SyncViewIndentationOptions(overlay.Indentation);
			} catch (Exception ex) {
				SD.Log.Warn("Could not apply the .editorconfig indentation of " + codeEditor.FileName, ex);
			}
		}

		/// <summary>Local values on the view-scoped VS options for what the configuration fixes; the rest is cleared (global value).</summary>
		void SyncViewIndentationOptions(EditorConfigIndentation indentation)
		{
			if (!(this.GetService(typeof(ITextView)) is ITextView view))
				return;
			if (indentation.ConvertTabsToSpaces is bool convert)
				view.Options.SetOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId, convert);
			else
				view.Options.ClearOptionValue(DefaultOptions.ConvertTabsToSpacesOptionId);
			if (indentation.Size is int size) {
				view.Options.SetOptionValue(DefaultOptions.IndentSizeOptionId, size);
				view.Options.SetOptionValue(DefaultOptions.TabSizeOptionId, size);
			} else {
				view.Options.ClearOptionValue(DefaultOptions.IndentSizeOptionId);
				view.Options.ClearOptionValue(DefaultOptions.TabSizeOptionId);
			}
		}

		internal void DetachExtensions()
		{
			if (extensions != null) {
				// Detach extensions in reverse order
				for (int i = extensions.Count - 1; i >= 0; i--) {
					extensions[i].Detach();
				}
			}
			
			// Switch to global options, if no specific options service is registered
			options = this.GetService<ITextEditorOptions>() ?? CodeEditorOptions.Instance;
		}
		
		
		internal void AttachExtensions()
		{
			if (extensions != null) {
				foreach (var extension in extensions)
					extension.Attach(this);
			}
			
			// If we have any registered ITextEditorOptions service now, use it, otherwise global options
			options = this.GetService<ITextEditorOptions>() ?? CodeEditorOptions.Instance;
		}
		
		public override ITextEditorOptions Options {
			get { return options; }
		}
		
		internal sealed class OptionControlledIndentationStrategy : IndentationStrategyAdapter
		{
			readonly ITextEditor editor;

			public OptionControlledIndentationStrategy(ITextEditor editor, IFormattingStrategy formattingStrategy)
				: base(editor, formattingStrategy)
			{
				this.editor = editor;
			}

			/// <summary>The line break that is typed now is inside a string: the blanks after it belong to the string.</summary>
			internal bool BreaksString { get; set; }

			public override void IndentLine(ICSharpCode.AvalonEdit.Document.TextDocument document, ICSharpCode.AvalonEdit.Document.DocumentLine line)
			{
				// Taken out first: the caret stands before them, and would stay before an indentation that replaces them.
				string blanks = document.GetText(TextUtilities.GetWhitespaceAfter(document, line.Offset));
				document.Remove(line.Offset, blanks.Length);
				if (CodeEditorOptions.Instance.UseSmartIndentation)
					base.IndentLine(document, line);
				else
					new DefaultIndentationStrategy().IndentLine(document, line);
				// Behind the caret, which stands after the indentation.
				if (BreaksString)
					document.Insert(TextUtilities.GetWhitespaceAfter(document, line.Offset).EndOffset, blanks, AnchorMovementType.BeforeInsertion);
				BreaksString = false;
			}
			
			// Called only when smart indentation is explicitly requested by the user (Ctrl+I), so it works even when the option is off.
			public override void IndentLines(ICSharpCode.AvalonEdit.Document.TextDocument document, int beginLine, int endLine)
				=> DocumentFormatter.IndentLines(editor, beginLine, endLine);
		}
		
		public override IEnumerable<ISnippetCompletionItem> GetSnippets()
		{
			CodeSnippetGroup g = SnippetManager.Instance.FindGroup(Path.GetExtension(this.FileName));
			if (g != null) {
				return g.Snippets.Select(s => s.CreateCompletionItem(this));
			} else {
				return base.GetSnippets();
			}
		}
		
		public override IList<ICSharpCode.SharpDevelop.Refactoring.IContextActionProvider> ContextActionProviders {
			get { return ((CodeEditorView)TextEditor).ContextActionProviders; }
		}
	}
}
