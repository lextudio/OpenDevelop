using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.Translations;

/// <summary>A term of the source language with the translations it may have and those it must not have.</summary>
public sealed record GlossaryTerm(string Source, IReadOnlyList<string> Translations, IReadOnlyList<string> Avoided)
{
	/// <summary>The concept of the <see cref="Termbase"/> it comes from, or "".</summary>
	public string ConceptId { get; init; } = "";
	/// <summary>The translations to propose: those without the word forms.</summary>
	public IReadOnlyList<string> Suggested { get; init; } = Translations;
}

/// <summary>A part of a text that is a term of the <see cref="Termbase"/>, or code when it has no concept.</summary>
public sealed record TextMark(int Start, int Length, string ConceptId);

/// <summary>
/// The terms of one language, in a text file beside its culture resource file (<c>Form1.fr.resx.glossary</c>). A line is
/// <c>source = translation | another ! avoided | avoided</c>, where either side of the "!" may be left out; a line that starts
/// with "#" is a comment.
/// </summary>
public sealed class TranslationGlossary
{
	public const string FileExtension = ".glossary";

	/// <summary>The text of a new glossary.</summary>
	public const string Template = """
		# Terms the Translator checks. One per line:
		#   source = translation | another translation ! avoided | also avoided
		# Either side of "!" may be left out. A source term matches whole words in any letter case, also with a plural "s".
		# A translation matches any part of the text, so for a language that inflects its words the stem is enough.

		""";

	internal static readonly Regex Placeholder = new Regex(@"\$\{[^{}]*\}|\{\d+[^{}]*\}", RegexOptions.Compiled);

	// What a text has of code: an address, a single word in quotation marks, an option, names joined with "." and the like, and a line of code.
	static readonly Regex Code = new Regex("""
		https?://\S+
		| (?<=['"`‘“«]) [^\s'"`’”»]+ (?=['"`’”»])
		| (?<![\w-]) --?[A-Za-z][\w-]*
		| [\#@.<]?\w+ (?: (?: [./\\_:=<>] | :: )+ \w+ )+
		| (?<!\w) [\#@.<]\w+
		| (?m: ^[^\n]*[;{}=][^\n]*$ )
		""", RegexOptions.Compiled | RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant);

	readonly List<GlossaryTerm> terms = new();

	/// <summary>The terms, longest source first: "Project item" is looked for before "Project".</summary>
	public IReadOnlyList<GlossaryTerm> Terms => terms;
	/// <summary>The 1-based numbers of the lines that are no term.</summary>
	public IReadOnlyList<int> InvalidLines { get; }

	public TranslationGlossary(string text = "")
	{
		var invalid = new List<int>();
		var bySource = new Dictionary<string, GlossaryTerm>(StringComparer.OrdinalIgnoreCase);
		var lines = text.Replace("\r", "").Split('\n');
		for (var i = 0; i < lines.Length; i++) {
			var line = lines[i].Trim();
			if (line.Length == 0 || line[0] == '#') continue;
			var equals = line.IndexOf('=');
			var sides = equals < 0 ? Array.Empty<string>() : line.Substring(equals + 1).Split('!');
			var source = equals < 0 ? "" : line.Substring(0, equals).Trim();
			var translations = sides.Length > 0 ? Words(sides[0]) : Array.Empty<string>();
			var avoided = sides.Length > 1 ? Words(sides[1]) : Array.Empty<string>();
			if (source.Length == 0 || sides.Length > 2 || translations.Length + avoided.Length == 0) invalid.Add(i + 1);
			else bySource[source] = new GlossaryTerm(source, translations, avoided);
		}
		terms.AddRange(bySource.Values.OrderByDescending(t => t.Source.Length).ThenBy(t => t.Source, StringComparer.Ordinal));
		InvalidLines = invalid;

		static string[] Words(string side) => side.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
	}

	/// <summary>The terms of a <see cref="Termbase"/> in one language.</summary>
	public TranslationGlossary(IEnumerable<GlossaryTerm> terms)
	{
		this.terms.AddRange(terms.OrderByDescending(t => t.Source.Length).ThenBy(t => t.Source, StringComparer.Ordinal));
		InvalidLines = Array.Empty<int>();
	}

	/// <summary>These terms and those of a file's own glossary, which count for the file where both have a term.</summary>
	public TranslationGlossary With(TranslationGlossary own)
		=> own.terms.Count == 0 ? this : new TranslationGlossary(own.terms.Concat(terms.Where(t => !own.terms.Any(o => string.Equals(o.Source, t.Source, StringComparison.OrdinalIgnoreCase)))));

	/// <summary>The terms of the source that the translation does not follow.</summary>
	public IEnumerable<TranslationProblem> Check(string source, string translation)
	{
		if (terms.Count == 0 || translation.Length == 0) yield break;
		source = PlainText(source);
		translation = PlainText(translation);
		// Code stays as it is: the "Console" of Console.WriteLine is no word to translate where the translation has the same code.
		if (source != translation) source = Code.Replace(source, code => translation.Contains(code.Value, StringComparison.Ordinal) ? "\n" : code.Value);
		foreach (var term in terms) {
			if (!TakeTerm(ref source, term.Source)) continue;
			// An avoided word may be a part of a right one.
			var rest = term.Translations.OrderByDescending(t => t.Length).Aggregate(translation, (text, t) => text.Replace(t, "\n", StringComparison.OrdinalIgnoreCase));
			var wrong = term.Avoided.FirstOrDefault(a => rest.Contains(a, StringComparison.OrdinalIgnoreCase));
			if (wrong == null && (term.Translations.Count == 0 || rest != translation)) continue;
			var right = string.Join(" | ", term.Suggested);
			yield return new TranslationProblem(TranslationProblemKind.Terminology,
				(wrong ?? term.Source) + (right.Length > 0 ? " → " + right : ""));
		}
	}

	/// <summary>The terms that occur in any of the texts.</summary>
	public IReadOnlyList<GlossaryTerm> TermsIn(IEnumerable<string> sources)
	{
		var rest = sources.Select(PlainText).ToArray();
		return terms.Where(term => {
			bool found = false;
			for (int i = 0; i < rest.Length; i++) found |= TakeTerm(ref rest[i], term.Source);
			return found;
		}).ToList();
	}

	/// <summary>
	/// The terms, placeholders and code of a text and its translation, in the order of their places. Code is what the translation
	/// has unchanged; a term in the translation is a translation of one in the source.
	/// </summary>
	public (IReadOnlyList<TextMark> Source, IReadOnlyList<TextMark> Translation) MarksOf(string source, string translation)
	{
		var (sourceText, sourcePlaces) = WithoutAccessKeyPlaces(source);
		var (targetText, targetPlaces) = WithoutAccessKeyPlaces(translation);
		List<TextMark> inSource = new(), inTarget = new();
		foreach (Match match in Placeholder.Matches(sourceText)) Take(inSource, ref sourceText, sourcePlaces, match.Index, match.Length, "");
		foreach (Match match in Placeholder.Matches(targetText)) Take(inTarget, ref targetText, targetPlaces, match.Index, match.Length, "");
		if (source != translation) {
			foreach (Match match in Code.Matches(sourceText)) {
				// Blanks are the placeholders taken above.
				var start = match.Index;
				var code = match.Value.Trim(' ');
				if (code.Length == 0 || code.Contains('\n')) continue;
				start += match.Value.IndexOf(code, StringComparison.Ordinal);
				var at = targetText.IndexOf(code, StringComparison.Ordinal);
				if (at < 0) continue;
				Take(inSource, ref sourceText, sourcePlaces, start, code.Length, "");
				Take(inTarget, ref targetText, targetPlaces, at, code.Length, "");
			}
		}
		foreach (var term in terms.Where(t => t.ConceptId.Length > 0)) {
			for (var start = 0; FindTerm(sourceText, term.Source, start) is { } found; start = found.End) {
				Take(inSource, ref sourceText, sourcePlaces, found.Start, found.End - found.Start, term.ConceptId);
				foreach (var word in term.Translations.OrderByDescending(t => t.Length)) {
					var at = targetText.IndexOf(word, StringComparison.OrdinalIgnoreCase);
					if (at < 0) continue;
					Take(inTarget, ref targetText, targetPlaces, at, word.Length, term.ConceptId);
					break;
				}
			}
		}
		return (inSource.OrderBy(m => m.Start).ToList(), inTarget.OrderBy(m => m.Start).ToList());

		static void Take(List<TextMark> marks, ref string text, List<int> places, int start, int length, string concept)
		{
			var first = places[start];
			marks.Add(new TextMark(first, places[start + length - 1] + 1 - first, concept));
			text = text.Substring(0, start) + new string(' ', length) + text.Substring(start + length);
		}
	}

	/// <summary><see cref="WithoutAccessKey"/>, untrimmed, with the place in the original of each character.</summary>
	static (string Text, List<int> Places) WithoutAccessKeyPlaces(string text)
	{
		var result = new System.Text.StringBuilder();
		var places = new List<int>();
		var next = 0;
		foreach (Match match in AccessKey.Matches(text)) {
			Copy(next, match.Index);
			if (match.Groups["literal"].Length > 0) Copy(match.Index + 1, match.Index + 2);
			next = match.Index + match.Length;
		}
		Copy(next, text.Length);
		return (result.ToString(), places);

		void Copy(int from, int to)
		{
			for (; from < to; from++) {
				result.Append(text[from]);
				places.Add(from);
			}
		}
	}

	/// <summary>A text without its placeholders and access key, so that "Ge&amp;neral" and "常规(&amp;G)" are compared as words.</summary>
	internal static string PlainText(string text) => Placeholder.Replace(WithoutAccessKey(text), "\n");

	internal static string WithoutAccessKey(string text)
		=> AccessKey.Replace(text, "${literal}").Trim();
	static readonly Regex AccessKey = new Regex(@"\s*[(（]&\w[)）]|&(?<literal>&?)", RegexOptions.Compiled);

	/// <summary>Finds the term as whole words and blanks every place, so that a shorter term in it does not count.</summary>
	static bool TakeTerm(ref string text, string term)
	{
		var found = false;
		for (var start = 0; FindTerm(text, term, start) is { } place; start = place.Start) {
			text = text.Substring(0, place.Start) + "\n" + text.Substring(place.End);
			found = true;
		}
		return found;
	}

	static (int Start, int End)? FindTerm(string text, string term, int start)
	{
		for (; (start = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase)) >= 0; start++) {
			var end = start + term.Length;
			if (end < text.Length && text[end] is ('s' or 'S')) end++;
			if ((start == 0 || !char.IsLetterOrDigit(text[start - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end]))) return (start, end);
		}
		return null;
	}
}
