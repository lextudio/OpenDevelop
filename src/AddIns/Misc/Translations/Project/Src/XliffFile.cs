using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.Translations;

/// <summary>Who made a translation: a person or a tool; neither when nothing shows it.</summary>
public sealed record TranslationOrigin(string Person = "", string Tool = "")
{
	public static readonly TranslationOrigin Unknown = new();
}

/// <summary>Whether a person has checked a translation.</summary>
public enum ReviewLevel { None, Partly, Done }

/// <summary>What <see cref="XliffFile.Merge"/> found to be different.</summary>
public sealed class XliffChanges
{
	/// <summary>Texts that are new, that were changed in the source or the program file, and that are gone.</summary>
	public int Added, Changed, Removed;
	/// <summary>Translations whose source has changed, or that were changed on both sides.</summary>
	public int ToCheck;
	/// <summary>Translations that were changed in the XLIFF file and are now in the program file's catalogue.</summary>
	public int Taken;

	public void Add(XliffChanges other)
	{
		Added += other.Added;
		Changed += other.Changed;
		Removed += other.Removed;
		ToCheck += other.ToCheck;
		Taken += other.Taken;
	}
}

/// <summary>
/// All texts of a translation project in one language, as an XLIFF 2.1 file: what translators work on, and what the files the
/// program reads are written from. Besides the texts it says who made a translation, who has checked it, which words are terms
/// of the <see cref="Termbase"/> and what is code. What other tools wrote into it stays. Pure: it knows no files but their names.
/// </summary>
public sealed class XliffFile
{
	public const string FileExtension = ".xlf";
	static readonly XNamespace Xlf = "urn:oasis:names:tc:xliff:document:2.0", Its = "http://www.w3.org/2005/11/its", Od = "urn:opendevelop:translation:1";
	const string Unconfirmed = "od:unconfirmed", SourceChanged = "od:source-changed", PartlyReviewed = "od:partly-reviewed", ConflictNote = "od:conflict";

	readonly XDocument document;
	/// <summary>Whether it differs from the text it was read from.</summary>
	public bool IsDirty { get; private set; }

	/// <exception cref="FormatException">The text is no XLIFF 2 file.</exception>
	public XliffFile(string text, string sourceLanguage, string language)
	{
		if (string.IsNullOrWhiteSpace(text)) {
			document = new XDocument(new XElement(Xlf + "xliff", new XAttribute("version", "2.1"), new XAttribute("srcLang", sourceLanguage), new XAttribute("trgLang", language),
				new XAttribute("xmlns", Xlf.NamespaceName), new XAttribute(XNamespace.Xmlns + "its", Its.NamespaceName), new XAttribute(XNamespace.Xmlns + "od", Od.NamespaceName),
				new XAttribute(Its + "version", "2.0"), new XAttribute(XNamespace.Xml + "space", "preserve")));
			return;
		}
		try {
			using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
			document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
		} catch (XmlException ex) {
			throw new FormatException(ex.Message, ex);
		}
		if (document.Root!.Name != Xlf + "xliff") throw new FormatException("The file is not XLIFF 2.");
		foreach (var (prefix, ns) in new[] { ("its", Its), ("od", Od) })
			if (document.Root.GetPrefixOfNamespace(ns) == null) document.Root.SetAttributeValue(XNamespace.Xmlns + prefix, ns.NamespaceName);
	}

	XElement? FileOf(string original) => document.Root!.Elements(Xlf + "file").FirstOrDefault(f => (string?)f.Attribute("original") == original);

	/// <summary>Whether the file has the texts of a program file.</summary>
	public bool Has(string original) => FileOf(original) != null;

	/// <summary>Removes the texts of all program files but these.</summary>
	public void Keep(IReadOnlyCollection<string> originals)
	{
		foreach (var file in document.Root!.Elements(Xlf + "file").Where(f => !originals.Contains((string?)f.Attribute("original") ?? "")).ToList()) {
			file.Remove();
			IsDirty = true;
		}
	}

	/// <summary>
	/// Brings the two together: takes over what is new or changed in the program file and its neutral file, and gives the program
	/// file what was changed here since both were last the same. <paramref name="file"/>'s reviews then say what this file knows.
	/// A translation changed on both sides stays as the program file has it, with the other one in a note.
	/// </summary>
	/// <param name="original">How this file names the neutral file.</param>
	/// <param name="origin">Who made the translations that the program file has and this one has not seen.</param>
	public XliffChanges Merge(TranslationFile file, string original, TranslationOrigin? origin = null)
	{
		var changes = new XliffChanges();
		var element = FileOf(original);
		if (element == null) {
			element = new XElement(Xlf + "file", new XAttribute("id", "f-" + TranslationReviews.Hash(original)), new XAttribute("original", original));
			var next = document.Root!.Elements(Xlf + "file").FirstOrDefault(f => string.CompareOrdinal((string?)f.Attribute("original"), original) > 0);
			if (next != null) next.AddBeforeSelf(element); else document.Root.Add(element);
			IsDirty = true;
		}
		var units = new Dictionary<string, XElement>(StringComparer.Ordinal);
		foreach (var unit in element.Descendants(Xlf + "unit")) units.TryAdd((string?)unit.Attribute("name") ?? "", unit);
		XElement? previous = null;
		foreach (var entry in LiveEntries(file)) {
			var name = entry.Context ?? "";
			if (units.Remove(name, out var unit)) {
				MergeUnit(unit, entry, file, origin, changes);
			} else {
				unit = new XElement(Xlf + "unit", new XAttribute("id", "u-" + TranslationReviews.Hash(name)), new XAttribute("name", name),
					new XElement(Xlf + "segment", new XAttribute("state", "initial"), new XElement(Xlf + "source", Content(entry.MsgId))));
				if (previous == null) element.AddFirst(unit); else previous.AddAfterSelf(unit);
				if (entry.MsgStr.Length > 0) {
					SetTarget(unit, entry.MsgStr);
					Set(unit, Od + "written", TranslationReviews.Hash(entry.MsgStr));
					SetState(unit, "translated", null);
					SetOrigin(unit, origin ?? TranslationOrigin.Unknown);
				}
				changes.Added++;
				IsDirty = true;
			}
			previous = unit;
			if (entry.MsgStr.Length > 0) file.Reviews?.Load(name, ReviewOf(unit, entry.MsgStr));
		}
		foreach (var unit in units.Values) {
			unit.Remove();
			changes.Removed++;
			IsDirty = true;
		}
		return changes;
	}

	static IEnumerable<PoEntry> LiveEntries(TranslationFile file) => file.Catalog.Entries.Where(e => !e.Obsolete);

	void MergeUnit(XElement unit, PoEntry entry, TranslationFile file, TranslationOrigin? origin, XliffChanges changes)
	{
		var target = TargetOf(unit);
		var written = (string?)unit.Attribute(Od + "written") ?? "";
		var translatedAgain = false;
		if (!Same(target, entry.MsgStr)) {
			var programChanged = Written(entry.MsgStr) != written;
			var changedHere = Written(target) != written;
			if (!programChanged) {
				if (!IsDescribed(unit, target)) SetEditedElsewhere(unit);
				entry.MsgStr = target;
				file.IsDirty = true;
				changes.Taken++;
			} else {
				SetTarget(unit, entry.MsgStr);
				Set(unit, Od + "written", Written(entry.MsgStr));
				Set(unit, Od + "current", null);
				SetOrigin(unit, origin ?? TranslationOrigin.Unknown);
				SetReview(unit, ReviewLevel.None, "");
				Set(unit, Od + "accepted", null);
				SetState(unit, entry.MsgStr.Length == 0 ? "initial" : "translated", null);
				translatedAgain = true;
				changes.Changed++;
				if (changedHere && target.Length > 0) {
					SetState(unit, "initial", Unconfirmed);
					SetNote(unit, ConflictNote, target);
					changes.ToCheck++;
				}
			}
		} else if (written != Written(target)) {
			// Both have the same new text. It is only known here when this program saved this file before the program file.
			if (!IsDescribed(unit, target)) SetEditedElsewhere(unit);
			Set(unit, Od + "written", NullIfEmpty(Written(target)));
			Set(unit, Od + "current", null);
		}
		var source = unit.Element(Xlf + "segment")?.Element(Xlf + "source");
		if (source == null) throw new FormatException("The unit " + (string?)unit.Attribute("name") + " has no source.");
		if (Same(TextOf(source), entry.MsgId)) return;
		source.ReplaceNodes(Content(entry.MsgId));
		IsDirty = true;
		if (translatedAgain) return;
		changes.Changed++;
		if (entry.MsgStr.Length == 0) return;
		SetState(unit, "initial", SourceChanged);
		changes.ToCheck++;
	}

	/// <summary>
	/// Gives a program file with unsaved edits what was changed here in the meantime: this file was read again from the disk.
	/// The edits stay; where the same translation was changed here as well, the other one goes into a note.
	/// </summary>
	public void TakeNewer(TranslationFile file, string original)
	{
		if (FileOf(original) is not { } element) return;
		var units = new Dictionary<string, XElement>(StringComparer.Ordinal);
		foreach (var unit in element.Descendants(Xlf + "unit")) units.TryAdd((string?)unit.Attribute("name") ?? "", unit);
		foreach (var entry in LiveEntries(file)) {
			var name = entry.Context ?? "";
			if (!units.TryGetValue(name, out var unit)) continue;
			var target = TargetOf(unit);
			var written = (string?)unit.Attribute(Od + "written") ?? "";
			if (Same(target, entry.MsgStr) || Written(target) == written) continue;
			if (Written(entry.MsgStr) == written) {
				if (!IsDescribed(unit, target)) SetEditedElsewhere(unit);
				entry.MsgStr = target;
				file.IsDirty = true;
				if (target.Length > 0) file.Reviews?.Load(name, ReviewOf(unit, target));
			} else if (target.Length > 0) {
				SetNote(unit, ConflictNote, target);
				if (entry.MsgStr.Length > 0 && file.Reviews is { } reviews && reviews.Find(name, entry.MsgStr) is { } review)
					reviews.Set(name, entry.MsgId, entry.MsgStr, true, review.Accepted, review.Origin, review.Level, review.Reviewer);
			}
		}
	}

	// Whether the origin and the review are of this text: the one that both files had when they were last the same, or the one that
	// was saved here while the program file still waited to be saved.
	static bool IsDescribed(XElement unit, string target)
		=> Written(target) == ((string?)unit.Attribute(Od + "current") ?? (string?)unit.Attribute(Od + "written") ?? "");

	// Another tool changed the text. Who made and who checked the old one says nothing about it, also when that tool left it there.
	void SetEditedElsewhere(XElement unit)
	{
		SetOrigin(unit, TranslationOrigin.Unknown);
		SetReview(unit, ReviewLevel.None, "");
		Set(unit, Od + "accepted", null);
		if (TargetOf(unit).Length == 0) SetState(unit, "initial", null);
		else if (StateOf(unit) != "initial" || !unit.Descendants(Xlf + "segment").Any(s => s.Attribute("subState") != null)) SetState(unit, "translated", null);
	}

	// "" for no text, as the attribute is then missing.
	static string? NullIfEmpty(string text) => text.Length == 0 ? null : text;
	static string Written(string text) => text.Length == 0 ? "" : TranslationReviews.Hash(text);
	static bool Same(string a, string b) => a == b || a.Replace("\r\n", "\n") == b.Replace("\r\n", "\n");

	/// <summary>Takes over the translations and what is known of them, to be saved.</summary>
	/// <param name="glossary">The terms of the language, which are marked in the texts; null when they are not known.</param>
	public void Take(TranslationFile file, string original, TranslationGlossary? glossary)
	{
		if (FileOf(original) is not { } element) return;
		var units = new Dictionary<string, XElement>(StringComparer.Ordinal);
		foreach (var unit in element.Descendants(Xlf + "unit")) units.TryAdd((string?)unit.Attribute("name") ?? "", unit);
		foreach (var entry in LiveEntries(file)) {
			var name = entry.Context ?? "";
			if (!units.TryGetValue(name, out var unit)) continue;
			var old = TargetOf(unit);
			var review = file.Reviews?.Find(name, entry.MsgStr);
			if (entry.MsgStr.Length == 0) {
				if (old.Length > 0 || unit.Descendants(Xlf + "target").Any()) {
					unit.Descendants(Xlf + "target").Remove();
					SetOrigin(unit, TranslationOrigin.Unknown);
					SetReview(unit, ReviewLevel.None, "");
					Set(unit, Od + "accepted", null);
					IsDirty = true;
				}
				SetState(unit, "initial", null);
			} else if (review != null) {
				SetOrigin(unit, review.Origin);
				SetReview(unit, review.Level, review.Reviewer);
				Set(unit, Od + "accepted", review.Accepted.Count == 0 ? null : string.Join("|", review.Accepted.Select(Uri.EscapeDataString)));
				var sourceChanged = review.Source != TranslationReviews.Hash(entry.MsgId);
				if (sourceChanged || review.Unconfirmed) {
					SetState(unit, "initial", sourceChanged ? SourceChanged : Unconfirmed);
				} else {
					SetNote(unit, ConflictNote, null);
					// Somebody else's "final" says more than this file knows.
					if (review.Level != ReviewLevel.Done || StateOf(unit) != "final" || !Same(old, entry.MsgStr))
						SetState(unit, review.Level == ReviewLevel.Done ? "reviewed" : "translated", review.Level == ReviewLevel.Partly ? PartlyReviewed : null);
				}
			}
			// Unsaved, the program file still has the old text: the next Merge finds out.
			if (!file.IsDirty) Set(unit, Od + "written", NullIfEmpty(Written(entry.MsgStr)));
			var isWritten = Written(entry.MsgStr) == ((string?)unit.Attribute(Od + "written") ?? "");
			Set(unit, Od + "current", isWritten ? null : Written(entry.MsgStr));
			if (glossary != null || !Same(TargetOf(unit), entry.MsgStr)) Mark(unit, entry.MsgId, entry.MsgStr, glossary);
		}
	}

	TranslationReview ReviewOf(XElement unit, string translation)
	{
		var subState = (string?)unit.Element(Xlf + "segment")?.Attribute("subState");
		var state = StateOf(unit);
		var level = subState == PartlyReviewed ? ReviewLevel.Partly : state is "reviewed" or "final" ? ReviewLevel.Done : ReviewLevel.None;
		var accepted = ((string?)unit.Attribute(Od + "accepted") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
		var source = unit.Element(Xlf + "segment")?.Element(Xlf + "source");
		return new TranslationReview(subState == SourceChanged || source == null ? "" : TranslationReviews.Hash(TextOf(source)), TranslationReviews.Hash(translation),
			state == "initial", accepted) {
			Origin = new TranslationOrigin((string?)unit.Attribute(Its + "person") ?? "", (string?)unit.Attribute(Its + "tool") ?? ""),
			Level = level, Reviewer = (string?)unit.Attribute(Its + "revPerson") ?? "",
			Other = NotesOf(unit, true), Note = NotesOf(unit, false)
		};
	}

	/// <summary>The notes of a unit, or the translation that lost against the program file's.</summary>
	static string NotesOf(XElement unit, bool conflict)
		=> string.Join("\n", unit.Element(Xlf + "notes")?.Elements(Xlf + "note").Where(n => (string?)n.Attribute("category") == ConflictNote == conflict).Select(TextOf) ?? []);

	/// <summary>Records who made and checked a translation, when that is not known here yet. For the first file of a project.</summary>
	public bool SetFirstOrigin(string original, string name, TranslationOrigin origin, ReviewLevel level, string reviewer = "")
	{
		if (FileOf(original)?.Descendants(Xlf + "unit").FirstOrDefault(u => (string?)u.Attribute("name") == name) is not { } unit || TargetOf(unit).Length == 0) return false;
		if (unit.Attribute(Its + "person") != null || unit.Attribute(Its + "tool") != null || StateOf(unit) != "translated") return false;
		SetOrigin(unit, origin);
		SetReview(unit, level, reviewer);
		SetState(unit, level == ReviewLevel.Done ? "reviewed" : "translated", level == ReviewLevel.Partly ? PartlyReviewed : null);
		return true;
	}

	static string StateOf(XElement unit) => (string?)unit.Element(Xlf + "segment")?.Attribute("state") ?? "initial";

	void SetState(XElement unit, string state, string? subState)
	{
		var segment = unit.Element(Xlf + "segment")!;
		Set(segment, "state", state);
		Set(segment, "subState", subState);
	}

	void SetOrigin(XElement unit, TranslationOrigin origin)
	{
		Set(unit, Its + "person", NullIfEmpty(origin.Person));
		Set(unit, Its + "tool", NullIfEmpty(origin.Tool));
	}

	void SetReview(XElement unit, ReviewLevel level, string reviewer) => Set(unit, Its + "revPerson", level == ReviewLevel.None ? null : NullIfEmpty(reviewer));

	void Set(XElement element, XName name, string? value)
	{
		if ((string?)element.Attribute(name) == value) return;
		element.SetAttributeValue(name, value);
		IsDirty = true;
	}

	void SetNote(XElement unit, string category, string? text)
	{
		var notes = unit.Element(Xlf + "notes");
		var note = notes?.Elements(Xlf + "note").FirstOrDefault(n => (string?)n.Attribute("category") == category);
		if (text == null) {
			if (note == null) return;
			note.Remove();
			if (!notes!.Elements().Any()) notes.Remove();
		} else if (note != null) {
			if (TextOf(note) == text) return;
			note.ReplaceNodes(Content(text));
		} else {
			if (notes == null) unit.Element(Xlf + "segment")!.AddBeforeSelf(notes = new XElement(Xlf + "notes"));
			notes.Add(new XElement(Xlf + "note", new XAttribute("category", category), new XAttribute("appliesTo", "target"), Content(text)));
		}
		IsDirty = true;
	}

	string TargetOf(XElement unit)
	{
		if (unit.Elements(Xlf + "segment").Count() != 1) throw new FormatException("The unit " + (string?)unit.Attribute("name") + " must have one segment.");
		return unit.Element(Xlf + "segment")!.Element(Xlf + "target") is { } target ? TextOf(target) : "";
	}

	void SetTarget(XElement unit, string text)
	{
		var segment = unit.Element(Xlf + "segment")!;
		var target = segment.Element(Xlf + "target");
		if (text.Length == 0) target?.Remove();
		else if (target != null) target.ReplaceNodes(Content(text));
		else segment.Element(Xlf + "source")!.AddAfterSelf(new XElement(Xlf + "target", Content(text)));
		IsDirty = true;
	}

	/// <summary>The text without its marks.</summary>
	static string TextOf(XElement element)
	{
		var text = new StringBuilder();
		foreach (var node in element.DescendantNodes()) {
			if (node is XText part) text.Append(part.Value);
			else if (node is XElement { Name.LocalName: "cp" } cp) text.Append((char)Convert.ToInt32((string?)cp.Attribute("hex") ?? "20", 16));
		}
		return text.ToString();
	}

	/// <summary>A text as nodes: XML has no place for some control characters.</summary>
	static IEnumerable<XNode> Content(string text)
	{
		var start = 0;
		for (var i = 0; i < text.Length; i++) {
			var pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
			if (pair) { i++; continue; }
			if (XmlConvert.IsXmlChar(text[i])) continue;
			if (i > start) yield return new XText(text.Substring(start, i - start));
			yield return new XElement(Xlf + "cp", new XAttribute("hex", ((int)text[i]).ToString("X4")));
			start = i + 1;
		}
		if (start < text.Length) yield return new XText(text.Substring(start));
	}

	/// <summary>Writes both texts with their terms and their code marked. The same term or code has the same id in both.</summary>
	void Mark(XElement unit, string source, string target, TranslationGlossary? glossary)
	{
		var (sourceMarks, targetMarks) = (glossary ?? new TranslationGlossary()).MarksOf(source, target);
		var ids = new Dictionary<string, Queue<string>>(StringComparer.Ordinal);
		var count = 0;
		var segment = unit.Element(Xlf + "segment")!;
		Replace(segment.Element(Xlf + "source")!, Marked(source, sourceMarks, true));
		if (target.Length > 0) {
			var element = segment.Element(Xlf + "target");
			if (element == null) segment.Element(Xlf + "source")!.AddAfterSelf(element = new XElement(Xlf + "target"));
			Replace(element, Marked(target, targetMarks, false));
		}

		void Replace(XElement element, List<XNode> nodes)
		{
			var marked = new XElement(element.Name, element.Attributes(), nodes);
			if (XNode.DeepEquals(element, marked)) return;
			element.ReplaceNodes(marked.Nodes());
			IsDirty = true;
		}

		List<XNode> Marked(string text, IReadOnlyList<TextMark> marks, bool isSource)
		{
			var nodes = new List<XNode>();
			var end = 0;
			foreach (var mark in marks) {
				nodes.AddRange(Content(text.Substring(end, mark.Start - end)));
				end = mark.Start + mark.Length;
				var word = text.Substring(mark.Start, mark.Length);
				var key = mark.ConceptId.Length > 0 ? "t" + mark.ConceptId : "c" + word;
				if (!ids.TryGetValue(key, out var known)) ids[key] = known = new Queue<string>();
				string id;
				if (isSource) known.Enqueue(id = "m" + ++count);
				else if (!known.TryDequeue(out id!)) id = "m" + ++count;
				nodes.Add(new XElement(Xlf + "mrk", new XAttribute("id", id),
					mark.ConceptId.Length > 0 ? [new XAttribute("type", "term"), new XAttribute("ref", TermbaseReference + "#" + mark.ConceptId)] : new[] { new XAttribute("translate", "no") },
					Content(word)));
			}
			nodes.AddRange(Content(text.Substring(end)));
			return nodes;
		}
	}

	/// <summary>How this file names the termbase.</summary>
	public string TermbaseReference { get; init; } = "terms.tbx";

	/// <summary>One line per element, except inside a text, where every space counts.</summary>
	public string ToText()
	{
		var text = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n");
		foreach (var comment in document.Nodes().OfType<XComment>()) text.Append(comment).Append('\n');
		var settings = new XmlWriterSettings { OmitXmlDeclaration = true, ConformanceLevel = ConformanceLevel.Fragment, NewLineHandling = NewLineHandling.Entitize };
		using (var writer = XmlWriter.Create(text, settings)) Write(writer, document.Root!, 0);
		return text.Append('\n').ToString();

		static void Write(XmlWriter writer, XElement element, int depth)
		{
			writer.WriteStartElement(element.GetPrefixOfNamespace(element.Name.Namespace) ?? "", element.Name.LocalName, element.Name.NamespaceName);
			foreach (var attribute in element.Attributes()) {
				if (attribute.IsNamespaceDeclaration && attribute.Name.LocalName == "xmlns") writer.WriteAttributeString("xmlns", attribute.Value);
				else writer.WriteAttributeString(element.GetPrefixOfNamespace(attribute.Name.Namespace), attribute.Name.LocalName, attribute.Name.NamespaceName, attribute.Value);
			}
			if (element.Name.LocalName is "source" or "target" or "note" || element.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) {
				foreach (var node in element.Nodes()) node.WriteTo(writer);
			} else {
				var any = false;
				foreach (var node in element.Nodes()) {
					if (node is XText) continue;
					any = true;
					writer.WriteRaw("\n" + new string(' ', 2 * depth + 2));
					if (node is XElement child) Write(writer, child, depth + 1); else node.WriteTo(writer);
				}
				if (any) writer.WriteRaw("\n" + new string(' ', 2 * depth));
			}
			writer.WriteEndElement();
		}
	}

	/// <summary>Records that <see cref="ToText"/>'s result was written.</summary>
	public void MarkSaved() => IsDirty = false;
}
