using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace ICSharpCode.Translations;

/// <summary>
/// The string resources of an extension, in VisualStudio.Extensibility's layout: a neutral <c>string-resources.json</c> (an
/// object of key/text pairs) and a file of the same name in a folder per culture beside it (<c>fr/string-resources.json</c>).
/// Writing changes only the texts that were edited; every other byte of the file stays. A new key goes after the one that
/// precedes it in the neutral file, and an emptied one leaves the file, so that the IDE falls back to the neutral text.
/// </summary>
public sealed class JsonStringsFormat : ResourceFormat
{
	public const string FileName = "string-resources.json";

	public JsonStringsFormat(string neutralText, string? culture = null, TranslationReviews? reviews = null) : base(neutralText, culture, reviews) { }

	public override bool SupportsComments => false;

	/// <summary>The culture code of <c>fr/string-resources.json</c> ("fr"), or null when the path is not such a file.</summary>
	public static new string? CultureOf(string path)
		=> IsStringsFile(path) ? PredefinedCulture(Path.GetFileName(Path.GetDirectoryName(path) ?? "")) : null;

	public static bool IsStringsFile(string path) => string.Equals(Path.GetFileName(path), FileName, StringComparison.OrdinalIgnoreCase);

	/// <summary>The neutral file of a culture file: <c>fr/string-resources.json</c> -&gt; <c>string-resources.json</c>.</summary>
	public static new string NeutralPathOf(string culturePath)
		=> Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(culturePath) ?? "") ?? "", Path.GetFileName(culturePath));

	/// <summary>Why the text is not a file of string resources, or "". An empty text is a file without any.</summary>
	public static string ErrorOf(string text)
	{
		try { Members(Encoding.UTF8.GetBytes(text)); return ""; }
		catch (JsonException ex) { return ex.Message; }
	}

	// A file that is broken has no entries, so that nothing can be edited and lost.
	public override PoCatalog Parse(string cultureText) => ErrorOf(cultureText).Length > 0 ? new PoCatalog() : base.Parse(cultureText);

	// The IDE takes the last one of a name that is there twice.
	protected override IEnumerable<(string Name, string Value, string Comment)> Read(string text)
	{
		List<Member> members;
		try { members = Members(Encoding.UTF8.GetBytes(text)); }
		catch (JsonException) { return []; }
		return members.Where(m => m.Text != null).GroupBy(m => m.Name, StringComparer.Ordinal).Select(g => (g.Key, g.Last().Text!, ""));
	}

	public override string Write(PoCatalog catalog, string originalText)
	{
		var bytes = Encoding.UTF8.GetBytes(originalText);
		List<Member> members;
		try { members = Members(bytes); }
		catch (JsonException) { return originalText; }
		var newLine = originalText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		var last = members.GroupBy(m => m.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
		var removed = new HashSet<string>(StringComparer.Ordinal);
		var changes = new List<(int Start, int End, string Text)>();
		// The new members after each one that is there; those before all others have no such one.
		var added = new List<(Member? After, string Text)>();
		Member? previous = null;
		foreach (var entry in catalog.Entries.Where(e => !e.Obsolete)) {
			var text = Normalize(entry.MsgStr);
			var exists = last.TryGetValue(entry.Context!, out var member);
			if (exists && Normalize(member!.Text ?? "") == text) {
				previous = member;
			} else if (text.Length == 0) {
				if (exists) removed.Add(member!.Name);
			} else if (exists) {
				changes.Add((member!.ValueStart, member.ValueEnd, Quote(text)));
				previous = member;
			} else {
				added.Add((previous, Quote(entry.Context!) + ": " + Quote(text)));
			}
		}
		var kept = members.Where(m => !removed.Contains(m.Name)).ToList();
		var indent = members.Count > 0 ? IndentOf(bytes, members[0].Start) : "  ";
		if (kept.Count == 0) {
			if (added.Count == 0 && removed.Count == 0) return originalText;
			var body = added.Count == 0 ? "{" + newLine + "}" : "{" + newLine + string.Join("," + newLine, added.Select(a => indent + a.Text)) + newLine + "}";
			var open = Array.IndexOf(bytes, (byte)'{');
			// Without any member the only braces are those of the object, or of the members that all go.
			return open < 0 ? body + newLine : Encoding.UTF8.GetString(bytes, 0, open) + body + Encoding.UTF8.GetString(bytes.AsSpan(Array.LastIndexOf(bytes, (byte)'}') + 1));
		}
		foreach (var group in added.GroupBy(a => a.After)) {
			if (group.Key is { } after) changes.Add((after.ValueEnd, after.ValueEnd, string.Concat(group.Select(a => "," + newLine + indent + a.Text))));
			else changes.Add((kept[0].Start, kept[0].Start, string.Concat(group.Select(a => a.Text + "," + newLine + indent))));
		}
		// A member goes with the comma before it, and those at the beginning with the comma after them.
		var first = members.IndexOf(kept[0]);
		if (first > 0) changes.Add((members[0].Start, kept[0].Start, ""));
		for (int i = first + 1; i < members.Count; i++)
			if (removed.Contains(members[i].Name)) changes.Add((members[i - 1].ValueEnd, members[i].ValueEnd, ""));

		var result = new MemoryStream();
		var position = 0;
		foreach (var (start, end, text) in changes.OrderBy(c => c.Start).ThenBy(c => c.End)) {
			result.Write(bytes, position, start - position);
			result.Write(Encoding.UTF8.GetBytes(text));
			position = end;
		}
		result.Write(bytes, position, bytes.Length - position);
		return Encoding.UTF8.GetString(result.GetBuffer(), 0, (int)result.Length);
	}

	/// <summary>A pair of the object and where it is in the file; a value that is no string has no text.</summary>
	sealed record Member(string Name, string? Text, int Start, int ValueStart, int ValueEnd);

	/// <exception cref="JsonException">The text is not a JSON object.</exception>
	static List<Member> Members(byte[] json)
	{
		var members = new List<Member>();
		if (json.AsSpan().TrimStart(" \t\r\n"u8).IsEmpty) return members;
		// As the IDE reads it.
		var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
		try {
			reader.Read();
			if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("The file is not a JSON object.");
			while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
				var (name, start) = (reader.GetString()!, (int)reader.TokenStartIndex);
				reader.Read();
				var valueStart = (int)reader.TokenStartIndex;
				var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
				reader.Skip();
				members.Add(new Member(name, text, start, valueStart, (int)reader.BytesConsumed));
			}
			while (reader.Read()) { } // reports anything after the object
		} catch (InvalidOperationException ex) { // half of a surrogate pair
			throw new JsonException(ex.Message, ex);
		}
		return members;
	}

	static string IndentOf(byte[] json, int position)
	{
		var start = position;
		while (start > 0 && json[start - 1] is (byte)' ' or (byte)'\t') start--;
		return start > 0 && json[start - 1] == (byte)'\n' ? Encoding.UTF8.GetString(json, start, position - start) : "  ";
	}

	// A text box breaks lines with "\r\n".
	static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

	/// <summary>Escapes only what JSON demands: the encoders of .NET also escape a no-break space or an emoji.</summary>
	static string Quote(string text)
	{
		var result = new StringBuilder("\"");
		foreach (var c in text)
			_ = c switch {
				'"' => result.Append("\\\""),
				'\\' => result.Append("\\\\"),
				'\n' => result.Append("\\n"),
				'\t' => result.Append("\\t"),
				< ' ' => result.Append("\\u").Append(((int)c).ToString("x4")),
				_ => result.Append(c)
			};
		return result.Append('"').ToString();
	}
}
