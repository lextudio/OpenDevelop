using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace ICSharpCode.FormsDesigner.Host;

/// <summary>
/// Lays out the source the designer writes without touching the rest of the file. Visual Studio
/// regenerates InitializeComponent's body as a whole, so that body (and only that body) is
/// re-laid out; a member the designer inserts (a field, an event handler) is laid out on its own
/// and placed with the indentation of its siblings. Everything else - the Dispose method and its
/// documentation comment, #region directives, the user's code in the primary file - is kept
/// character for character. Line endings and the indentation unit come from the file itself, so
/// an LF/tab file stays LF/tab instead of becoming CRLF/four spaces.
/// </summary>
static class DesignerSourceLayout
{
	internal const string InitializeComponent = "InitializeComponent";

	sealed record Layout(string Eol, string IndentUnit);

	/// <summary>The edited compilation unit's text, with every InitializeComponent body re-laid out.</summary>
	internal static string ToDesignerSourceText(this SyntaxNode root)
	{
		var layout = LayoutOf(root.ToFullString());
		if (root.Language == LanguageNames.CSharp) {
			var bodies = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
				.Where(method => method.Identifier.ValueText == InitializeComponent && method.Body != null)
				.Select(method => method.Body!).ToArray();
			return root.ReplaceNodes(bodies, (original, _) => FormatBody(original, layout)).ToFullString();
		}
		var methods = root.DescendantNodes().OfType<VbSyntax.MethodBlockSyntax>()
			.Where(method => method.BlockStatement is VbSyntax.MethodStatementSyntax statement
				&& statement.DeclarationKeyword.IsKind(Vb.SyntaxKind.SubKeyword)
				&& statement.Identifier.ValueText == InitializeComponent).ToArray();
		return root.ReplaceNodes(methods, (original, _) => FormatMethod(original, layout)).ToFullString();
	}

	static BlockSyntax FormatBody(BlockSyntax body, Layout layout)
	{
		var normalized = body.WithoutTrivia().NormalizeWhitespace(layout.IndentUnit, layout.Eol);
		return IndentLines(normalized, LineIndent(body.OpenBraceToken))
			.WithLeadingTrivia(body.GetLeadingTrivia())
			.WithTrailingTrivia(body.GetTrailingTrivia());
	}

	/// <summary>A VB method has no body node: lay out the whole block, then put the original
	/// "Private Sub InitializeComponent()" line (its attributes and comments) back.</summary>
	static VbSyntax.MethodBlockSyntax FormatMethod(VbSyntax.MethodBlockSyntax method, Layout layout)
	{
		var indent = LineIndent(((VbSyntax.MethodStatementSyntax)method.BlockStatement).DeclarationKeyword);
		var normalized = method.WithoutTrivia().NormalizeWhitespace(layout.IndentUnit, layout.Eol);
		return ((VbSyntax.MethodBlockSyntax)IndentLines(normalized, indent)
			.WithBlockStatement(method.BlockStatement))
			.WithTrailingTrivia(method.GetTrailingTrivia());
	}

	/// <summary>Appends a designer-generated member to <paramref name="declaration"/>, laid out
	/// with its siblings' indentation. A directive or comment in front of the closing brace (the
	/// designer file's "#endregion") stays in front of the new member, as Visual Studio writes it.</summary>
	internal static ClassDeclarationSyntax AddMember(ClassDeclarationSyntax declaration, MemberDeclarationSyntax member,
		bool blankLineBefore = false)
	{
		var layout = LayoutOf(declaration.SyntaxTree.GetText().ToString());
		var indent = declaration.Members.Count > 0
			? LineIndent(declaration.Members.Last().GetFirstToken())
			: LineIndent(declaration.OpenBraceToken) + layout.IndentUnit;
		var close = declaration.CloseBraceToken;
		var (prefix, tail) = SplitAtLastLineBreak(close.LeadingTrivia);
		var leading = MemberLeadingTrivia(LanguageNames.CSharp, prefix, close.GetPreviousToken(), indent, layout,
			blankLineBefore && declaration.Members.Count > 0);
		var formatted = IndentLines(member.WithoutTrivia().NormalizeWhitespace(layout.IndentUnit, layout.Eol), indent)
			.WithLeadingTrivia(leading).WithTrailingTrivia(SyntaxFactory.EndOfLine(layout.Eol));
		// An event handler has a line for what the user writes.
		if (formatted is MethodDeclarationSyntax { Body: { Statements.Count: 0 } body })
			formatted = formatted.ReplaceToken(body.CloseBraceToken, body.CloseBraceToken.WithLeadingTrivia(EmptyLine(LanguageNames.CSharp, indent, layout)));
		return declaration.AddMembers(formatted).WithCloseBraceToken(close.WithLeadingTrivia(tail));
	}

	/// <summary>The VB counterpart of <see cref="AddMember(ClassDeclarationSyntax, MemberDeclarationSyntax, bool)"/>;
	/// "End Class" plays the closing brace's part.</summary>
	internal static VbSyntax.ClassBlockSyntax AddMember(VbSyntax.ClassBlockSyntax declaration, VbSyntax.StatementSyntax member,
		bool blankLineBefore = false)
	{
		var layout = LayoutOf(declaration.SyntaxTree.GetText().ToString());
		var indent = declaration.Members.Count > 0
			? LineIndent(declaration.Members.Last().GetFirstToken())
			: LineIndent(declaration.ClassStatement.ClassKeyword) + layout.IndentUnit;
		var end = declaration.EndClassStatement;
		var (prefix, tail) = SplitAtLastLineBreak(end.GetLeadingTrivia());
		var leading = MemberLeadingTrivia(LanguageNames.VisualBasic, prefix, end.GetFirstToken().GetPreviousToken(), indent, layout,
			blankLineBefore && declaration.Members.Count > 0);
		var formatted = IndentLines(member.WithoutTrivia().NormalizeWhitespace(layout.IndentUnit, layout.Eol), indent)
			.WithLeadingTrivia(leading).WithTrailingTrivia(Vb.SyntaxFactory.EndOfLine(layout.Eol));
		if (formatted is VbSyntax.MethodBlockSyntax { Statements.Count: 0 } method && method.EndBlockStatement.GetFirstToken() is var last)
			formatted = formatted.ReplaceToken(last, last.WithLeadingTrivia(EmptyLine(LanguageNames.VisualBasic, indent, layout)));
		return declaration.WithMembers(declaration.Members.Add(formatted)).WithEndClassStatement(end.WithLeadingTrivia(tail));
	}

	static SyntaxTrivia[] EmptyLine(string language, string indent, Layout layout)
		=> [Whitespace(language, indent + layout.IndentUnit), EndOfLine(language, layout.Eol), Whitespace(language, indent)];

	static List<SyntaxTrivia> MemberLeadingTrivia(string language, List<SyntaxTrivia> prefix, SyntaxToken previous,
		string indent, Layout layout, bool blankLineBefore)
	{
		var leading = new List<SyntaxTrivia>(prefix);
		if (prefix.Count == 0 && !previous.TrailingTrivia.Any(EndsLine))
			leading.Add(EndOfLine(language, layout.Eol));
		var endsWithBlankLine = leading.Count >= 2 && IsEndOfLine(leading[^1]) && EndsLine(leading[^2])
			|| leading.Count == 1 && IsEndOfLine(leading[0]) && previous.TrailingTrivia.Any(EndsLine);
		if (blankLineBefore && !endsWithBlankLine)
			leading.Add(EndOfLine(language, layout.Eol));
		leading.Add(Whitespace(language, indent));
		return leading;
	}

	/// <summary>Removes a member the designer owns (a component's field). A directive in front of
	/// it - the "#endregion" in front of the first field of a Visual Studio designer file - moves
	/// to the next token instead of leaving the region unbalanced.</summary>
	internal static TRoot RemoveMember<TRoot>(TRoot root, SyntaxNode member) where TRoot : SyntaxNode
	{
		var (prefix, _) = SplitAtLastLineBreak(member.GetLeadingTrivia());
		if (!prefix.Any(trivia => trivia.IsDirective))
			return root.RemoveNode(member, SyntaxRemoveOptions.KeepNoTrivia)!;
		var next = member.GetLastToken().GetNextToken();
		root = root.TrackNodes(member);
		root = root.ReplaceToken(root.FindToken(next.SpanStart), next.WithLeadingTrivia(prefix.Concat(next.LeadingTrivia)));
		return root.RemoveNode(root.GetCurrentNode(member)!, SyntaxRemoveOptions.KeepNoTrivia)!;
	}

	/// <summary>Prefixes every line of <paramref name="node"/> after its first with
	/// <paramref name="indent"/>. NormalizeWhitespace lays a node out as if it started in column
	/// zero; this moves it to where it sits in the file. String literals are left alone.</summary>
	static T IndentLines<T>(T node, string indent) where T : SyntaxNode
	{
		if (indent.Length == 0) return node;
		var language = node.Language;
		var replacements = new Dictionary<SyntaxToken, SyntaxToken>();
		var lineStart = false;
		foreach (var token in node.DescendantTokens()) {
			var atLineStart = lineStart;
			var changed = false;
			var leading = new List<SyntaxTrivia>();
			foreach (var trivia in token.LeadingTrivia) {
				if (atLineStart && !IsEndOfLine(trivia)) {
					atLineStart = false;
					changed = true;
					if (IsWhitespace(trivia)) {
						leading.Add(Whitespace(language, indent + trivia.ToFullString()));
						continue;
					}
					leading.Add(Whitespace(language, indent));
				}
				leading.Add(trivia);
				if (EndsLine(trivia)) atLineStart = true;
			}
			if (atLineStart) {
				leading.Add(Whitespace(language, indent));
				changed = true;
			}
			if (changed) replacements[token] = token.WithLeadingTrivia(leading);
			lineStart = token.TrailingTrivia.Any(EndsLine);
		}
		return node.ReplaceTokens(replacements.Keys, (original, _) => replacements[original]);
	}

	static (List<SyntaxTrivia> Prefix, List<SyntaxTrivia> Tail) SplitAtLastLineBreak(SyntaxTriviaList trivia)
	{
		var list = trivia.ToList();
		var last = list.FindLastIndex(EndsLine);
		return (list.Take(last + 1).ToList(), list.Skip(last + 1).ToList());
	}

	/// <summary>The whitespace in front of the first non-blank character on <paramref name="token"/>'s line.</summary>
	static string LineIndent(SyntaxToken token)
	{
		var text = token.SyntaxTree!.GetText();
		var line = text.Lines.GetLineFromPosition(token.SpanStart);
		var end = line.Start;
		while (end < token.SpanStart && text[end] is ' ' or '\t') end++;
		return text.ToString(TextSpan.FromBounds(line.Start, end));
	}

	static Layout LayoutOf(string text)
	{
		var newline = text.IndexOf('\n');
		var eol = newline > 0 && text[newline - 1] == '\r' ? "\r\n" : newline >= 0 ? "\n" : Environment.NewLine;
		int tabs = 0, spaces = 0, smallest = int.MaxValue;
		foreach (var line in text.Split('\n')) {
			if (line.StartsWith('\t')) { tabs++; continue; }
			var width = line.Length - line.TrimStart(' ').Length;
			// Skip blank lines and the " * " continuation lines of a block comment.
			if (width == 0 || width == line.TrimEnd('\r').Length || line[width] == '*') continue;
			spaces++;
			smallest = Math.Min(smallest, width);
		}
		var unit = tabs > spaces ? "\t" : spaces > 0 ? new string(' ', smallest) : "    ";
		return new Layout(eol, unit);
	}

	static bool IsWhitespace(SyntaxTrivia trivia)
	{
		var text = trivia.ToFullString();
		return text.Length > 0 && text.All(c => c is ' ' or '\t');
	}

	static bool IsEndOfLine(SyntaxTrivia trivia) => trivia.ToFullString() is "\n" or "\r\n" or "\r";

	/// <summary>True for a line break and for trivia that ends with one (a directive, a documentation comment).</summary>
	static bool EndsLine(SyntaxTrivia trivia) => trivia.ToFullString().EndsWith('\n');

	static SyntaxTrivia Whitespace(string language, string text) =>
		language == LanguageNames.CSharp ? SyntaxFactory.Whitespace(text) : Vb.SyntaxFactory.Whitespace(text);

	static SyntaxTrivia EndOfLine(string language, string eol) =>
		language == LanguageNames.CSharp ? SyntaxFactory.EndOfLine(eol) : Vb.SyntaxFactory.EndOfLine(eol);
}
