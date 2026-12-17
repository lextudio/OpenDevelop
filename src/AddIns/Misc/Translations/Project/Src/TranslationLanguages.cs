using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ICSharpCode.Translations;

/// <summary>How far one language of a resource or a catalogue is.</summary>
public sealed record LanguageProgress(string Path, string Language, int Total, int Translated, int Untranslated, int Fuzzy, int Problems, string Error = "")
{
	/// <summary>The language's name after its code, as "fr - French".</summary>
	public string DisplayName => NameOf(Language);

	public static string NameOf(string language)
	{
		// predefinedOnly: gettext also has names that .NET does not know.
		try { return language + " - " + CultureInfo.GetCultureInfo(language.Replace('_', '-'), true).DisplayName; }
		catch (CultureNotFoundException) { return language; }
	}

	/// <summary>Rounded down, so that 100% means all.</summary>
	public string Percent => Error.Length > 0 ? "" : (Total == 0 ? 100 : 100 * Translated / Total) + "%";

	public static LanguageProgress Of(string path, TranslatorModel model)
		=> new(path, TranslationLanguages.LanguageOf(path), model.Total, model.TranslatedCount, model.UntranslatedCount, model.FuzzyCount, model.ProblemCount);
}

/// <summary>The translations of one source: the culture files of a neutral <c>.resx</c>, or the <c>.po</c> files of a folder.</summary>
public static class TranslationLanguages
{
	/// <summary>The code in the file's name: "fr" for <c>Form1.fr.resx</c> and <c>fr.po</c>.</summary>
	public static string LanguageOf(string path) => ResxFormat.CultureOf(path) ?? Path.GetFileNameWithoutExtension(path);

	/// <summary>The files of all languages, the given one included, in the order of their codes.</summary>
	public static IReadOnlyList<string> FilesOf(string path)
	{
		var folder = Path.GetDirectoryName(path);
		if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return Array.Empty<string>();
		IEnumerable<string> files;
		if (ResxFormat.CultureOf(path) != null) {
			var neutral = ResxFormat.NeutralPathOf(path);
			files = Directory.EnumerateFiles(folder, "*.resx").Where(f => ResxFormat.CultureOf(f) != null && string.Equals(ResxFormat.NeutralPathOf(f), neutral, StringComparison.OrdinalIgnoreCase));
		} else if (string.Equals(Path.GetExtension(path), ".po", StringComparison.OrdinalIgnoreCase)) {
			files = Directory.EnumerateFiles(folder, "*.po");
		} else {
			return Array.Empty<string>();
		}
		return files.OrderBy(LanguageOf, StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>Reads a file as the translator shows it, with its review state and glossary.</summary>
	/// <exception cref="IOException">A file cannot be read.</exception>
	public static TranslatorModel Open(string path)
	{
		var model = new TranslatorModel();
		if (ResxFormat.CultureOf(path) is { } culture) {
			TranslationReviews? reviews;
			try { reviews = TranslationReviews.Parse(ReadIfExists(path + TranslationReviews.FileExtension)); }
			catch (FormatException) { reviews = null; } // the translator says so when the file is opened
			model.SetFormat(new ResxFormat(ReadIfExists(ResxFormat.NeutralPathOf(path)), culture, reviews));
			model.Glossary = new TranslationGlossary(ReadIfExists(path + TranslationGlossary.FileExtension));
		}
		model.Load(File.ReadAllText(path));
		return model;

		static string ReadIfExists(string file) => File.Exists(file) ? File.ReadAllText(file) : "";
	}

	/// <summary>The progress of one file; a file that cannot be read has only an <see cref="LanguageProgress.Error"/>.</summary>
	public static LanguageProgress Read(string path)
	{
		try {
			return LanguageProgress.Of(path, Open(path));
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return new LanguageProgress(path, LanguageOf(path), 0, 0, 0, 0, 0, ex.Message);
		}
	}
}
