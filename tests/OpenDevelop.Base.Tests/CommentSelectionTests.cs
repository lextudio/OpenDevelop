// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Reflection;

using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;

using Xunit;

namespace OpenDevelop.Base.Tests;

public class CommentSelectionTests
{
	sealed class Syntax(CommentSyntax syntax) : ICommentSyntaxService
	{
		public CommentSyntax GetCommentSyntax() => syntax;
	}

	static AvalonEditTextEditorAdapter Open(string text, CommentSyntax syntax)
	{
		var editor = new TextEditor { Document = new TextDocument(text) };
		editor.TextArea.TextView.Services.AddService(typeof(ICommentSyntaxService), new Syntax(syntax));
		return new AvalonEditTextEditorAdapter(editor);
	}

	[UITheory]
	[InlineData("a\nb", "//a\n//b")]
	[InlineData("    if (a)\n        b();\n\n    c();", "    //if (a)\n    //    b();\n\n    //c();")]
	[InlineData("//a\nb", "////a\n//b")]
	public void LinesGetACommentAndLoseItAgain(string text, string expected)
	{
		var editor = Open(text, new CommentSyntax("//", "/*", "*/"));
		editor.Select(0, text.Length);
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal(expected, editor.Document.Text);
		editor.Select(0, editor.Document.TextLength);
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal(text, editor.Document.Text);
	}

	[UIFact]
	public void OneUndoTakesTheCommentAwayAndTheSelectionStays()
	{
		var editor = Open("a\nb\nc", new CommentSyntax("//", null, null));
		editor.Select(0, 3);
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal("//a\n//b\nc", editor.Document.Text);
		Assert.Contains("a\n//b", editor.SelectedText);
		((TextDocument)editor.Document).UndoStack.Undo();
		Assert.Equal("a\nb\nc", editor.Document.Text);
	}

	[UIFact]
	public void ALanguageWithBlocksOnlyGetsABlock()
	{
		var editor = Open("color: red;", new CommentSyntax(null, "/*", "*/"));
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal("/*color: red;*/", editor.Document.Text);
	}

	[UITheory]
	[InlineData("  <!--<a/>-->  ", 0, "  <a/>  ")]
	[InlineData("  <!--<a/>-->  ", 15, "  <a/>  ")]
	[InlineData("<!--<a/>--><b/><!--<c/>-->", 26, "<!--<!--<a/>--><b/><!--<c/>-->-->")]
	public void WithoutASelectionTheBlockAroundTheLineIsTakenAwayWhereverTheCaretIs(string line, int caret, string expected)
	{
		var editor = Open("<x>\n" + line + "\n</x>", new CommentSyntax(null, "<!--", "-->"));
		editor.Select(4 + caret, 0);
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal("<x>\n" + expected + "\n</x>", editor.Document.Text);
	}

	[UIFact]
	public void AFileOfAnUnknownLanguageStaysAsItIs()
	{
		var editor = Open("a", null!);
		new DefaultFormattingStrategy().SurroundSelectionWithComment(editor);
		Assert.Equal("a", editor.Document.Text);
	}

	static readonly Type reader = Assembly.Load("ICSharpCode.AvalonEdit.AddIn").GetType("ICSharpCode.AvalonEdit.AddIn.TextMateCommentSyntax", throwOnError: true)!;

	[Theory]
	[InlineData("csharp", "//", "/*")]
	[InlineData("fsharp", "//", "(*")]
	[InlineData("vb", "'", null)]
	[InlineData("typescript", "//", "/*")]
	[InlineData("css", null, "/*")]
	[InlineData("no such language", null, null)]
	public void TheSignsComeFromTheLanguage(string language, string? line, string? block)
	{
		var syntax = (CommentSyntax?)reader.GetMethod("FromBuiltIn", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [language]);
		Assert.Equal(line, syntax?.Line);
		Assert.Equal(block, syntax?.BlockStart);
	}

	[Theory]
	[InlineData("Po", "po", "#", null)]
	[InlineData("IL", "il", "//", "/*")]
	[InlineData("Blueprint", "blueprint", "//", "/*")]
	public void ABundledGrammarBringsItsOwnSigns(string folder, string language, string? line, string? block)
	{
		string directory = Path.Combine(Path.GetDirectoryName(reader.Assembly.Location)!, "Resources", "TextMate", folder);
		var syntax = (CommentSyntax?)reader.GetMethod("FromPackage", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [directory, language]);
		Assert.Equal(line, syntax?.Line);
		Assert.Equal(block, syntax?.BlockStart);
	}
}
