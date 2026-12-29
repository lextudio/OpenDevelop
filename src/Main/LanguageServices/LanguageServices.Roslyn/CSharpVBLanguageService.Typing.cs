#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.DocumentationComments;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Indentation;
using Microsoft.CodeAnalysis.Text;
using CS = Microsoft.CodeAnalysis.CSharp;
using CSS = Microsoft.CodeAnalysis.CSharp.Syntax;
using VB = Microsoft.CodeAnalysis.VisualBasic;
using VBS = Microsoft.CodeAnalysis.VisualBasic.Syntax;
using RoslynDocument = Microsoft.CodeAnalysis.Document;
using RoslynTextChange = Microsoft.CodeAnalysis.Text.TextChange;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	// What the editor adds while the user types. The indentation and the templates of documentation comments come from Roslyn's own
	// (internal) services; the rest of what Visual Studio does here is in its editor and not in Roslyn's packages.
	partial class CSharpVBLanguageService
	{
		/// <summary>Also what the client of an out-of-process service asks for.</summary>
		public const string CompletedCharacters = "\n/'>{:";

		public IReadOnlyCollection<char> TypingCharacters { get; } = CompletedCharacters.ToCharArray();

		public async Task<TypingResult?> CompleteTypingAsync(DocumentId documentId, int offset, char typedCharacter, TypingOptions options, CancellationToken cancellationToken)
		{
			if (!CompletedCharacters.Contains(typedCharacter) || await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document)
				return null;
			var text = await document.GetTextAsync(cancellationToken);
			if (offset <= 0 || offset > text.Length || !CanComplete(text, offset, typedCharacter, document.Project.Language == LanguageNames.CSharp))
				return null;
			return await new Typing(document, text, await ParsedDocument.CreateAsync(document, cancellationToken), offset, options,
				await GetTypingOptionsAsync(document, text, options, cancellationToken), cancellationToken).CompleteAsync(typedCharacter);
		}

		/// <summary>Whether the text alone allows it. Most of these characters are typed for something else, and need no parsing then.</summary>
		static bool CanComplete(SourceText text, int offset, char typed, bool isCSharp)
		{
			var line = text.Lines.GetLineFromPosition(offset);
			if (typed == '\n')
				return line.LineNumber > 0 && string.IsNullOrWhiteSpace(text.ToString(RoslynTextSpan.FromBounds(line.Start, offset)));
			if (text[offset - 1] != typed)
				return false;
			string before = text.ToString(RoslynTextSpan.FromBounds(line.Start, offset)).TrimStart(), comment = isCSharp ? "///" : "'''";
			return typed switch {
				'/' or '\'' => before == comment,
				'>' => before.StartsWith(comment, StringComparison.Ordinal),
				'{' => isCSharp && before == "{",
				_ => isCSharp,
			};
		}

		/// <summary>The options of the document. A file without any indentation yet follows the editor, unless an .editorconfig decides.</summary>
		static async Task<Microsoft.CodeAnalysis.Options.OptionSet> GetTypingOptionsAsync(RoslynDocument document, SourceText text, TypingOptions typing, CancellationToken cancellationToken)
		{
			var options = await GetFormattingOptionsAsync(document, text, cancellationToken);
			if (await document.GetSyntaxTreeAsync(cancellationToken) is not { } tree)
				return options;
			string language = document.Project.Language;
			var config = document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(tree);
			if (!config.TryGetValue("indent_style", out _) && !text.Lines.Any(line => line.Span.Length > 0 && text[line.Start] is ' ' or '\t'))
				options = options.WithChangedOption(FormattingOptions.UseTabs, language, typing.UseTabs);
			if (typing.IndentationSize > 0 && !config.TryGetValue("indent_size", out _) && !config.TryGetValue("tab_width", out _))
				options = options.WithChangedOption(FormattingOptions.IndentationSize, language, typing.IndentationSize)
					.WithChangedOption(FormattingOptions.TabSize, language, typing.IndentationSize);
			return options;
		}

		sealed class Typing(RoslynDocument document, SourceText text, ParsedDocument parsed, int offset, TypingOptions typing,
			Microsoft.CodeAnalysis.Options.OptionSet options, CancellationToken cancellationToken)
		{
			readonly bool isCSharp = document.Project.Language == LanguageNames.CSharp;
			readonly TextLine line = text.Lines.GetLineFromPosition(offset);
			readonly string newLine = options.GetOption(FormattingOptions.NewLine, document.Project.Language);

			SyntaxNode Root => parsed.Root;
			LineFormattingOptions LineFormatting => new() {
				UseTabs = options.GetOption(FormattingOptions.UseTabs, document.Project.Language),
				TabSize = options.GetOption(FormattingOptions.TabSize, document.Project.Language),
				IndentationSize = options.GetOption(FormattingOptions.IndentationSize, document.Project.Language),
				NewLine = newLine,
			};

			public async Task<TypingResult?> CompleteAsync(char typed)
			{
				switch (typed) {
					case '/' or '\'':
						return CompleteDocumentation((service, documentation) => service.GetDocumentationCommentSnippetOnCharacterTyped(parsed, offset, in documentation, cancellationToken));
					case '>':
						return CompleteTag();
					case '{' or ':':
						return await IndentFirstTokenAsync(typed);
					default:
						return await CompleteEnterAsync();
				}
			}

			#region Enter
			async Task<TypingResult?> CompleteEnterAsync()
			{
				var previous = text.Lines[line.LineNumber - 1];
				if (CompleteDocumentation((service, documentation) => service.GetDocumentationCommentSnippetOnEnterTyped(parsed, offset, in documentation, cancellationToken)) is { } comment)
					return comment;
				if (IsInBlockComment(previous.End))
					return ContinueBlockComment(previous);
				if (isCSharp && await SplitStringAsync(previous) is { } split)
					return split;
				// The lines of a verbatim or raw string are its value.
				var token = Root.FindToken(line.Start);
				if (token.SpanStart < line.Start && line.Start < token.Span.End)
					return null;
				if (typing.InsertBlockEnd && CompleteRegion(previous) is { } region)
					return region;
				if ((isCSharp ? await CompleteBraceAsync(previous) : await CompleteBlockAsync(previous)) is { } block)
					return block;

				var changes = new List<RoslynTextChange>();
				// Visual Basic's End If, Else and Next get their place only now that they are finished.
				if (!isCSharp)
					changes.AddRange((await FormatAsync(previous.Span)).Where(change => previous.Span.Contains(change.Span)));
				int content = Content(line);
				string indentation = content < line.End && text[content] is '{' or '}'
					? await GetIndentationOfTokenAsync(line, content)
					: GetIndentation(parsed, line.LineNumber);
				changes.Add(new RoslynTextChange(RoslynTextSpan.FromBounds(line.Start, content), indentation));
				return Result(changes, line.Start + indentation.Length);
			}

			bool IsInBlockComment(int position)
			{
				if (!isCSharp)
					return false;
				var trivia = Root.FindTrivia(position);
				return CS.CSharpExtensions.Kind(trivia) is CS.SyntaxKind.MultiLineCommentTrivia or CS.SyntaxKind.MultiLineDocumentationCommentTrivia
					&& trivia.FullSpan.Start < position && position < trivia.FullSpan.End;
			}

			TypingResult? ContinueBlockComment(TextLine previous)
			{
				string above = previous.ToString(), start = above.TrimStart(), indentation = above[..^start.Length];
				string? prefix = start.StartsWith("/*", StringComparison.Ordinal) ? indentation + " " : start.StartsWith('*') ? indentation : null;
				if (prefix is null)
					return null;
				int content = Content(line);
				// The end of the comment, or a line that has its star already.
				if (content < line.End && text[content] == '*')
					return Result([new(RoslynTextSpan.FromBounds(line.Start, content), prefix)], line.Start + prefix.Length);
				prefix += "* ";
				return Result([new(RoslynTextSpan.FromBounds(line.Start, content), prefix)], line.Start + prefix.Length);
			}

			/// <summary>A string that was broken goes on as a second one.</summary>
			async Task<TypingResult?> SplitStringAsync(TextLine previous)
			{
				int content = Content(line);
				if (previous.Span.Length == 0 || !previous.ToString().Contains('"') || content == line.End)
					return null;
				var whole = document.WithText(text.WithChanges(new RoslynTextChange(RoslynTextSpan.FromBounds(previous.End, content), string.Empty)));
				if (await whole.GetSyntaxRootAsync(cancellationToken) is not { } root)
					return null;
				var token = root.FindToken(previous.End);
				if (token.ContainsDiagnostics || token.Span.Contains(previous.End) == false)
					return null;
				string? quote = null;
				if (token.IsKind(CS.SyntaxKind.StringLiteralToken) && token.SpanStart < previous.End && token.Text.StartsWith('"'))
					quote = "\"";
				else if (token.IsKind(CS.SyntaxKind.InterpolatedStringTextToken) && token.Parent?.Parent is CSS.InterpolatedStringExpressionSyntax interpolated
					&& interpolated.StringStartToken.IsKind(CS.SyntaxKind.InterpolatedStringStartToken) && !interpolated.ContainsDiagnostics)
					quote = "$\"";
				if (quote is null)
					return null;
				var changed = document.WithText(text.WithChanges(
					new RoslynTextChange(new RoslynTextSpan(previous.End, 0), "\" +"), new RoslynTextChange(new RoslynTextSpan(content, 0), quote)));
				string indentation = GetIndentation(await ParsedDocument.CreateAsync(changed, cancellationToken), line.LineNumber);
				return Result([new(new RoslynTextSpan(previous.End, 0), "\" +"), new(RoslynTextSpan.FromBounds(line.Start, content), indentation + quote)],
					line.Start + indentation.Length + quote.Length);
			}

			TypingResult? CompleteRegion(TextLine previous)
			{
				string start = isCSharp ? "#region" : "#Region", end = isCSharp ? "#endregion" : "#End Region";
				if (!StartsWith(previous, start) || Content(line) < line.End)
					return null;
				int open = 0;
				foreach (var other in text.Lines) {
					if (StartsWith(other, start))
						open++;
					else if (StartsWith(other, end))
						open--;
				}
				if (open <= 0)
					return null;
				string indentation = LeadingWhitespace(previous);
				return Result([new(line.Span, indentation + newLine + indentation + end)], line.Start + indentation.Length);
			}

			bool StartsWith(TextLine other, string word)
			{
				int content = Content(other);
				return content + word.Length <= other.End && text[content] == '#' && text.ToString(new RoslynTextSpan(content, word.Length)).Equals(word, StringComparison.OrdinalIgnoreCase);
			}

			async Task<TypingResult?> CompleteBraceAsync(TextLine previous)
			{
				int last = LastOf(previous);
				if (last < 0 || text[last] != '{')
					return null;
				var brace = Root.FindToken(last);
				if (brace.SpanStart != last || !brace.IsKind(CS.SyntaxKind.OpenBraceToken) || brace.Parent is not { } owner || owner is CSS.InterpolationSyntax)
					return null;
				int content = Content(line);
				bool closes = content < line.End && text[content] == '}';
				if (!closes && (content < line.End || !typing.InsertBlockEnd || !owner.AncestorsAndSelf().Any(node => node.ChildTokens().Any(token => token.IsMissing && token.IsKind(CS.SyntaxKind.CloseBraceToken)))))
					return null;
				// A brace at the end of a line closes below the start of what it belongs to.
				var first = owner is CSS.BlockSyntax or CSS.AccessorListSyntax or CSS.InitializerExpressionSyntax && Content(previous) != last && owner.Parent is { } parent ? parent.GetFirstToken() : owner.GetFirstToken();
				string outer = LeadingWhitespace(Content(previous) == last ? previous : text.Lines.GetLineFromPosition(first.SpanStart));
				return await InsertEndAsync(content, outer, closes ? string.Empty : "}");
			}

			async Task<TypingResult?> CompleteBlockAsync(TextLine previous)
			{
				int last = LastOf(previous);
				if (last < 0 || !typing.InsertBlockEnd || Content(line) < line.End)
					return null;
				var token = Root.FindToken(last);
				if (token.Span.End != last + 1)
					return null;
				foreach (var node in token.Parent!.AncestorsAndSelf()) {
					var parts = node.ChildNodes().ToArray();
					if (parts.LastOrDefault() is not { } end || GetBlockEnd(end) is not { } words)
						continue;
					if (parts[0].Span.End != last + 1 || !node.AncestorsAndSelf().Any(block => block.ChildNodes().LastOrDefault() is { IsMissing: true } missing && GetBlockEnd(missing) is not null))
						return null;
					return await InsertEndAsync(line.End, LeadingWhitespace(text.Lines.GetLineFromPosition(parts[0].SpanStart)), words);
				}
				return null;
			}

			static string? GetBlockEnd(SyntaxNode node) => node switch {
				VBS.EndBlockStatementSyntax end => "End " + VB.SyntaxFacts.GetText(VB.VisualBasicExtensions.Kind(end.BlockKeyword)),
				VBS.NextStatementSyntax => "Next",
				VBS.LoopStatementSyntax => "Loop",
				_ => null,
			};

			/// <summary>An empty line for the caret, and below it <paramref name="end"/> with what stands at <paramref name="content"/>.</summary>
			async Task<TypingResult?> InsertEndAsync(int content, string outer, string end)
			{
				var span = RoslynTextSpan.FromBounds(line.Start, content);
				var changed = document.WithText(text.WithChanges(new RoslynTextChange(span, newLine + outer + end)));
				string inner = GetIndentation(await ParsedDocument.CreateAsync(changed, cancellationToken), line.LineNumber);
				return Result([new(span, inner + newLine + outer + end)], line.Start + inner.Length);
			}
			#endregion

			#region Documentation comments
			delegate DocumentationCommentSnippet? SnippetRequest(IDocumentationCommentSnippetService service, DocumentationCommentOptions options);

			TypingResult? CompleteDocumentation(SnippetRequest request)
			{
				if (document.Project.Services.GetService<IDocumentationCommentSnippetService>() is not { } service
					|| request(service, new DocumentationCommentOptions { LineFormatting = LineFormatting }) is not { } snippet)
					return null;
				return Result([new(snippet.SpanToReplace, snippet.SnippetText)], snippet.SpanToReplace.Start + snippet.CaretOffset);
			}

			/// <summary>The end of the tag that was just written in a documentation comment.</summary>
			TypingResult? CompleteTag()
			{
				var token = Root.FindToken(offset - 1, findInsideTrivia: true);
				if (token.Span.End != offset)
					return null;
				string? name = token.Parent switch {
					CSS.XmlElementStartTagSyntax { Parent: CSS.XmlElementSyntax element } start when IsOpen(element.EndTag, start.Name, element.EndTag.Name) => start.Name.ToString(),
					VBS.XmlElementStartTagSyntax { Parent: VBS.XmlElementSyntax element } start when token.IsPartOfStructuredTrivia() && IsOpen(element.EndTag, start.Name, element.EndTag.Name) => start.Name.ToString(),
					_ => null,
				};
				return string.IsNullOrWhiteSpace(name) ? null : Result([new(new RoslynTextSpan(offset, 0), "</" + name.Trim() + ">")], offset);

				static bool IsOpen(SyntaxNode end, SyntaxNode name, SyntaxNode? endName) => end.IsMissing || endName?.ToString().Trim() != name.ToString().Trim();
			}
			#endregion

			#region Indentation
			/// <summary>A brace or a label that begins its line goes where it belongs; until it was typed the line was a statement.</summary>
			async Task<TypingResult?> IndentFirstTokenAsync(char typed)
			{
				int content = Content(line);
				var token = Root.FindToken(offset - 1);
				if (token.Span.End != offset)
					return null;
				bool begins = typed == '{'
					? token.IsKind(CS.SyntaxKind.OpenBraceToken) && token.Parent is not CSS.InterpolationSyntax
					: token.IsKind(CS.SyntaxKind.ColonToken) && token.Parent is CSS.SwitchLabelSyntax or CSS.LabeledStatementSyntax && token.Parent!.GetFirstToken().SpanStart == content;
				if (!begins)
					return null;
				string indentation = await GetIndentationOfTokenAsync(line, content);
				return Result([new(RoslynTextSpan.FromBounds(line.Start, content), indentation)], offset - (content - line.Start) + indentation.Length);
			}

			async Task<IList<RoslynTextChange>> FormatAsync(RoslynTextSpan span)
				=> await Task.Run(() => Formatter.GetFormattedTextChanges(Root, span, document.Project.Solution.Workspace, options, cancellationToken), cancellationToken);

			/// <summary>The white space the formatter puts in front of the first token of a line.</summary>
			async Task<string> GetIndentationOfTokenAsync(TextLine at, int content)
			{
				var before = RoslynTextSpan.FromBounds(at.Start, content);
				var changes = (await FormatAsync(RoslynTextSpan.FromBounds(at.Start, content + 1))).Where(change => before.Contains(change.Span)).ToArray();
				return changes.Length == 0 ? LeadingWhitespace(at) : text.WithChanges(changes).Lines[at.LineNumber].ToString() is var formatted ? formatted[..^formatted.TrimStart().Length] : string.Empty;
			}

			string GetIndentation(ParsedDocument of, int lineNumber)
			{
				var syntax = SyntaxFormattingOptionsProviders.GetDefault(document.Project.Services) with { LineFormatting = LineFormatting };
				return document.Project.Services.GetRequiredService<IIndentationService>().GetIndentation(of, lineNumber, new IndentationOptions(syntax), cancellationToken)
					.GetIndentationString(of.Text, syntax);
			}

			int Content(TextLine of)
			{
				int position = of.Start;
				while (position < of.End && char.IsWhiteSpace(text[position]))
					position++;
				return position;
			}

			/// <summary>The last character of the line that is no white space; -1 in an empty line.</summary>
			int LastOf(TextLine of)
			{
				int position = of.End - 1;
				while (position >= of.Start && char.IsWhiteSpace(text[position]))
					position--;
				return position < of.Start ? -1 : position;
			}

			string LeadingWhitespace(TextLine of) => text.ToString(RoslynTextSpan.FromBounds(of.Start, Content(of)));
			#endregion

			/// <summary>Null when nothing changes. <paramref name="caret"/> counts from the current line as if nothing above it had changed.</summary>
			TypingResult? Result(IEnumerable<RoslynTextChange> changes, int caret)
			{
				var real = changes.Where(change => text.ToString(change.Span) != change.NewText).ToArray();
				if (real.Length == 0)
					return null;
				int moved = real.Where(change => change.Span.End < line.Start).Sum(change => (change.NewText?.Length ?? 0) - change.Span.Length);
				return new TypingResult(real.Select(change => ConvertTextChange(text, change)).ToArray(), caret + moved);
			}
		}
	}
}
