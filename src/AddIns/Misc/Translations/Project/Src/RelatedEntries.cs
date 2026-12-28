using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using LeXtudio.Translation;

namespace ICSharpCode.Translations;

/// <summary>Why an entry says something about the translation of another one, the most telling reason first.</summary>
public enum EntryRelation
{
	/// <summary>The same text, but for its access key and the punctuation at its end.</summary>
	SameText,
	/// <summary>Most of its words are the same.</summary>
	SimilarText,
	/// <summary>It has the same term.</summary>
	SameTerm,
	/// <summary>It belongs to the same dialog, page or menu, as its name says.</summary>
	Nearby
}

/// <summary>An entry with the reason why it is related; <paramref name="Term"/> is the word of <see cref="EntryRelation.SameTerm"/>.</summary>
public sealed record RelatedEntry(TranslatorRow Row, EntryRelation Relation, string Term = "");

/// <summary>Entries with the same text and the same translation, as one card of the diagram.</summary>
/// <param name="Row">The first of them.</param>
/// <param name="Differs">Whether the text is the one in the middle, but translated in another way.</param>
public sealed record RelatedCard(TranslatorRow Row, int Count, bool Differs);

/// <summary>A branch of the diagram: the entries that are related for one reason, and by one term.</summary>
public sealed record RelatedBranch(EntryRelation Relation, string Term, IReadOnlyList<RelatedCard> Cards)
{
	/// <summary>The branches of an entry, in the order of the list.</summary>
	public static IReadOnlyList<RelatedBranch> Of(TranslatorRow entry, IEnumerable<RelatedEntry> related)
		=> related.GroupBy(r => (r.Relation, r.Term)).Select(g => new RelatedBranch(g.Key.Relation, g.Key.Term,
			g.GroupBy(r => (Text(r.Row.Source), Text(r.Row.Translation))).Select(same => new RelatedCard(same.First().Row, same.Count(),
				g.Key.Relation == EntryRelation.SameText && entry.Translation.Length > 0 && same.Key.Item2 != Text(entry.Translation)))
			// What differs must not be out of sight.
			.OrderByDescending(c => c.Differs).ToList())).ToList();

	static string Text(string text) => RelatedEntries.WithoutAccessKey(text).Trim().TrimEnd('.', '\u2026', ':', '\uFF1A').ToLowerInvariant();
}

/// <summary>
/// Finds the entries whose translations help to judge that of another one, so that a translator need not look for them. An entry
/// is listed once, for its most telling reason, and checked translations before the others.
/// </summary>
public sealed class RelatedEntries
{
	const int MaxOfText = 15, MaxOfTerms = 15, MaxNearby = 8;

	static readonly Regex AccessKey = new(@"\s*[(（]&\w[)）]|&(?=[^&\s])", RegexOptions.Compiled);
	static readonly Regex Word = new(@"[\p{L}\p{Nd}]*\p{L}[\p{L}\p{Nd}]*", RegexOptions.Compiled);

	readonly IReadOnlyList<TranslatorRow> rows;
	readonly Dictionary<TranslatorRow, string[]> words;
	readonly Dictionary<string, TranslatorRow[]> groups;

	public RelatedEntries(IReadOnlyList<TranslatorRow> rows)
	{
		this.rows = rows.Where(r => r.State != TranslationState.Obsolete).ToList();
		words = this.rows.ToDictionary(r => r, r => Word.Matches(WithoutAccessKey(r.Source)).Select(m => m.Value.ToLowerInvariant()).ToArray());
		groups = this.rows.GroupBy(GroupOf).ToDictionary(g => g.Key, g => g.ToArray());
	}

	/// <summary>A text without its access key: "Save &As" is "Save As", and "保存(&S)" is "保存".</summary>
	internal static string WithoutAccessKey(string text) => AccessKey.Replace(text, "");

	static readonly Regex Placeholder = new(@"\$\{[^{}]+\}|\{\d+[^{}]*\}", RegexOptions.Compiled);

	/// <summary>The parts of a text that the program replaces, each one once.</summary>
	internal static IReadOnlyList<string> PlaceholdersOf(string text) => Placeholder.Matches(text.Replace("{{", "").Replace("}}", "")).Select(m => m.Value).Distinct().ToList();

	internal static IReadOnlyList<string> WordsOf(string text) => Word.Matches(WithoutAccessKey(text)).Select(m => m.Value).ToList();

	/// <summary>The words of a text that the other one has too.</summary>
	internal static IReadOnlyList<string> CommonWords(string text, string other) => WordsOf(text).Intersect(WordsOf(other), StringComparer.OrdinalIgnoreCase).ToList();

	internal static IEnumerable<(int Start, int Length)> WordsAt(string text, Func<string, bool> matches) => Word.Matches(text).Where(m => matches(m.Value)).Select(m => (m.Index, m.Length));

	/// <summary>The part of the names that an entry has in common with those beside it, or the file when there is none.</summary>
	internal static string AreaOf(TranslatorRow row) => row.Context.LastIndexOf('.') is > 0 and var end ? row.Context.Substring(0, end) : row.File.Name;

	/// <summary>The entries related to one, grouped by the reason.</summary>
	public IReadOnlyList<RelatedEntry> Of(TranslatorRow entry)
	{
		if (!words.TryGetValue(entry, out var own)) return [];
		var found = new List<RelatedEntry>();
		var taken = new HashSet<TranslatorRow> { entry };

		if (own.Length > 0) {
			Add(MaxOfText, rows.Where(r => own.AsSpan().SequenceEqual(words[r])).Select(r => new RelatedEntry(r, EntryRelation.SameText)), r => 0);
			Add(MaxOfText - found.Count, rows.Select(r => (Row: r, Likeness: Likeness(own, words[r]))).Where(r => r.Likeness >= 0.6).OrderByDescending(r => r.Likeness)
				.Select(r => new RelatedEntry(r.Row, EntryRelation.SimilarText)), null);
		}
		// One term must not leave no room for the next.
		var terms = entry.Terms.Where(t => t.ConceptId.Length > 0).DistinctBy(t => t.ConceptId).ToList();
		foreach (var term in terms)
			Add(Math.Max(3, MaxOfTerms / terms.Count), rows.Where(r => r.Terms.Any(t => t.ConceptId == term.ConceptId)).Select(r => new RelatedEntry(r, EntryRelation.SameTerm, term.Source)), r => r.Source.Length);

		var group = groups[GroupOf(entry)];
		int at = Array.IndexOf(group, entry);
		var near = group.Select((r, i) => (Row: r, At: i)).Where(r => !taken.Contains(r.Row)).OrderBy(r => Math.Abs(r.At - at)).Take(MaxNearby).OrderBy(r => r.At);
		Add(MaxNearby, near.Select(r => new RelatedEntry(r.Row, EntryRelation.Nearby)), null);
		return found;

		void Add(int count, IEnumerable<RelatedEntry> entries, Func<TranslatorRow, int>? order)
		{
			entries = entries.Where(e => !taken.Contains(e.Row) && (e.Row.Translation.Length > 0 || e.Relation == EntryRelation.Nearby));
			if (order != null) entries = entries.OrderByDescending(e => e.Row.Level).ThenBy(e => order(e.Row));
			foreach (var related in entries.Take(Math.Max(0, count)).ToList()) {
				taken.Add(related.Row);
				found.Add(related);
			}
		}
	}

	/// <summary>The share of the words that two texts have in common; none for a single word.</summary>
	static double Likeness(string[] one, string[] other)
	{
		if (one.Length < 2 || other.Length < 2 || Math.Abs(one.Length - other.Length) > Math.Max(one.Length, other.Length) / 2) return 0;
		var set = one.ToHashSet(StringComparer.Ordinal);
		int all = set.Count, common = 0;
		foreach (var word in other.Distinct(StringComparer.Ordinal)) {
			if (set.Contains(word)) common++; else all++;
		}
		return (double)common / all;
	}

	// "Dialog.Options.General.TabSize" is beside "Dialog.Options.General.Indent".
	static string GroupOf(TranslatorRow row) => row.File.Name + "\n" + AreaOf(row);
}
