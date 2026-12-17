using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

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
	SameAsSource
}

/// <summary>One row of the translator view over a <see cref="PoEntry"/>. Plural and obsolete entries are shown but not
/// edited here: their forms and their fate are decisions for the source view.</summary>
public sealed class TranslatorRow : INotifyPropertyChanged
{
	readonly TranslatorModel owner;
	internal PoEntry Entry { get; }

	internal TranslatorRow(TranslatorModel owner, PoEntry entry) { this.owner = owner; Entry = entry; }

	IReadOnlyList<TranslationProblem>? problems;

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
	public string Notes => string.Join("\n", new[] { ExtractedComment, References }.Where(part => part.Length > 0));

	/// <summary>What is wrong with the translation; nothing for an entry that has none, or that is obsolete.</summary>
	public IReadOnlyList<TranslationProblem> Problems => problems ??= Entry.Obsolete ? Array.Empty<TranslationProblem>() : owner.Check(Entry);
	/// <summary>The problems as the view shows them, one per line.</summary>
	public string ProblemText => string.Join("\n", Problems.Select(owner.DescribeProblem));
	public bool IsSameAsSource => !Entry.Obsolete && !IsPlural && TranslationChecker.IsSameAsSource(Entry.MsgId, Entry.MsgStr);

	/// <summary>The translation. A plural entry shows its forms separated by " | " and cannot be set here. Entering text
	/// in a fuzzy entry confirms it (the fuzzy flag goes), as other PO editors do.</summary>
	public string Translation
	{
		get => IsPlural ? string.Join(" | ", Entry.PluralStrings) : Entry.MsgStr;
		set
		{
			if (IsReadOnly || value == null || value == Entry.MsgStr) return;
			Entry.MsgStr = value;
			problems = null;
			if (value.Length > 0) Entry.Flags.Remove("fuzzy");
			Notify(nameof(Translation), nameof(State), nameof(StateText), nameof(IsFuzzy), nameof(ProblemText));
			owner.MarkChanged();
		}
	}

	public bool IsFuzzy
	{
		get => Entry.IsFuzzy;
		set
		{
			if (IsReadOnly || !owner.SupportsFuzzy || value == Entry.IsFuzzy) return;
			if (value) Entry.Flags.Add("fuzzy"); else Entry.Flags.RemoveAll(f => f == "fuzzy");
			Notify(nameof(IsFuzzy), nameof(State), nameof(StateText));
			owner.MarkChanged();
		}
	}

	/// <summary>The translator's own comment (the <c>#</c> lines), one line per line.</summary>
	public string TranslatorComment
	{
		get => string.Join("\n", Entry.TranslatorComments);
		set
		{
			if (Entry.Obsolete || value == null || value == TranslatorComment) return;
			Entry.TranslatorComments.Clear();
			if (value.Length > 0) Entry.TranslatorComments.AddRange(value.Replace("\r", "").Split('\n'));
			Notify(nameof(TranslatorComment));
			owner.MarkChanged();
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

/// <summary>
/// The translator view's model over one <c>.po</c> text: its rows, filters and progress. Pure (no WPF), so the unit tests
/// drive it directly. Text that was not edited is written back exactly as it was loaded, so opening and saving a
/// hand-formatted file through the view changes nothing; once a row is edited the catalogue is rewritten in gettext's layout.
/// </summary>
public sealed class TranslatorModel
{
	ITranslationFormat format;
	string originalText = "";
	PoCatalog catalog = new PoCatalog();
	List<TranslatorRow> rows = new List<TranslatorRow>();

	public TranslatorModel() : this(new PoFormat()) { }
	public TranslatorModel(ITranslationFormat format) { this.format = format; }

	/// <summary>Switches the format before a <see cref="Load"/>, e.g. to read a neutral resource file again.</summary>
	public void SetFormat(ITranslationFormat newFormat) { format = newFormat; }

	/// <summary>Whether the file format has a fuzzy state (gettext does; a resource file does not).</summary>
	public bool SupportsFuzzy => format.SupportsFuzzy;
	/// <summary>What the context column is called: "Context" for gettext, "Name" for a resource key.</summary>
	public string ContextHeader => format.ContextHeader;
	internal IReadOnlyList<TranslationProblem> Check(PoEntry entry) => format.Check(entry);

	/// <summary>The text of a problem and of a state. The view gives them in the language of the IDE.</summary>
	public Func<TranslationProblem, string> DescribeProblem { get; set; } = problem => problem.Detail.Length == 0 ? problem.Kind.ToString() : problem.Kind + ": " + problem.Detail;
	public Func<TranslationState, string> DescribeState { get; set; } = state => state.ToString();

	/// <summary>Whether any entry has a context to show.</summary>
	public bool HasContexts => rows.Any(r => r.Context.Length > 0);

	/// <summary>Raised after any edit; the view content marks the file dirty from it.</summary>
	public event EventHandler? Changed;
	/// <summary>Raised after <see cref="Load"/> replaced the rows.</summary>
	public event EventHandler? Reloaded;

	public bool IsDirty { get; private set; }
	public TranslationFilter Filter { get; set; } = TranslationFilter.All;
	public string Search { get; set; } = "";

	public void Load(string text)
	{
		originalText = text ?? "";
		catalog = format.Parse(originalText);
		rows = catalog.Entries.Select(entry => new TranslatorRow(this, entry)).ToList();
		IsDirty = false;
		Reloaded?.Invoke(this, EventArgs.Empty);
	}

	internal void MarkChanged() { IsDirty = true; Changed?.Invoke(this, EventArgs.Empty); }

	/// <summary>The text to save: the loaded text while nothing was edited, otherwise the rewritten catalogue.</summary>
	public string ToText() => IsDirty ? format.Write(catalog, originalText) : originalText;

	/// <summary>Records that <see cref="ToText"/>'s result was written, so it is the new baseline.</summary>
	public void MarkSaved() { originalText = ToText(); IsDirty = false; }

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
				TranslationFilter.Problems => row.Problems.Count > 0,
				TranslationFilter.SameAsSource => row.IsSameAsSource,
				_ => row.State != TranslationState.Obsolete
			});
			if (!string.IsNullOrWhiteSpace(Search)) visible = visible.Where(row => row.Matches(Search.Trim()));
			return visible.ToList();
		}
	}

	int Count(TranslationState state) => rows.Count(r => r.State == state);
	public int Total => rows.Count(r => r.State != TranslationState.Obsolete);
	public int TranslatedCount => Count(TranslationState.Translated);
	public int FuzzyCount => Count(TranslationState.Fuzzy);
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
			foreach (var line in catalog.Header.MsgStr.Split('\n'))
				if (line.StartsWith("Language:", StringComparison.Ordinal)) return line.Substring(9).Trim();
			return "";
		}
	}

	/// <summary>The row of the live entry with this msgid (and context, when given); null when there is none.</summary>
	public TranslatorRow? Find(string msgId, string? context = null)
		=> rows.FirstOrDefault(r => r.State != TranslationState.Obsolete && r.Entry.MsgId == msgId && (context == null || (r.Entry.Context ?? "") == context));
}
