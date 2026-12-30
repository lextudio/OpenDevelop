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

using ICSharpCode.SharpDevelop.Gui;
using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SharpDevelop.Editor.Commands
{
	/// <summary>
	/// Description of IndentSelection
	/// </summary>
	[Contribution]
	public class IndentSelection : MainThreadCommand
	{
		protected override bool ChangesText => true;

		public override CommandConfiguration CommandConfiguration => new("${res:XML.TextAreaContextMenu.Indent}") {
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu.WithPriority(90)],
			ItemId = "Indent",
			EnabledWhen = ActivationConstraint.ClientContext(ShellContextKey.CanIndentLines, "^true$") & ShellExtension.NotDecompiled,
			Shortcut = new CommandShortcut(ModifierKey.Control, "I"),
		};

		/// <summary>
		/// Starts the command
		/// </summary>
		protected override void Run(IClientContext context)
		{
			ITextEditor editor = SD.GetActiveViewContentService<ITextEditor>();
			if (editor == null)
				return;
			
			int beginLine = 1;
			int endLine = editor.Document.LineCount;
			
			if (editor.SelectionLength != 0) {
				beginLine = editor.Document.GetLineByOffset(editor.SelectionStart).LineNumber;
				endLine = editor.Document.GetLineByOffset(editor.SelectionStart + editor.SelectionLength).LineNumber;
			}
			
			DocumentFormatter.IndentLines(editor, beginLine, endLine);
		}
	}
}
