using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.Translations;

/// <summary>Where a catalogue entry stands, as the translator view's State column and filters show it.</summary>
public enum TranslationState { Untranslated, Fuzzy, Translated, Obsolete }

/// <summary>Which rows the translator view lists.</summary>
public enum TranslationFilter
{
	/// <summary>Every live entry (obsolete ones are listed only by <see cref="Obsolete"/>).</summary>
	All,
	/// <summary>Untranslated and fuzzy entries and translations with an error: what a translator still has to do.</summary>
	NeedsWork,
	Untranslated,
	Fuzzy,
	Translated,
	Obsolete,
	/// <summary>Translations <see cref="TranslationChecker"/> finds something wrong with.</summary>
	Problems,
	/// <summary>Translations that repeat the source: a product name, or a text somebody forgot.</summary>
	SameAsSource,
	/// <summary>Translations that no person has checked, where that is known.</summary>
	NotReviewed
}

/// <summary>One row of the translator view over a <see cref="PoEntry"/>. Plural and obsolete entries are shown but not
/// edited here: their forms and their fate are decisions for the source view.</summary>
public sealed class TranslatorRow : INotifyPropertyChanged
{
	readonly TranslatorModel owner;
	internal PoEntry Entry { get; }

	/// <summary>The file the entry is in.</summary>
	public TranslationFile File { get; }
	/// <summary>The entry among those of all files. A resource name may be in more than one.</summary>
	internal string Id => File.Name + "\n" + Entry.Key;
	internal bool SupportsFuzzy => File.Format.SupportsFuzzy;

	IReadOnlyList<GlossaryTerm>? terms;
	/// <summary>The terms of the glossary that the source has.</summary>
	public IReadOnlyList<GlossaryTerm> Terms => terms ??= Entry.Obsolete || !File.Format.ComparesEntries ? Array.Empty<GlossaryTerm>() : owner.GlossaryOf(File).TermsIn(new[] { Entry.MsgId });
	internal void ForgetTerms() => terms = null;

	internal TranslatorRow(TranslatorModel owner, TranslationFile file, PoEntry entry)
	{
		this.owner = owner;
		File = file;
		Entry = entry;
		if (File.Reviews == null || entry.Obsolete || entry.MsgStr.Length == 0 || File.Reviews.Find(Context, entry.MsgStr) is not { } review) return;
		sourceChanged = review.Source != TranslationReviews.Hash(entry.MsgId);
		if (sourceChanged || review.Unconfirmed) entry.Flags.Add("fuzzy");
		if (!sourceChanged) accepted = review.Accepted;
		(Origin, Level, Reviewer, OtherTranslation, note) = (review.Origin, review.Level, review.Reviewer, review.Other, review.Note);
	}

	/// <summary>Who made the translation, as far as an <see cref="XliffFile"/> says.</summary>
	public TranslationOrigin Origin { get; private set; } = TranslationOrigin.Unknown;
	public ReviewLevel Level { get; private set; }
	/// <summary>The translation of the <see cref="XliffFile"/> that was made at the same time as this one in the program file.</summary>
	public string OtherTranslation { get; } = "";
	readonly string note = "";
	/// <summary>The person who checked the translation.</summary>
	public string Reviewer { get; private set; } = "";
	/// <summary>The origin and the review as the view shows them; "" without a translation or where nothing keeps them.</summary>
	public string OriginText => HasOrigin ? owner.DescribeOrigin(Origin) : "";
	public string ReviewText => HasOrigin ? owner.DescribeReview(Level, Reviewer) : "";
	internal bool HasOrigin => File.Reviews is { KeepsOrigins: true } && !Entry.Obsolete && Entry.MsgStr.Length > 0;
	public bool CanMarkReviewed => HasOrigin && !IsReadOnly && (Level != ReviewLevel.Done || Entry.IsFuzzy || sourceChanged);

	/// <summary>Records that the user of the translator read the translation and finds it right.</summary>
	public void MarkReviewed()
	{
		if (!CanMarkReviewed) return;
		Entry.Flags.RemoveAll(f => f == "fuzzy");
		(Level, Reviewer) = (ReviewLevel.Done, owner.UserName);
		Review();
		owner.MarkReviewed();
	}

	// A new text has not been checked by anybody.
	void SetOrigin(TranslationOrigin origin) => (Origin, Level, Reviewer) = (origin, ReviewLevel.None, "");

	const string SameAsSource = nameof(TranslationFilter.SameAsSource);

	IReadOnlyList<TranslationProblem>? checks;
	IReadOnlyList<TranslationProblem>? problems;
	IReadOnlyList<string> accepted = Array.Empty<string>();
	bool sourceChanged;

	public event PropertyChangedEventHandler? PropertyChanged;
	void Notify(params string[] names) { foreach (var name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)); }

	public string Context => Entry.Context ?? "";
	/// <summary>The source text; a plural entry shows both of its forms.</summary>
	public string Source => Entry.MsgIdPlural == null ? Entry.MsgId : Entry.MsgId + " | " + Entry.MsgIdPlural;
	public bool IsPlural => Entry.MsgIdPlural != null;
	public bool IsReadOnly => Entry.Obsolete || IsPlural;
	public string ExtractedComment => string.Join("\n", Entry.ExtractedComments);
	public string References => string.Join("  ", Entry.References);
	/// <summary>The source's own notes and references, one per line, for the translator's Notes column.</summary>
	public string Notes => string.Join("\n", new[] { OtherTranslation.Length == 0 ? "" : owner.DescribeOther(OtherTranslation), note, ExtractedComment, References }.Where(part => part.Length > 0));

	/// <summary>What is wrong with the translation, without what was accepted; nothing for an entry that has none, or that is obsolete.</summary>
	public IReadOnlyList<TranslationProblem> Problems => problems ??= Entry.Obsolete ? Array.Empty<TranslationProblem>()
		: (sourceChanged ? new[] { new TranslationProblem(TranslationProblemKind.SourceChanged) } : Enumerable.Empty<TranslationProblem>())
			.Concat(Checks.Where(p => !accepted.Contains(AcceptedName(p)))).ToList();
	// What the checks say, accepted or not.
	IReadOnlyList<TranslationProblem> Checks => checks ??= owner.Check(this);
	// A term is accepted on its own: another one may be added to the glossary later.
	static string AcceptedName(TranslationProblem problem)
		=> problem.Kind == TranslationProblemKind.Terminology ? problem.Kind + " " + problem.Detail : problem.Kind.ToString();

	/// <summary>Checks the translation again after something it is compared with has changed.</summary>
	internal void Recheck()
	{
		checks = problems = null;
		Notify(nameof(ProblemText), nameof(CanAccept));
	}
	/// <summary>The problems as the view shows them, one per line.</summary>
	public string ProblemText => string.Join("\n", Problems.Select(owner.DescribeProblem));
	/// <summary>Whether the translation repeats the source and nobody accepted that.</summary>
	public bool IsSameAsSource => RepeatsSource && !accepted.Contains(SameAsSource);
	bool RepeatsSource => !Entry.Obsolete && !IsPlural && TranslationChecker.IsSameAsSource(Entry.MsgId, Entry.MsgStr);

	/// <summary>Whether there is something about the translation to accept, or that was accepted.</summary>
	public bool CanAccept => File.Reviews != null && !IsReadOnly && (accepted.Count > 0 || RepeatsSource || Checks.Count > 0);

	/// <summary>Whether the translation is right as it is, whatever the checks say about it. Accepting confirms it too, and
	/// holds until either text changes.</summary>
	public bool IsAccepted
	{
		get => accepted.Count > 0;
		set
		{
			if (value == IsAccepted || !CanAccept) return;
			accepted = !value ? Array.Empty<string>()
				: Checks.Select(AcceptedName).Concat(RepeatsSource ? new[] { SameAsSource } : Array.Empty<string>()).Distinct().ToArray();
			if (value) Entry.Flags.RemoveAll(f => f == "fuzzy");
			Review();
			owner.MarkReviewed();
		}
	}

	/// <summary>Confirms the translation for the source as it is now.</summary>
	internal void Confirm()
	{
		if (File.Reviews == null || IsReadOnly || Entry.MsgStr.Length == 0) return;
		Entry.Flags.RemoveAll(f => f == "fuzzy");
		Review();
	}

	// Records the row's state for the two texts as they are now.
	void Review()
	{
		sourceChanged = false;
		problems = null;
		if (Entry.MsgStr.Length == 0) File.Reviews!.Remove(Context);
		else File.Reviews!.Set(Context, Entry.MsgId, Entry.MsgStr, Entry.IsFuzzy, accepted, Origin, Level, Reviewer);
		NotifyReview();
	}

	void NotifyReview() => Notify(nameof(State), nameof(StateText), nameof(IsFuzzy), nameof(ProblemText), nameof(CanAccept), nameof(IsAccepted), nameof(OriginText), nameof(ReviewText), nameof(CanMarkReviewed));

	/// <summary>The translation. A plural entry shows its forms separated by " | " and cannot be set here. Entering text
	/// in a fuzzy entry confirms it (the fuzzy flag goes), as other PO editors do.</summary>
	public string Translation
	{
		get => IsPlural ? string.Join(" | ", Entry.PluralStrings) : Entry.MsgStr;
		set
		{
			if (IsReadOnly || value == null || value == Entry.MsgStr) return;
			owner.CancelReplacements(); // previewed for the old text
			Entry.MsgStr = value;
			owner.RecheckSameSource(this);
			if (value.Length > 0 || File.Reviews != null) Entry.Flags.Remove("fuzzy");
			Notify(nameof(Translation));
			if (File.Reviews == null) {
				NotifyReview();
			} else {
				accepted = Array.Empty<string>();
				SetOrigin(value.Length == 0 ? TranslationOrigin.Unknown : new TranslationOrigin(owner.UserName));
				Review();
			}
			owner.MarkChanged(File);
		}
	}

	/// <summary>Sets a translation that nobody has read yet: it waits to be confirmed.</summary>
	/// <param name="tool">What made it.</param>
	internal void Suggest(string translation, string tool = "")
	{
		if (IsReadOnly) return;
		owner.CancelReplacements();
		Entry.MsgStr = translation;
		if (File.Format.SupportsFuzzy && !Entry.IsFuzzy) Entry.Flags.Add("fuzzy");
		accepted = Array.Empty<string>();
		SetOrigin(new TranslationOrigin(Tool: tool));
		owner.RecheckSameSource(this);
		Notify(nameof(Translation));
		if (File.Reviews == null) NotifyReview(); else Review();
		owner.MarkChanged(File);
	}

	/// <summary>The translation in the reference language (<see cref="TranslatorModel.SetReference"/>), or "".</summary>
	public string Reference => owner.ReferenceOf(this);
	internal void NotifyReference() => Notify(nameof(Reference));

	string? replacement;
	bool isReplacementSelected;

	/// <summary>The translation after the previewed replacement, or "" without one.</summary>
	public string Replacement => replacement ?? "";
	/// <summary>The problems that the replacement would add, one per line.</summary>
	public string ReplacementProblems { get; private set; } = "";
	/// <summary>Whether <see cref="TranslatorModel.ApplyReplacements"/> replaces this one.</summary>
	public bool IsReplacementSelected
	{
		get => isReplacementSelected;
		set
		{
			if (replacement == null || value == isReplacementSelected) return;
			isReplacementSelected = value;
			Notify(nameof(IsReplacementSelected));
			owner.MarkReplacementSelected();
		}
	}

	/// <summary>Previews a new translation; one that adds a problem is not selected.</summary>
	internal void Propose(string? translation)
	{
		replacement = translation;
		var known = Checks.Select(AcceptedName).ToHashSet(StringComparer.Ordinal);
		ReplacementProblems = translation == null ? "" : string.Join("\n", owner.CheckText(File, Entry.MsgId, translation).Where(p => !known.Contains(AcceptedName(p))).Select(owner.DescribeProblem));
		isReplacementSelected = translation != null && ReplacementProblems.Length == 0;
		Notify(nameof(Replacement), nameof(ReplacementProblems), nameof(IsReplacementSelected));
	}

	/// <summary>Makes the previewed replacement. Nobody read the whole text, so it confirms nothing.</summary>
	internal void Replace()
	{
		var old = Entry.MsgStr;
		Entry.MsgStr = replacement!;
		File.Reviews?.Rewrite(Context, old, Entry.MsgStr);
		accepted = Array.Empty<string>();
		SetOrigin(Origin);
		owner.RecheckSameSource(this);
		Notify(nameof(Translation));
		NotifyReview();
		owner.MarkChanged(File);
	}

	public bool IsFuzzy
	{
		get => Entry.IsFuzzy;
		set
		{
			if (IsReadOnly || !File.Format.SupportsFuzzy || value == Entry.IsFuzzy) return;
			if (File.Reviews != null && Entry.MsgStr.Length == 0) return; // nothing to confirm
			if (value) Entry.Flags.Add("fuzzy"); else Entry.Flags.RemoveAll(f => f == "fuzzy");
			if (File.Reviews == null) {
				NotifyReview();
				owner.MarkChanged(File);
			} else {
				Review();
				owner.MarkReviewed();
			}
		}
	}

	/// <summary>The translator's own comment (the <c>#</c> lines), one line per line.</summary>
	public string TranslatorComment
	{
		get => string.Join("\n", Entry.TranslatorComments);
		set
		{
			if (Entry.Obsolete || !File.Format.SupportsComments || value == null || value == TranslatorComment) return;
			Entry.TranslatorComments.Clear();
			if (value.Length > 0) Entry.TranslatorComments.AddRange(value.Replace("\r", "").Split('\n'));
			Notify(nameof(TranslatorComment));
			owner.MarkChanged(File);
		}
	}

	public TranslationState State => Entry.Obsolete ? TranslationState.Obsolete
		: !Entry.IsTranslated ? TranslationState.Untranslated
		: Entry.IsFuzzy ? TranslationState.Fuzzy : TranslationState.Translated;

	/// <summary>The state in the language of the IDE.</summary>
	public string StateText => owner.DescribeState(State);

	internal bool Matches(string search)
		=> Source.Contains(search, StringComparison.OrdinalIgnoreCase) || Translation.Contains(search, StringComparison.OrdinalIgnoreCase)
			|| ExtractedComment.Contains(search, StringComparison.OrdinalIgnoreCase) || TranslatorComment.Contains(search, StringComparison.OrdinalIgnoreCase)
			|| Context.Contains(search, StringComparison.OrdinalIgnoreCase) || References.Contains(search, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A file of a <see cref="TranslatorModel"/>, with its text as it was loaded.</summary>
public sealed class TranslationFile
{
	string originalText;

	/// <param name="path">Where it is; "" for a text without a file.</param>
	/// <param name="name">What the view calls it, different for every file of a model.</param>
	public TranslationFile(string path, string name, ITranslationFormat format, string text)
	{
		Path = path;
		Name = name;
		Format = format;
		originalText = text ?? "";
		Catalog = format.Parse(originalText);
	}

	public string Path { get; }
	public string Name { get; }
	public ITranslationFormat Format { get; }
	public TranslationReviews? Reviews => Format.Reviews;
	/// <summary>Terms of this file only, which go before those of the model.</summary>
	public TranslationGlossary? Glossary { get; init; }
	internal PoCatalog Catalog { get; }
	public bool IsDirty { get; internal set; }

	/// <summary>The text to save: the loaded text while nothing was edited, otherwise the rewritten catalogue.</summary>
	public string ToText() => IsDirty ? Format.Write(Catalog, originalText) : originalText;

	/// <summary>Records that <see cref="ToText"/>'s result was written, so it is the new baseline.</summary>
	public void MarkSaved() { originalText = ToText(); IsDirty = false; }
}

/// <summary>A term of the glossary, how many entries have it in their source, and in how many the translation does not follow it.</summary>
public sealed record TermUse(GlossaryTerm Term, int Count, int WrongCount);

/// <summary>
/// The translator view's model over the text of one file, or over the files of one language in a translation project: its rows,
/// filters and progress. Pure (no WPF), so the unit tests drive it directly. Entries of all files are checked against each
/// other. Text that was not edited is written back exactly as it was loaded, so opening and saving a
/// hand-formatted file through the view changes nothing; once a row is edited the catalogue is rewritten in gettext's layout.
/// </summary>
public sealed class TranslatorModel
{
	// Never empty: a model that has loaded nothing has an empty text.
	IReadOnlyList<TranslationFile> files;
	List<TranslatorRow> rows = new List<TranslatorRow>();

	public TranslatorModel() : this(new PoFormat()) { }
	public TranslatorModel(ITranslationFormat format) { files = new[] { new TranslationFile("", "", format, "") }; }

	/// <summary>Switches the format before a <see cref="Load"/>, e.g. to read a neutral resource file again.</summary>
	public void SetFormat(ITranslationFormat newFormat) { files = new[] { new TranslationFile("", "", newFormat, "") }; }

	/// <summary>The files whose entries are the rows.</summary>
	public IReadOnlyList<TranslationFile> Files => files;

	/// <summary>Whether translations can be fuzzy: gettext has a flag for it, a resource file only its <see cref="Reviews"/>.</summary>
	public bool SupportsFuzzy => files.Any(f => f.Format.SupportsFuzzy);
	/// <summary>Whether the file has a place for the translator's comments.</summary>
	public bool SupportsComments => files.Any(f => f.Format.SupportsComments);
	/// <summary>The review state kept beside the first file that has one, or null when the format keeps it in the file.</summary>
	public TranslationReviews? Reviews => files.FirstOrDefault(f => f.Reviews != null)?.Reviews;
	/// <summary>What the context column is called: "Context" for gettext, "Name" for a resource key.</summary>
	public string ContextHeader => files[0].Format.ContextHeader;

	Dictionary<string, string>? reference;

	/// <summary>Shows another language's translations beside the source; null shows none. It outlives a <see cref="Load"/>.</summary>
	public void SetReference(TranslatorModel? other)
	{
		reference = other?.rows.Where(r => !r.Entry.Obsolete && r.Translation.Length > 0).GroupBy(r => r.Id, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => g.First().Translation, StringComparer.Ordinal);
		foreach (var row in rows) row.NotifyReference();
	}

	public bool HasReference => reference != null;
	internal string ReferenceOf(TranslatorRow row) => reference != null && reference.TryGetValue(row.Id, out var text) ? text : "";

	TranslationGlossary glossary = new TranslationGlossary();
	Dictionary<string, List<TranslatorRow>>? sameSource;

	/// <summary>The terms the translations are checked against; setting it checks them again.</summary>
	public TranslationGlossary Glossary
	{
		get => glossary;
		set
		{
			glossary = value;
			glossaries.Clear();
			foreach (var row in rows) {
				row.ForgetTerms();
				row.Recheck();
			}
		}
	}

	readonly Dictionary<TranslationFile, TranslationGlossary> glossaries = new();

	internal TranslationGlossary GlossaryOf(TranslationFile file)
	{
		if (file.Glossary == null) return glossary;
		if (!glossaries.TryGetValue(file, out var merged)) glossaries[file] = merged = glossary.With(file.Glossary);
		return merged;
	}

	/// <summary>The rows whose source has a word of the concept.</summary>
	public IEnumerable<TranslatorRow> RowsWith(string conceptId) => rows.Where(r => r.Terms.Any(t => t.ConceptId == conceptId));

	/// <summary>Every concept of the glossary with the entries that use it, in the order of the source words.</summary>
	public IReadOnlyList<TermUse> TermUses()
	{
		var counts = new Dictionary<string, (int Count, int Wrong)>(StringComparer.Ordinal);
		foreach (var row in rows)
			foreach (var concept in row.Terms.GroupBy(t => t.ConceptId)) {
				var (count, wrong) = counts.GetValueOrDefault(concept.Key);
				counts[concept.Key] = (count + 1, wrong + (FollowsTerms(row, concept) ? 0 : 1));
			}
		return glossary.Terms.Where(t => t.ConceptId.Length > 0).GroupBy(t => t.ConceptId).Select(g => new TermUse(g.First(), counts.GetValueOrDefault(g.Key).Count, counts.GetValueOrDefault(g.Key).Wrong))
			.OrderBy(u => u.Term.Source, StringComparer.CurrentCultureIgnoreCase).ToList();
	}

	static bool FollowsTerms(TranslatorRow row, IEnumerable<GlossaryTerm> terms)
		=> !new TranslationGlossary(terms).Check(row.Entry.MsgId, row.Entry.MsgStr).Any();

	/// <summary>Whether the format's entries are checked against the glossary and each other.</summary>
	public bool ComparesEntries => files.Any(f => f.Format.ComparesEntries);

	internal IReadOnlyList<TranslationProblem> Check(TranslatorRow row)
	{
		var problems = CheckText(row.File, row.Entry.MsgId, row.Entry.MsgStr);
		if (!row.File.Format.ComparesEntries || row.Entry.MsgStr.Length == 0) return problems;
		var others = Others(row);
		return problems
			.Concat(others.Count == 0 ? Enumerable.Empty<TranslationProblem>()
				: new[] { new TranslationProblem(TranslationProblemKind.Inconsistent, string.Join(" | ", others)) }).ToList();
	}

	/// <summary>The problems of a translation by itself, without the other entries.</summary>
	internal IReadOnlyList<TranslationProblem> CheckText(string source, string translation) => CheckText(files[0], source, translation);

	internal IReadOnlyList<TranslationProblem> CheckText(TranslationFile file, string source, string translation)
	{
		var problems = file.Format.Check(new PoEntry { MsgId = source, MsgStr = translation });
		return file.Format.ComparesEntries ? problems.Concat(GlossaryOf(file).Check(source, translation)).ToList() : problems;
	}

	/// <summary>How the source is translated elsewhere, the most frequent first; empty when no other translation is as frequent
	/// as this one, so that only the odd one out is reported.</summary>
	IReadOnlyList<string> Others(TranslatorRow row)
	{
		var group = SameSource(row);
		if (group.Count < 2) return Array.Empty<string>();
		var own = TranslationGlossary.WithoutAccessKey(row.Entry.MsgStr);
		var counts = group.Where(r => r.Entry.MsgStr.Length > 0).GroupBy(r => TranslationGlossary.WithoutAccessKey(r.Entry.MsgStr), StringComparer.Ordinal)
			.Select(g => (Text: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
		return counts.Any(c => c.Text != own && c.Count >= counts.First(o => o.Text == own).Count)
			? counts.Where(c => c.Text != own).Select(c => c.Text).ToList() : Array.Empty<string>();
	}

	// The live rows with the row's source, the access key aside. A source without words, such as "{0}", has none.
	IReadOnlyList<TranslatorRow> SameSource(TranslatorRow row)
	{
		sameSource ??= rows.Where(r => !r.IsReadOnly && r.File.Format.ComparesEntries && TranslationGlossary.PlainText(r.Entry.MsgId).Any(char.IsLetter))
			.GroupBy(r => TranslationGlossary.WithoutAccessKey(r.Entry.MsgId), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
		return sameSource.TryGetValue(TranslationGlossary.WithoutAccessKey(row.Entry.MsgId), out var group) ? group : Array.Empty<TranslatorRow>();
	}

	internal void RecheckSameSource(TranslatorRow row)
	{
		row.Recheck();
		if (!row.File.Format.ComparesEntries) return;
		foreach (var other in SameSource(row))
			if (other != row) other.Recheck();
	}

	/// <summary>The text of a problem and of a state. The view gives them in the language of the IDE.</summary>
	public Func<TranslationProblem, string> DescribeProblem { get; set; } = problem => problem.Detail.Length == 0 ? problem.Kind.ToString() : problem.Kind + ": " + problem.Detail;
	public Func<TranslationState, string> DescribeState { get; set; } = state => state.ToString();
	public Func<TranslationOrigin, string> DescribeOrigin { get; set; } = origin => origin.Person.Length > 0 ? origin.Person : origin.Tool;
	public Func<ReviewLevel, string, string> DescribeReview { get; set; } = (level, reviewer) => level == ReviewLevel.Done ? reviewer : level.ToString();

	public Func<string, string> DescribeOther { get; set; } = other => other;

	/// <summary>Who uses the translator: written into the files with what this person translates or checks.</summary>
	public string UserName { get; set; } = "";
	/// <summary>Whether it is known who made and checked the translations.</summary>
	public bool HasOrigins => files.Any(f => f.Reviews is { KeepsOrigins: true });

	/// <summary>Whether any entry has a context to show.</summary>
	public bool HasContexts => rows.Any(r => r.Context.Length > 0);

	/// <summary>Raised after any edit; the view content marks the file dirty from it.</summary>
	public event EventHandler? Changed;
	/// <summary>Raised after only the <see cref="Reviews"/> changed, which leaves the file itself as it is.</summary>
	public event EventHandler? Reviewed;
	/// <summary>Raised after <see cref="Load"/> replaced the rows.</summary>
	public event EventHandler? Reloaded;

	public bool IsDirty => files.Any(f => f.IsDirty);
	public TranslationFilter Filter { get; set; } = TranslationFilter.All;
	/// <summary>With <see cref="TranslationFilter.Problems"/>, the only kind of problem to list.</summary>
	public TranslationProblemKind? ProblemKind { get; set; }
	public string Search { get; set; } = "";
	/// <summary>The only file to list the entries of, by its name; null lists those of all.</summary>
	public string? FileName { get; set; }
	/// <summary>The only concept to list the entries of; null lists all.</summary>
	public string? ConceptId { get; set; }

	public void Load(string text) => Load(new[] { new TranslationFile(files[0].Path, files[0].Name, files[0].Format, text) });

	/// <summary>Shows the entries of several files as one list.</summary>
	public void Load(IReadOnlyList<TranslationFile> newFiles)
	{
		if (newFiles.Count == 0) newFiles = new[] { new TranslationFile("", "", new PoFormat(), "") };
		files = newFiles;
		glossaries.Clear();
		rows = files.SelectMany(file => file.Catalog.Entries.Select(entry => new TranslatorRow(this, file, entry))).ToList();
		sameSource = null;
		Replacements = null;
		Reloaded?.Invoke(this, EventArgs.Empty);
	}

	internal void MarkReviewed() => Reviewed?.Invoke(this, EventArgs.Empty);

	/// <summary>Confirms every listed translation for the source as it is now, so that a later change of the source shows.</summary>
	public int ConfirmListed()
	{
		if (Reviews == null) return 0;
		var listed = VisibleRows.Where(r => r.File.Reviews != null && r.State is TranslationState.Translated or TranslationState.Fuzzy).ToList();
		foreach (var row in listed) row.Confirm();
		MarkReviewed();
		return listed.Count;
	}

	internal void MarkChanged(TranslationFile file)
	{
		file.IsDirty = true;
		if (editing) changedWhileEditing = true;
		else Changed?.Invoke(this, EventArgs.Empty);
	}

	bool editing, changedWhileEditing;

	/// <summary>Makes many edits with one <see cref="Changed"/>: each one writes the whole file.</summary>
	public void Edit(Action edits)
	{
		editing = true;
		changedWhileEditing = false;
		try {
			edits();
		} finally {
			editing = false;
			if (changedWhileEditing) Changed?.Invoke(this, EventArgs.Empty);
		}
	}

	/// <summary>The rows of the replacement being previewed, or null without one.</summary>
	public IReadOnlyList<TranslatorRow>? Replacements { get; private set; }
	public int SelectedReplacementCount => Replacements?.Count(r => r.IsReplacementSelected) ?? 0;
	/// <summary>Raised when a previewed replacement was selected or not.</summary>
	public event EventHandler? ReplacementSelected;
	internal void MarkReplacementSelected() => ReplacementSelected?.Invoke(this, EventArgs.Empty);

	/// <summary>Previews replacing a text in the listed translations, which changes nothing yet. Placeholders are left alone.</summary>
	/// <param name="keepsCapital">Whether a word that begins with a capital letter does so after the replacement too.</param>
	public IReadOnlyList<TranslatorRow> PreviewReplacements(string find, string replacement, bool matchCase, bool keepsCapital = false)
	{
		CancelReplacements();
		if (string.IsNullOrEmpty(find)) return Replacements = Array.Empty<TranslatorRow>();
		var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		var found = new List<TranslatorRow>();
		foreach (var row in VisibleRows) {
			if (row.IsReadOnly) continue;
			var text = ReplaceText(row.Entry.MsgStr, find, replacement ?? "", comparison, keepsCapital);
			if (text == row.Entry.MsgStr) continue;
			row.Propose(text);
			found.Add(row);
		}
		return Replacements = found;
	}

	static string ReplaceText(string text, string find, string replacement, StringComparison comparison, bool keepsCapital)
	{
		var result = new StringBuilder();
		var start = 0;
		foreach (Match placeholder in TranslationGlossary.Placeholder.Matches(text)) {
			result.Append(Replace(text.Substring(start, placeholder.Index - start))).Append(placeholder.Value);
			start = placeholder.Index + placeholder.Length;
		}
		return result.Append(Replace(text.Substring(start))).ToString();

		string Replace(string part)
		{
			if (!keepsCapital || replacement.Length == 0) return part.Replace(find, replacement, comparison);
			var replaced = new StringBuilder();
			var from = 0;
			for (int at; (at = part.IndexOf(find, from, comparison)) >= 0; from = at + find.Length)
				replaced.Append(part, from, at - from).Append(FirstLetter(part, at)).Append(replacement, 1, replacement.Length - 1);
			return replaced.Append(part, from, part.Length - from).ToString();
		}

		// Inside a compound a German noun has no capital: "Projektordner" becomes "Projektverzeichnis".
		char FirstLetter(string part, int at) => char.IsUpper(part[at]) ? char.ToUpper(replacement[0])
			: at > 0 && char.IsLetter(part[at - 1]) && char.IsLower(part[at]) ? char.ToLower(replacement[0]) : replacement[0];
	}

	/// <summary>Makes the selected replacements and ends the preview; gives their number.</summary>
	public int ApplyReplacements()
	{
		var selected = Replacements?.Where(r => r.IsReplacementSelected).ToList() ?? new List<TranslatorRow>();
		Edit(() => { foreach (var row in selected) row.Replace(); });
		CancelReplacements();
		return selected.Count;
	}

	public void CancelReplacements()
	{
		var replacements = Replacements;
		Replacements = null;
		foreach (var row in replacements ?? Array.Empty<TranslatorRow>()) row.Propose(null);
	}

	/// <summary>The text of the only file (<see cref="TranslationFile.ToText"/>).</summary>
	public string ToText() => files[0].ToText();

	/// <summary>Records that <see cref="ToText"/>'s result was written (<see cref="TranslationFile.MarkSaved"/>).</summary>
	public void MarkSaved() => files[0].MarkSaved();

	public IReadOnlyList<TranslatorRow> AllRows => rows;

	public IReadOnlyList<TranslatorRow> VisibleRows
	{
		get
		{
			var visible = rows.Where(row => Filter switch {
				TranslationFilter.Obsolete => row.State == TranslationState.Obsolete,
				TranslationFilter.NeedsWork => row.State is TranslationState.Untranslated or TranslationState.Fuzzy || row.Problems.Any(p => p.IsError),
				TranslationFilter.Untranslated => row.State == TranslationState.Untranslated,
				TranslationFilter.Fuzzy => row.State == TranslationState.Fuzzy,
				TranslationFilter.Translated => row.State == TranslationState.Translated,
				TranslationFilter.Problems => ProblemKind is { } kind ? row.Problems.Any(p => p.Kind == kind) : row.Problems.Count > 0,
				TranslationFilter.SameAsSource => row.IsSameAsSource,
				TranslationFilter.NotReviewed => row.HasOrigin && row.Level != ReviewLevel.Done,
				_ => row.State != TranslationState.Obsolete
			});
			if (FileName != null) visible = visible.Where(row => row.File.Name == FileName);
			if (ConceptId != null) visible = visible.Where(row => row.Terms.Any(t => t.ConceptId == ConceptId));
			if (!string.IsNullOrWhiteSpace(Search)) visible = visible.Where(row => row.Matches(Search.Trim()));
			return visible.ToList();
		}
	}

	int Count(TranslationState state) => rows.Count(r => r.State == state);
	public int Total => rows.Count(r => r.State != TranslationState.Obsolete);
	public int TranslatedCount => Count(TranslationState.Translated);
	public int FuzzyCount => Count(TranslationState.Fuzzy);
	/// <summary>How many translations a person has checked.</summary>
	public int ReviewedCount => rows.Count(r => r.HasOrigin && r.Level == ReviewLevel.Done);
	public int UntranslatedCount => Count(TranslationState.Untranslated);
	public int ObsoleteCount => Count(TranslationState.Obsolete);
	/// <summary>How many translations have a problem.</summary>
	public int ProblemCount => rows.Count(r => r.Problems.Count > 0);
	/// <summary>Share of live entries that are translated and not fuzzy, 0-100.</summary>
	public double PercentComplete => Total == 0 ? 100 : 100.0 * TranslatedCount / Total;

	/// <summary>The header's <c>Language:</c> value ("fr"), or "".</summary>
	public string Language
	{
		get
		{
			foreach (var line in files[0].Catalog.Header.MsgStr.Split('\n'))
				if (line.StartsWith("Language:", StringComparison.Ordinal)) return line.Substring(9).Trim();
			return "";
		}
	}

	/// <summary>The row of the live entry with this msgid (and context, when given); null when there is none.</summary>
	public TranslatorRow? Find(string msgId, string? context = null)
		=> rows.FirstOrDefault(r => r.State != TranslationState.Obsolete && r.Entry.MsgId == msgId && (context == null || (r.Entry.Context ?? "") == context));
}
