// Copyright (c) LeXtudio. Licensed under the MIT license.

using FSharpBinding;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;

using Xunit;

namespace OpenDevelop.Base.Tests;

public class FSharpIndentationTests
{
	[Theory]
	[InlineData("let f x =", true)]
	[InlineData("    | Circle r ->", true)]
	[InlineData("if a then", true)]
	[InlineData("for x in xs do // all", true)]
	[InlineData("let xs = [", true)]
	[InlineData("let xs = [|", true)]
	[InlineData("let f x = \"// no comment\" =", true)]
	[InlineData("let f x = x", false)]
	[InlineData("a <=", false)]
	[InlineData("undo", false)]
	[InlineData("x.``do``", false)]
	[InlineData("// let f x =", false)]
	[InlineData("a ||", false)]
	[InlineData("", false)]
	public void ALineOpensABlock(string line, bool expected)
		=> Assert.Equal(expected, FSharpFormattingStrategy.OpensBlock(line));

	[UITheory]
	[InlineData("    let f x =\n", "    let f x =\n        ")]
	[InlineData("    let f x = x\n", "    let f x = x\n    ")]
	public void TheNextLineIsIndented(string text, string expected)
	{
		var editor = new AvalonEditTextEditorAdapter(new TextEditor {
			Document = new TextDocument(text),
			Options = { ConvertTabsToSpaces = true, IndentationSize = 4 }
		});
		new FSharpFormattingStrategy().IndentLine(editor, editor.Document.GetLineByNumber(2));
		Assert.Equal(expected, editor.Document.Text);
	}
}
