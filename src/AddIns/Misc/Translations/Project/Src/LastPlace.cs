using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Core;
using LeXtudio.Translation;

namespace ICSharpCode.Translations;

/// <summary>What the list of a language showed last, so that the work goes on there the next time. It is kept with the user's settings of the project.</summary>
/// <param name="Entry">The name of the selected entry, in the file named <paramref name="EntryFile"/>.</param>
/// <param name="File">The file whose entries were listed; "" for all.</param>
sealed record LastPlace(string EntryFile, string Entry, string File, int Filter, bool HidesReviewed, bool StartsHere)
{
	const string Key = "Translator.LastPlace.", LanguageKey = "Translator.LastLanguage";

	public static string LanguageOf(Properties settings) => settings.Get(LanguageKey, "");

	public static LastPlace? Of(Properties settings, string language)
	{
		if (!settings.Contains(Key + language)) return null;
		var place = settings.NestedProperties(Key + language);
		return new(place.Get(nameof(EntryFile), ""), place.Get(nameof(Entry), ""), place.Get(nameof(File), ""), place.Get(nameof(Filter), 0), place.Get(nameof(HidesReviewed), false), place.Get(nameof(StartsHere), false));
	}

	public void Keep(Properties settings, string language)
	{
		settings.Set(LanguageKey, language);
		var place = settings.NestedProperties(Key + language);
		place.Set(nameof(EntryFile), EntryFile);
		place.Set(nameof(Entry), Entry);
		place.Set(nameof(File), File);
		place.Set(nameof(Filter), Filter);
		place.Set(nameof(HidesReviewed), HidesReviewed);
		place.Set(nameof(StartsHere), StartsHere);
	}

	/// <summary>The entry in the list, or the next one that is listed when it is not any more, such as a reviewed one.</summary>
	public TranslatorRow? FindIn(IReadOnlyList<TranslatorRow> all, IEnumerable<TranslatorRow> listed)
	{
		var rows = listed.ToHashSet();
		var found = false;
		foreach (var row in all) {
			found |= row.Context == Entry && row.File.Name == EntryFile;
			if (found && rows.Contains(row)) return row;
		}
		return null;
	}
}
