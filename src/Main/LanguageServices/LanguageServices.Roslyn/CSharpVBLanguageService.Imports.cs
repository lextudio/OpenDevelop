#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Text;
using RoslynTextSpan = Microsoft.CodeAnalysis.Text.TextSpan;

namespace ICSharpCode.SharpDevelop.LanguageServices.Roslyn
{
	public sealed partial class CSharpVBLanguageService
	{
		// The compilers' own "unnecessary using directive" and "unused import statement".
		static bool IsUnnecessaryImport(Microsoft.CodeAnalysis.Diagnostic diagnostic) => diagnostic.Id is "CS8019" or "BC50001";

		public async Task<IReadOnlyList<TextEdit>> OrganizeImportsAsync(DocumentId documentId, CancellationToken cancellationToken)
		{
			if (await GetOrLoadDocumentAsync(documentId, cancellationToken) is not { } document)
				return Array.Empty<TextEdit>();

			var text = await document.GetTextAsync(cancellationToken);
			var unnecessary = await GetUnnecessaryImportsAsync(document, cancellationToken);
			var remaining = document.WithText(text.WithChanges(GetRemovals(text, unnecessary)));
			var organized = await Formatter.OrganizeImportsAsync(remaining, cancellationToken);
			return (await organized.GetTextAsync(cancellationToken)).GetTextChanges(text)
				.Select(change => ConvertTextChange(text, change)).ToArray();
		}

		/// <summary>
		/// The imports no target framework of the project needs. None when that cannot be told: with an error in the file, or
		/// with code that is off in this configuration (#if), which may need an import that looks unnecessary.
		/// </summary>
		static async Task<IReadOnlyList<RoslynTextSpan>> GetUnnecessaryImportsAsync(Document document, CancellationToken cancellationToken)
		{
			var solution = document.Project.Solution;
			HashSet<RoslynTextSpan>? common = null;
			foreach (var id in solution.GetDocumentIdsWithFilePath(document.FilePath).DefaultIfEmpty(document.Id)) {
				if (solution.GetDocument(id) is not { } linked || await linked.GetSyntaxRootAsync(cancellationToken) is not { } root
					|| await linked.GetSemanticModelAsync(cancellationToken) is not { } model)
					continue;
				if (root.DescendantTrivia().Any(IsDisabledText))
					return Array.Empty<RoslynTextSpan>();
				var diagnostics = model.GetDiagnostics(cancellationToken: cancellationToken);
				if (diagnostics.Any(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error))
					return Array.Empty<RoslynTextSpan>();
				var spans = diagnostics.Where(IsUnnecessaryImport).Select(d => d.Location.SourceSpan);
				if (common == null)
					common = spans.ToHashSet();
				else
					common.IntersectWith(spans);
			}
			return common == null ? Array.Empty<RoslynTextSpan>() : common.OrderBy(span => span.Start).ToArray();
		}

		// The two languages number their kinds in separate ranges.
		static bool IsDisabledText(SyntaxTrivia trivia)
			=> trivia.RawKind is (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.DisabledTextTrivia
				or (int)Microsoft.CodeAnalysis.VisualBasic.SyntaxKind.DisabledTextTrivia;

		/// <summary>An import goes with its line when it is alone there, and the blank lines behind a removed block of them go
		/// too where nothing is left above. A comment on or above the line stays.</summary>
		static IEnumerable<Microsoft.CodeAnalysis.Text.TextChange> GetRemovals(SourceText text, IReadOnlyList<RoslynTextSpan> imports)
		{
			var removals = new List<RoslynTextSpan>();
			foreach (var import in imports) {
				TextLine first = text.Lines.GetLineFromPosition(import.Start), last = text.Lines.GetLineFromPosition(import.End);
				bool alone = IsBlank(text, first.Start, import.Start) && IsBlank(text, import.End, last.End);
				removals.Add(alone ? RoslynTextSpan.FromBounds(first.Start, last.EndIncludingLineBreak) : import);
			}
			for (int i = 0; i < removals.Count; i++) {
				var removal = removals[i];
				int lineNumber = text.Lines.GetLineFromPosition(removal.End).LineNumber;
				bool endsAtLineStart = removal.End == text.Lines[lineNumber].Start;
				// What is in front of this block of removals: the file's start or a blank line.
				int start = removal.Start;
				for (int j = i; j > 0 && removals[j - 1].End == start; j--)
					start = removals[j - 1].Start;
				int above = text.Lines.GetLineFromPosition(start).LineNumber - 1;
				if (endsAtLineStart && (start == 0 || above >= 0 && IsBlank(text, text.Lines[above].Start, text.Lines[above].End))) {
					int end = removal.End;
					while (end < text.Length && text.Lines.GetLineFromPosition(end) is var line && IsBlank(text, line.Start, line.End))
						end = line.EndIncludingLineBreak;
					removal = RoslynTextSpan.FromBounds(removal.Start, end);
				}
				yield return new Microsoft.CodeAnalysis.Text.TextChange(removal, "");
			}
		}

		static bool IsBlank(SourceText text, int start, int end)
		{
			for (int i = start; i < end; i++)
				if (!char.IsWhiteSpace(text[i]))
					return false;
			return true;
		}
	}
}
