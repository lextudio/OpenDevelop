using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Translations;

/// <summary>How a term of a <see cref="Termbase"/> may be used.</summary>
public enum TermStatus
{
	/// <summary>The one to use.</summary>
	Preferred,
	/// <summary>Another word that is right too.</summary>
	Admitted,
	/// <summary>Another form of the word: a plural, or a stem that all its forms begin with.</summary>
	Form,
	/// <summary>A word that must not be used.</summary>
	Deprecated
}

/// <summary>A word for a concept in one language.</summary>
public sealed record Term(string Text, TermStatus Status);

/// <summary>A concept and its words in every language, by the language's code.</summary>
public sealed record TermConcept(string Id, string Definition, IReadOnlyDictionary<string, IReadOnlyList<Term>> Terms)
{
	public IReadOnlyList<Term> In(string language) => Terms.TryGetValue(language, out var terms) ? terms : Array.Empty<Term>();
}

/// <summary>
/// The terms of a translation project: one TBX file (ISO 30042, the TBX-Basic dialect) with every concept and its words in all
/// languages, so that a term is the same in every file and other translation tools can read it. A concept has preferred,
/// admitted and deprecated words by TBX's administrative status; a word form is an admitted term of the type "variant".
/// What the file has besides (parts of speech, notes, subject fields) stays when a term is changed. The older TBX
/// layout (<c>martif</c>), as Microsoft's terminology comes in, is read too.
/// </summary>
public sealed class Termbase
{
	public const string FileExtension = ".tbx";
	static readonly XNamespace Tbx = "urn:iso:std:iso:30042:ed-2";
	static readonly XName Lang = XNamespace.Xml + "lang";

	readonly XDocument document;
	readonly string sourceLanguage;
	List<TermConcept>? concepts;

	/// <exception cref="FormatException">The text is no TBX file.</exception>
	public Termbase(string text = "", string sourceLanguage = "en")
	{
		this.sourceLanguage = sourceLanguage;
		document = string.IsNullOrWhiteSpace(text) ? Empty(sourceLanguage) : Read(text);
		if (Body(document) == null) throw new FormatException("The file has no <body> with terms.");
	}

	static XDocument Read(string text)
	{
		try {
			// Older files name a DTD, which is neither needed nor looked for.
			// The line breaks between elements are made anew when it is written: with the old ones kept, what is added would get none.
			using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true });
			return XDocument.Load(reader);
		} catch (XmlException ex) {
			throw new FormatException(ex.Message, ex);
		}
	}

	static XDocument Empty(string language) => new(new XElement(Tbx + "tbx", new XAttribute("type", "TBX-Basic"), new XAttribute("style", "dca"), new XAttribute(Lang, language),
		new XElement(Tbx + "tbxHeader", new XElement(Tbx + "fileDesc", new XElement(Tbx + "sourceDesc", new XElement(Tbx + "p", "Terms of a translation project")))),
		new XElement(Tbx + "text", new XElement(Tbx + "body"))));

	static XElement? Body(XDocument document) => document.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "text")?.Elements().FirstOrDefault(e => e.Name.LocalName == "body");
	static IEnumerable<XElement> Entries(XDocument document) => Body(document)!.Elements().Where(e => e.Name.LocalName is "conceptEntry" or "termEntry");
	static IEnumerable<XElement> Sections(XElement entry) => entry.Elements().Where(e => e.Name.LocalName is "langSec" or "langSet");
	static IEnumerable<XElement> TermSections(XElement section) => section.Elements().Where(e => e.Name.LocalName is "termSec" or "tig" or "ntig");
	static string WordOf(XElement termSection) => termSection.Descendants().FirstOrDefault(e => e.Name.LocalName == "term")?.Value.Trim() ?? "";
	static string NoteOf(XElement termSection, string type)
		=> termSection.Descendants().FirstOrDefault(e => e.Name.LocalName == "termNote" && (string?)e.Attribute("type") == type)?.Value.Trim() ?? "";
	static XElement? DefinitionOf(XElement entry) => entry.Descendants().FirstOrDefault(e => e.Name.LocalName == "descrip" && (string?)e.Attribute("type") == "definition");

	static TermStatus StatusOf(XElement termSection, bool first) => NoteOf(termSection, "administrativeStatus") switch {
		"preferredTerm-admn-sts" => TermStatus.Preferred,
		"deprecatedTerm-admn-sts" or "supersededTerm-admn-sts" => TermStatus.Deprecated,
		_ => NoteOf(termSection, "termType") == "variant" ? TermStatus.Form : first ? TermStatus.Preferred : TermStatus.Admitted
	};

	/// <summary>The concepts in the order of the file.</summary>
	public IReadOnlyList<TermConcept> Concepts => concepts ??= Entries(document).Select(ConceptOf).ToList();

	static TermConcept ConceptOf(XElement entry)
	{
		var terms = new Dictionary<string, IReadOnlyList<Term>>(StringComparer.OrdinalIgnoreCase);
		foreach (var section in Sections(entry)) {
			// A file that says nothing about a language's first word means it.
			var words = new List<Term>();
			foreach (var word in TermSections(section).Where(t => WordOf(t).Length > 0))
				words.Add(new Term(WordOf(word), StatusOf(word, !words.Any(w => w.Status == TermStatus.Preferred))));
			terms[(string?)section.Attribute(Lang) ?? ""] = words;
		}
		return new TermConcept((string?)entry.Attribute("id") ?? "", DefinitionOf(entry)?.Value.Trim() ?? "", terms);
	}

	XElement EntryOf(string id) => Entries(document).First(e => (string?)e.Attribute("id") == id);

	/// <summary>Adds a concept named by its word in the source language, and gives its id.</summary>
	public string Add(string word)
	{
		var ids = Concepts.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
		// The id says what the concept is, and does not depend on how many there are, so that two people can add one each.
		var name = string.Join("-", word.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => string.Concat(w.Where(c => c < 128 && char.IsLetterOrDigit(c)))).Where(w => w.Length > 0));
		var id = name = "c-" + (name.Length > 0 ? name : "term");
		for (var i = 2; ids.Contains(id); i++) id = name + "-" + i;
		var ns = document.Root!.Name.Namespace;
		Body(document)!.Add(new XElement(ns + (ns == Tbx ? "conceptEntry" : "termEntry"), new XAttribute("id", id)));
		concepts = null;
		SetTerms(id, sourceLanguage, [new Term(word.Trim(), TermStatus.Preferred)]);
		return id;
	}

	public void Remove(string id)
	{
		EntryOf(id).Remove();
		concepts = null;
	}

	public void SetDefinition(string id, string definition)
	{
		var entry = EntryOf(id);
		var element = DefinitionOf(entry);
		concepts = null;
		if (definition.Trim().Length == 0) element?.Remove();
		else if (element != null) element.Value = definition.Trim();
		else entry.AddFirst(new XElement(entry.Name.Namespace + "descrip", new XAttribute("type", "definition"), definition.Trim()));
	}

	/// <summary>Gives a concept its words in one language; none removes the language from it. A word that stays keeps what else the file says of it.</summary>
	public void SetTerms(string id, string language, IReadOnlyList<Term> terms)
	{
		var entry = EntryOf(id);
		var ns = entry.Name.Namespace;
		var section = Sections(entry).FirstOrDefault(s => string.Equals((string?)s.Attribute(Lang), language, StringComparison.OrdinalIgnoreCase));
		concepts = null;
		if (terms.Count == 0) {
			section?.Remove();
			return;
		}
		if (section == null) {
			section = new XElement(ns + (ns == Tbx ? "langSec" : "langSet"), new XAttribute(Lang, language));
			// The source language first, then the others by their codes: where two people add one each, the lines do not collide.
			var next = Sections(entry).FirstOrDefault(s => !IsSource(s) && string.Compare((string?)s.Attribute(Lang), language, StringComparison.OrdinalIgnoreCase) > 0);
			if (string.Equals(language, sourceLanguage, StringComparison.OrdinalIgnoreCase)) next = Sections(entry).FirstOrDefault();
			if (next != null) next.AddBeforeSelf(section); else entry.Add(section);
		}
		var old = TermSections(section).ToList();
		foreach (var element in old) element.Remove();
		foreach (var term in terms) {
			var element = old.FirstOrDefault(e => WordOf(e) == term.Text);
			if (element == null) element = new XElement(ns + (ns == Tbx ? "termSec" : "tig"), new XElement(ns + "term", term.Text));
			else old.Remove(element);
			SetNote(element, "administrativeStatus", term.Status switch {
				TermStatus.Preferred => "preferredTerm-admn-sts",
				TermStatus.Deprecated => "deprecatedTerm-admn-sts",
				_ => "admittedTerm-admn-sts"
			});
			// Another type, such as "acronym", is somebody's work.
			if (term.Status == TermStatus.Form) SetNote(element, "termType", "variant");
			else if (NoteOf(element, "termType") == "variant") SetNote(element, "termType", null);
			section.Add(element);
		}

		bool IsSource(XElement s) => string.Equals((string?)s.Attribute(Lang), sourceLanguage, StringComparison.OrdinalIgnoreCase);
	}

	static void SetNote(XElement termSection, string type, string? value)
	{
		var note = termSection.Descendants().FirstOrDefault(e => e.Name.LocalName == "termNote" && (string?)e.Attribute("type") == type);
		if (value == null) note?.Remove();
		else if (note != null) note.Value = value;
		else termSection.Descendants().First(e => e.Name.LocalName == "term").AddAfterSelf(new XElement(termSection.Name.Namespace + "termNote", new XAttribute("type", type), value));
	}

	/// <summary>
	/// Takes over the concepts of another TBX file that have a wanted word of the source language, in the languages asked for.
	/// A concept that is here already, by a source word, gets only the languages it has no words for. Gives how many concepts changed.
	/// </summary>
	public int Import(Termbase other, Func<string, bool> isWanted, IReadOnlyCollection<string> languages)
	{
		var changed = new HashSet<string>(StringComparer.Ordinal);
		var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var concept in Concepts)
			foreach (var word in concept.In(sourceLanguage)) known.TryAdd(word.Text, concept.Id);
		foreach (var concept in other.Concepts) {
			var byLanguage = concept.Terms.Select(t => (Language: MatchLanguage(t.Key, languages.Append(sourceLanguage)), Terms: t.Value)).Where(t => t.Language != null && t.Terms.Count > 0)
				.GroupBy(t => t.Language!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Terms, StringComparer.OrdinalIgnoreCase);
			if (!byLanguage.TryGetValue(sourceLanguage, out var source) || byLanguage.Count < 2) continue;
			var wanted = source.FirstOrDefault(t => t.Status != TermStatus.Deprecated && isWanted(t.Text));
			if (wanted == null) continue;
			var id = source.Select(t => known.GetValueOrDefault(t.Text)).FirstOrDefault(i => i != null);
			if (id == null) {
				id = Add(wanted.Text);
				SetTerms(id, sourceLanguage, source);
				if (concept.Definition.Length > 0) SetDefinition(id, concept.Definition);
				foreach (var word in source) known.TryAdd(word.Text, id);
			}
			var here = Concepts.First(c => c.Id == id);
			foreach (var (language, terms) in byLanguage) {
				if (here.In(language).Count > 0) continue;
				SetTerms(id, language, terms);
				changed.Add(id);
			}
		}
		return changed.Count;
	}

	/// <summary>
	/// Whether a word is used in any of the texts, as one of their words or up to four in a row, in the singular or plural. For
	/// <see cref="Import"/>: a public terminology has tens of thousands of terms, of which a program uses some.
	/// </summary>
	public static Func<string, bool> UsedIn(IEnumerable<string> texts)
	{
		var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var text in texts) {
			var words = Words(TranslationGlossary.PlainText(text));
			for (var i = 0; i < words.Length; i++)
				for (var count = 1; count <= 4 && i + count <= words.Length; count++) {
					var phrase = string.Join(' ', words, i, count);
					used.Add(phrase);
					if (phrase.EndsWith('s')) used.Add(phrase.Substring(0, phrase.Length - 1));
				}
		}
		return word => used.Contains(string.Join(' ', Words(word)));

		static string[] Words(string text) => string.Concat(text.Select(c => char.IsLetterOrDigit(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries);
	}

	/// <summary>The language among the wanted ones that a code means: "fr-FR" is "fr", "zh-CN" is "zh-Hans"; null when it is none.</summary>
	internal static string? MatchLanguage(string code, IEnumerable<string> wanted)
	{
		var languages = wanted.ToList();
		if (languages.FirstOrDefault(l => string.Equals(l, code, StringComparison.OrdinalIgnoreCase)) is { } same) return same;
		try {
			for (var culture = CultureInfo.GetCultureInfo(code, true); culture.Name.Length > 0; culture = culture.Parent)
				if (languages.FirstOrDefault(l => string.Equals(l, culture.Name, StringComparison.OrdinalIgnoreCase)) is { } match) return match;
		} catch (CultureNotFoundException) {
		}
		return null;
	}

	/// <summary>The terms to check the translations to a language against: one for each word of the source language.</summary>
	public TranslationGlossary GlossaryFor(string language)
	{
		var terms = new List<GlossaryTerm>();
		foreach (var concept in Concepts) {
			var words = concept.In(language);
			var preferred = words.Where(t => t.Status == TermStatus.Preferred).Concat(words.Where(t => t.Status == TermStatus.Admitted)).Select(t => t.Text).ToArray();
			var forms = words.Where(t => t.Status == TermStatus.Form).Select(t => t.Text);
			var avoided = words.Where(t => t.Status == TermStatus.Deprecated).Select(t => t.Text).ToArray();
			// One without translations has nothing to check, and is still linked to the entries that use it.
			foreach (var source in concept.In(sourceLanguage).Where(t => t.Status != TermStatus.Deprecated))
				terms.Add(new GlossaryTerm(source.Text, preferred.Concat(forms).ToArray(), avoided) { ConceptId = concept.Id, Suggested = preferred });
		}
		return new TranslationGlossary(terms);
	}

	public string ToText()
	{
		var text = new StringBuilder();
		using (var writer = XmlWriter.Create(new Utf8Writer(text), new XmlWriterSettings { Indent = true, NewLineChars = "\n", IndentChars = "  " }))
			document.Save(writer);
		// What was read may have had its last line break in it already.
		return text.ToString().TrimEnd() + "\n";
	}

	// The declaration names the encoding of the writer, and the file is UTF-8.
	sealed class Utf8Writer(StringBuilder text) : StringWriter(text)
	{
		public override Encoding Encoding => Encoding.UTF8;
	}
}
