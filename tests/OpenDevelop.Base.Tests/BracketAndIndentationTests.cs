using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.SharpDevelop.Editor.CodeCompletion;
using ICSharpCode.SharpDevelop.Editor.Commands;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class BracketAndIndentationTests
{
	/// <summary>Marks the text between two '#' as a comment, whatever the language.</summary>
	sealed class Kinds(IDocument document) : ITextKindService
	{
		public bool IsPlainText(int offset) => IsStringOrComment(offset) == true;
		public bool? IsStringOrComment(int offset) => document.GetText(0, offset).Count(c => c == '#') % 2 == 1;
	}

	/// <summary>'|' is the caret and '^' the bracket it belongs to.</summary>
	[Theory]
	[InlineData("a(|b(c)^)")]
	[InlineData("a^(b(c))|")]
	[InlineData("{|\n\tx[0]\n^}")]
	[InlineData("^{\n\tx[0]\n}|")]
	[InlineData("(|\")\" ')' ^)")]
	[InlineData("^(\"(\" '(' )|")]
	[InlineData("f(|#)# ^)")]
	[InlineData("(#(|a^)#)")]
	[InlineData("(|a]")]
	[InlineData("a|(b)")]
	[InlineData("#(|\n)# )")]
	[InlineData("|(a)")]
	public void ABracketHasItsPartner(string marked)
	{
		int caret = marked.Replace("^", "").IndexOf('|'), partner = marked.Replace("|", "").IndexOf('^');
		var document = new TextDocument(marked.Replace("|", "").Replace("^", ""));
		if (marked.Contains('#'))
			((System.ComponentModel.Design.IServiceContainer)document.ServiceProvider).AddService(typeof(ITextKindService), new Kinds(document));

		var result = DefaultBracketSearcher.DefaultInstance.SearchBracket(document, caret);

		if (partner < 0) {
			Assert.Null(result);
			return;
		}
		Assert.Equal((Math.Min(caret - 1, partner), Math.Max(caret - 1, partner)), (result.OpeningBracketOffset, result.ClosingBracketOffset));
	}

	[Fact]
	public void ABraceBelongsToTheLineOfItsDefinition()
	{
		var document = new TextDocument("class A\n// text\n{\n}");
		var result = DefaultBracketSearcher.DefaultInstance.SearchBracket(document, document.TextLength);
		Assert.Equal("class A", document.GetText(result.DefinitionHeaderOffset, result.DefinitionHeaderLength));
	}

	static TextEdit Edit(int line, int column, int endLine, int endColumn, string text)
		=> new(new TextSpan(new TextPosition(line, column), new TextPosition(endLine, endColumn)), text);

	[Fact]
	public void OnlyTheIndentationOfTheLinesIsTaken()
	{
		// The formatter also breaks a line, adds spaces and indents line 4, which is not selected.
		const string text = "{\na=1; b=2;\n\t\tc();\nd();\n}";
		TextEdit[] edits = [Edit(2, 1, 2, 1, "\t"), Edit(2, 2, 2, 2, " "), Edit(2, 5, 2, 6, "\n\t"), Edit(3, 1, 3, 3, "\t"), Edit(4, 1, 4, 1, "\t")];

		Assert.Equal([(2, 1, 2, 1, "\t"), (3, 1, 3, 3, "\t")], DocumentFormatter.GetIndentation(text, edits, 2, 3)
			.Select(e => (e.Span.Start.Line, e.Span.Start.Column, e.Span.End.Line, e.Span.End.Column, e.NewText)));
	}

	[Fact]
	public void AFormatterThatWritesOtherCodeIndentsNothing()
		=> Assert.Empty(DocumentFormatter.GetIndentation("a\nb", [Edit(1, 1, 2, 2, "a\n\t(b)")], 1, 2));

	/// <summary>Reformat says that there is no formatter only where nothing would happen.</summary>
	[Fact]
	public void OnlyALanguageWithItsOwnFormatting_FormatsLines()
	{
		Assert.False(DocumentFormatter.FormatsLines(new DefaultFormattingStrategy()));
		Assert.True(DocumentFormatter.FormatsLines(new FormattingLanguage()));
	}

	sealed class FormattingLanguage : DefaultFormattingStrategy
	{
		public override void FormatLines(ITextEditor textArea) { }
	}
}
