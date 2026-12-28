using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ICSharpCode.Translations;

/// <summary>What a translator decided about one translation. It holds for the two texts it was decided on, kept as hashes.</summary>
public sealed record TranslationReview(string Source, string Translation, bool Unconfirmed, IReadOnlyList<string> Accepted)
{
	/// <summary>Who made the translation. This and who checked it is known only where an <see cref="XliffFile"/> keeps it.</summary>
	public TranslationOrigin Origin { get; init; } = TranslationOrigin.Unknown;
	public ReviewLevel Level { get; init; }
	public string Reviewer { get; init; } = "";
	/// <summary>The translation that was made at the same time in the other file, and what else was noted.</summary>
	public string Other { get; init; } = "";
	public string Note { get; init; } = "";
}

/// <summary>
/// The review state of a culture resource file, which has no place for it itself: a file beside it (<c>Form1.fr.resx.review</c>)
/// that can be shared under version control, with one line per entry in the order of the names so that changes merge. It has
/// entries only for translations made, confirmed or accepted in the translator; for any other nothing is known.
/// </summary>
public sealed class TranslationReviews
{
	public const string FileExtension = ".review";

	static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	readonly SortedDictionary<string, TranslationReview> entries = new(StringComparer.Ordinal);

	/// <summary>Whether there are changes since the last <see cref="MarkSaved"/>.</summary>
	public bool IsDirty { get; private set; }
	public int Count => entries.Count;
	/// <summary>Whether an <see cref="XliffFile"/> keeps the state, which has a place for who made and checked a translation.</summary>
	public bool KeepsOrigins { get; init; }

	/// <summary>Sets what the file that keeps the state says.</summary>
	internal void Load(string name, TranslationReview review) => entries[name] = review;

	/// <exception cref="FormatException">The text is not a review file.</exception>
	public static TranslationReviews Parse(string text)
	{
		var reviews = new TranslationReviews();
		if (string.IsNullOrWhiteSpace(text)) return reviews;
		try {
			using var document = JsonDocument.Parse(text);
			foreach (var property in document.RootElement.GetProperty("entries").EnumerateObject()) {
				var value = property.Value;
				reviews.entries[property.Name] = new TranslationReview(value.GetProperty("source").GetString() ?? "", value.GetProperty("translation").GetString() ?? "",
					value.TryGetProperty("unconfirmed", out var unconfirmed) && unconfirmed.GetBoolean(),
					value.TryGetProperty("accepted", out var accepted) ? accepted.EnumerateArray().Select(a => a.GetString() ?? "").ToArray() : Array.Empty<string>());
			}
		} catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) {
			throw new FormatException(ex.Message, ex);
		}
		return reviews;
	}

	public string ToText()
	{
		var lines = entries.Select(e => {
			var value = new Dictionary<string, object> { ["source"] = e.Value.Source, ["translation"] = e.Value.Translation };
			if (e.Value.Unconfirmed) value["unconfirmed"] = true;
			if (e.Value.Accepted.Count > 0) value["accepted"] = e.Value.Accepted;
			return "    " + JsonSerializer.Serialize(e.Key, Options) + ": " + JsonSerializer.Serialize(value, Options);
		});
		return "{\n  \"version\": 1,\n  \"entries\": {\n" + string.Join(",\n", lines) + "\n  }\n}\n";
	}

	public void MarkSaved() => IsDirty = false;

	/// <summary>The review of a name if it was made for this translation; null when the translation was changed elsewhere since.</summary>
	internal TranslationReview? Find(string name, string translation)
		=> entries.TryGetValue(name, out var review) && review.Translation == Hash(translation) ? review : null;

	internal void Set(string name, string source, string translation, bool unconfirmed, IReadOnlyList<string> accepted, TranslationOrigin? origin = null, ReviewLevel level = ReviewLevel.None, string reviewer = "")
	{
		var review = new TranslationReview(Hash(source), Hash(translation), unconfirmed, accepted) { Origin = origin ?? TranslationOrigin.Unknown, Level = level, Reviewer = reviewer };
		if (entries.TryGetValue(name, out var old) && old.Source == review.Source && old.Translation == review.Translation
			&& old.Unconfirmed == unconfirmed && old.Accepted.SequenceEqual(accepted) && old.Origin == review.Origin && old.Level == level && old.Reviewer == reviewer) return;
		entries[name] = review;
		IsDirty = true;
	}

	/// <summary>Carries a review over to a changed translation: what was unconfirmed, or made for an older source, still is. What
	/// was accepted was accepted for the old text.</summary>
	internal void Rewrite(string name, string oldTranslation, string translation)
	{
		if (Find(name, oldTranslation) is not { } review) return;
		entries[name] = review with { Translation = Hash(translation), Accepted = Array.Empty<string>(), Level = ReviewLevel.None, Reviewer = "" };
		IsDirty = true;
	}

	internal void Remove(string name) { if (entries.Remove(name)) IsDirty = true; }

	/// <summary>Line breaks do not count: they depend on how a file was checked out.</summary>
	internal static string Hash(string text)
		=> Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))), 0, 6).ToLowerInvariant();
}
