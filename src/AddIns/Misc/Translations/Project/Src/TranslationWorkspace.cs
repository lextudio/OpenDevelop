using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ICSharpCode.Translations;

/// <summary>A neutral resource file of a translation project, and what the view calls it.</summary>
public sealed record TranslationSource(string Path, string Name)
{
	/// <summary>The culture file for a language, whether it exists or not. The casing of an existing one counts.</summary>
	public string FileFor(string language)
	{
		var folder = System.IO.Path.GetDirectoryName(Path)!;
		if (JsonStringsFormat.IsStringsFile(Path)) {
			var name = System.IO.Path.GetFileName(Path);
			var existing = Directory.Exists(folder) ? Directory.EnumerateDirectories(folder).FirstOrDefault(d => string.Equals(System.IO.Path.GetFileName(d), language, StringComparison.OrdinalIgnoreCase)) : null;
			return System.IO.Path.Combine(existing ?? System.IO.Path.Combine(folder, language), name);
		}
		var file = System.IO.Path.GetFileNameWithoutExtension(Path) + "." + language + ".resx";
		return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.resx").FirstOrDefault(f => string.Equals(System.IO.Path.GetFileName(f), file, StringComparison.OrdinalIgnoreCase)) is { } resx
			? resx : System.IO.Path.Combine(folder, file);
	}
}

/// <summary>How far one source file is, over all languages.</summary>
public sealed record SourceProgress(string Name, string Path, int Entries, int Percent, string Incomplete, string Error);

/// <summary>
/// What a translation project (<c>.transproj</c>) says: the neutral files, the languages and the termbase. The files of one
/// language are one <see cref="TranslatorModel"/>, so that they are listed, searched and checked together, and each is saved
/// where it is. Pure: the IDE gives it what MSBuild evaluated.
/// </summary>
public sealed class TranslationWorkspace
{
	/// <summary>The item type of the neutral files, and the properties of the project.</summary>
	public const string SourceItem = "TranslationSource", LanguagesProperty = "Languages", SourceLanguageProperty = "SourceLanguage", TermbaseProperty = "Termbase";
	public const string ProjectExtension = ".transproj";

	public TranslationWorkspace(string projectFile, IEnumerable<string> sources, string? languages, string? termbase, string? sourceLanguage = null)
	{
		ProjectFile = projectFile;
		SourceLanguage = string.IsNullOrWhiteSpace(sourceLanguage) ? "en" : sourceLanguage.Trim();
		var folder = Path.GetDirectoryName(projectFile) ?? "";
		// A pattern may also find the culture files.
		var files = sources.Select(s => Path.GetFullPath(Path.Combine(folder, s.Replace('\\', Path.DirectorySeparatorChar)))).Where(f => ResourceFormat.CultureOf(f) == null)
			.Where(f => JsonStringsFormat.IsStringsFile(f) || string.Equals(Path.GetExtension(f), ".resx", StringComparison.OrdinalIgnoreCase))
			.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		var names = files.Select(NameOf).ToList();
		Sources = files.Select((f, i) => new TranslationSource(f, names.Count(n => string.Equals(n, names[i], StringComparison.OrdinalIgnoreCase)) == 1 ? names[i] : Path.GetRelativePath(folder, f).Replace('\\', '/')))
			.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
		var listed = (languages ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		Languages = listed.Count > 0 ? listed : Sources.SelectMany(LanguagesOf).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
		TermbasePath = Path.GetFullPath(Path.Combine(folder, string.IsNullOrWhiteSpace(termbase) ? Path.GetFileNameWithoutExtension(projectFile) + Termbase.FileExtension : termbase.Trim().Replace('\\', Path.DirectorySeparatorChar)));
	}

	public string ProjectFile { get; }
	public string Name => Path.GetFileNameWithoutExtension(ProjectFile);
	public string SourceLanguage { get; }
	public IReadOnlyList<TranslationSource> Sources { get; }
	/// <summary>The languages the project names, or those its files have.</summary>
	public IReadOnlyList<string> Languages { get; }
	public string TermbasePath { get; }

	static readonly HashSet<string> CommonFolders = new(StringComparer.OrdinalIgnoreCase) { "src", "source", "project", "properties", "resources" };

	/// <summary>A <c>.resx</c> by its own name; a <c>string-resources.json</c>, which are all called so, by the add-in's folder.</summary>
	static string NameOf(string path)
	{
		if (!JsonStringsFormat.IsStringsFile(path)) return Path.GetFileNameWithoutExtension(path);
		var folders = (Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		return folders.LastOrDefault(f => f.Length > 0 && f[0] != '.' && !CommonFolders.Contains(f)) ?? path;
	}

	static IEnumerable<string> LanguagesOf(TranslationSource source)
	{
		var folder = Path.GetDirectoryName(source.Path)!;
		if (!Directory.Exists(folder)) return [];
		return JsonStringsFormat.IsStringsFile(source.Path)
			? Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, Path.GetFileName(source.Path))).Where(File.Exists).Select(f => JsonStringsFormat.CultureOf(f)).OfType<string>()
			: Directory.EnumerateFiles(folder, "*.resx").Where(f => ResxFormat.CultureOf(f) != null && string.Equals(ResxFormat.NeutralPathOf(f), source.Path, StringComparison.OrdinalIgnoreCase)).Select(f => ResxFormat.CultureOf(f)!);
	}

	/// <summary>What of a language could not be read, by the file's name.</summary>
	public sealed record ReadError(string Name, string Message);

	/// <summary>The file of one source in a language. One that is missing is empty, so that its entries can be translated.</summary>
	/// <param name="text">The culture file's text when it is not the one on disk.</param>
	/// <param name="reviews">The review state when it is not the one on disk.</param>
	/// <exception cref="IOException">A file cannot be read.</exception>
	/// <exception cref="FormatException">A file is broken; shown without its texts it would be saved without them.</exception>
	public static TranslationFile OpenFile(TranslationSource source, string language, string? text = null, TranslationReviews? reviews = null)
	{
		var path = source.FileFor(language);
		var neutral = File.ReadAllText(source.Path);
		text ??= ReadIfExists(path);
		if (JsonStringsFormat.IsStringsFile(path)) {
			if (JsonStringsFormat.ErrorOf(neutral) is { Length: > 0 } neutralError) throw new FormatException(neutralError);
			if (JsonStringsFormat.ErrorOf(text) is { Length: > 0 } error) throw new FormatException(error);
		} else if (text.Length > 0) {
			ResxFormat.ThrowIfBroken(text);
		}
		reviews ??= TranslationReviews.Parse(ReadIfExists(path + TranslationReviews.FileExtension));
		var own = ReadIfExists(path + TranslationGlossary.FileExtension);
		return new TranslationFile(path, source.Name, ResourceFormat.For(path, neutral, language, reviews), text) { Glossary = own.Length == 0 ? null : new TranslationGlossary(own) };
	}

	static string ReadIfExists(string file) => File.Exists(file) ? File.ReadAllText(file) : "";

	/// <summary>The termbase as it is on disk; an empty one when there is none yet.</summary>
	/// <exception cref="FormatException">It is no TBX file.</exception>
	public Termbase OpenTermbase() => new(ReadIfExists(TermbasePath), SourceLanguage);

	/// <summary>Reads all files of a language. A file that cannot be read is left out and named in <paramref name="errors"/>.</summary>
	public TranslatorModel Open(string language, Termbase? termbase, ICollection<ReadError> errors)
	{
		var files = new List<TranslationFile>();
		foreach (var source in Sources) {
			try { files.Add(OpenFile(source, language)); }
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { errors.Add(new ReadError(source.Name, ex.Message)); }
		}
		var model = new TranslatorModel();
		model.Load(files);
		if (termbase != null) model.Glossary = termbase.GlossaryFor(language);
		return model;
	}

	/// <summary>The progress of every language and of every source file.</summary>
	public (IReadOnlyList<LanguageProgress> Languages, IReadOnlyList<SourceProgress> Sources) Progress(CancellationToken cancellationToken = default)
	{
		Termbase? termbase = null;
		try { termbase = OpenTermbase(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { } // the view of a language says so
		var read = Languages.AsParallel().AsOrdered().WithCancellation(cancellationToken).Select(language => {
			var errors = new List<ReadError>();
			var model = Open(language, termbase, errors);
			var progress = new LanguageProgress(ProjectFile, language, model.Total, model.TranslatedCount, model.UntranslatedCount, model.FuzzyCount, model.ProblemCount,
				string.Join("  ", errors.Select(e => e.Name + ": " + e.Message)));
			var bySource = model.AllRows.Where(r => r.State != TranslationState.Obsolete).GroupBy(r => r.File.Name).ToDictionary(g => g.Key, g => (Total: g.Count(), Done: g.Count(r => r.State == TranslationState.Translated)));
			return (Language: language, Progress: progress, BySource: bySource, Errors: errors);
		}).ToList();
		var sources = Sources.Select(source => {
			var counts = read.Select(r => (r.Language, Count: r.BySource.GetValueOrDefault(source.Name))).ToList();
			int total = counts.Sum(c => c.Count.Total), done = counts.Sum(c => c.Count.Done);
			return new SourceProgress(source.Name, source.Path, counts.Select(c => c.Count.Total).DefaultIfEmpty().Max(), total == 0 ? 100 : (int)(100L * done / total),
				string.Join(", ", counts.Where(c => c.Count.Done < c.Count.Total).Select(c => c.Language)), string.Join("  ", read.SelectMany(r => r.Errors.Where(e => e.Name == source.Name)).Select(e => e.Message).Distinct()));
		}).ToList();
		return (read.Select(r => r.Progress).ToList(), sources);
	}
}
