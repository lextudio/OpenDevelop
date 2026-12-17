using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.Translations;

/// <summary>What is wrong with a translation. The first three make a program fail or show garbage.</summary>
public enum TranslationProblemKind
{
	/// <summary>The text was saved in a code page without its characters: question marks or U+FFFD are left.</summary>
	Damaged,
	/// <summary>A brace without its partner, such as <c>{0]</c>, which string.Format refuses.</summary>
	BrokenPlaceholder,
	/// <summary>A placeholder the source does not have; string.Format throws for a number the caller does not pass.</summary>
	UnknownPlaceholder,
	MissingPlaceholder,
	MissingAccessKey,
	ExtraAccessKey,
	/// <summary>White space at the start or the end that only one of the texts has.</summary>
	Whitespace,
	/// <summary>An ellipsis or a colon at the end that only one of the texts has.</summary>
	Ending,
	/// <summary>The source was changed after the translation was made or confirmed (see <see cref="TranslationReviews"/>).</summary>
	SourceChanged,
	/// <summary>A term is not translated as the <see cref="TranslationGlossary"/> says.</summary>
	Terminology,
	/// <summary>Other entries with the same source are translated differently, and more often.</summary>
	Inconsistent
}

/// <summary>One problem of a translation; <see cref="Detail"/> names the placeholders it is about, or is empty.</summary>
public sealed record TranslationProblem(TranslationProblemKind Kind, string Detail = "")
{
	/// <summary>Whether the translation must not be shipped, not only looked at.</summary>
	public bool IsError => Kind is TranslationProblemKind.Damaged or TranslationProblemKind.BrokenPlaceholder or TranslationProblemKind.UnknownPlaceholder;
}

/// <summary>
/// Compares a .NET resource string with its translation by form alone, without knowing either language: the placeholders of
/// string.Format (<c>{0}</c>) and StringParser (<c>${Name}</c>), the access key (<c>&amp;</c>) and how the texts begin and end.
/// </summary>
public static class TranslationChecker
{
	static readonly Regex Numbered = new Regex(@"\{(?<name>\d+)(?:,\s*-?\d+\s*)?(?::[^{}]*)?\}", RegexOptions.Compiled);
	static readonly Regex Named = new Regex(@"\$\{[^{}]+\}", RegexOptions.Compiled);
	static readonly Regex AccessKey = new Regex(@"&[^\s&]", RegexOptions.Compiled);

	public static IReadOnlyList<TranslationProblem> Check(string source, string translation)
	{
		var problems = new List<TranslationProblem>();
		if (source.Length == 0 || translation.Length == 0) return problems;

		if (translation.Contains('�') || translation.Contains("???", StringComparison.Ordinal) && !source.Contains("???", StringComparison.Ordinal))
			problems.Add(new TranslationProblem(TranslationProblemKind.Damaged));

		var expected = Placeholders(source);
		var actual = Placeholders(translation);
		// Only a source that is formatted: a brace may be ordinary text anywhere else.
		if (expected.Any(p => p[0] == '{') && !HasMatchingBraces(translation))
			problems.Add(new TranslationProblem(TranslationProblemKind.BrokenPlaceholder));
		// A reference to another string resource stands for itself: no caller has to supply it.
		Report(TranslationProblemKind.UnknownPlaceholder, actual.Except(expected).Where(p => !p.StartsWith("${res:", StringComparison.Ordinal)));
		Report(TranslationProblemKind.MissingPlaceholder, expected.Except(actual));

		bool sourceKey = HasAccessKey(source), translationKey = HasAccessKey(translation);
		if (sourceKey && !translationKey) problems.Add(new TranslationProblem(TranslationProblemKind.MissingAccessKey));
		else if (translationKey && !sourceKey) problems.Add(new TranslationProblem(TranslationProblemKind.ExtraAccessKey));

		if (char.IsWhiteSpace(source[0]) != char.IsWhiteSpace(translation[0]) || char.IsWhiteSpace(source[^1]) != char.IsWhiteSpace(translation[^1]))
			problems.Add(new TranslationProblem(TranslationProblemKind.Whitespace));
		if (Ending(source) != Ending(translation))
			problems.Add(new TranslationProblem(TranslationProblemKind.Ending));
		return problems;

		void Report(TranslationProblemKind kind, IEnumerable<string> placeholders)
		{
			var names = string.Join(" ", placeholders);
			if (names.Length > 0) problems.Add(new TranslationProblem(kind, names));
		}
	}

	/// <summary>Whether the translation is the source's own text, which may be meant (a product name) or forgotten. A text
	/// without letters, such as "{0}:", has nothing to translate.</summary>
	public static bool IsSameAsSource(string source, string translation)
		=> source == translation && Named.Replace(Numbered.Replace(source, ""), "").Any(char.IsLetter);

	/// <summary>The distinct placeholders, without alignment and format: <c>{0:N2}</c> is <c>{0}</c>.</summary>
	static List<string> Placeholders(string text)
	{
		var unescaped = WithoutEscapes(text);
		return Named.Matches(unescaped).Select(m => m.Value)
			.Concat(Numbered.Matches(Named.Replace(unescaped, "")).Select(m => "{" + m.Groups["name"].Value + "}"))
			.Distinct(StringComparer.Ordinal).ToList();
	}

	static bool HasMatchingBraces(string text)
		=> Numbered.Replace(Named.Replace(WithoutEscapes(text), ""), "").IndexOfAny(new[] { '{', '}' }) < 0;

	// "{{" and "}}" are literal braces for string.Format.
	static string WithoutEscapes(string text) => text.Replace("{{", "").Replace("}}", "");

	// "&&" is a literal ampersand.
	static bool HasAccessKey(string text) => AccessKey.IsMatch(text.Replace("&&", ""));

	static char Ending(string text)
	{
		text = text.TrimEnd();
		// The access key may follow the text, as in "打开(&O)...", or stand behind its ending, as in "名称:(&N)".
		text = Regex.Replace(text, @"\s*[(（]&\w[)）]$", "").TrimEnd();
		return text.EndsWith("...", StringComparison.Ordinal) || text.EndsWith('…') ? '…'
			: text.EndsWith(':') || text.EndsWith('：') ? ':' : '\0';
	}
}
