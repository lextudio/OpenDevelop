using System;
using System.IO;
using System.Linq;
using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslationLanguagesTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("translations").FullName;

	public void Dispose() => Directory.Delete(folder, true);

	string Write(string name, string text)
	{
		var path = Path.Combine(folder, name);
		File.WriteAllText(path, text);
		return path;
	}

	static string Resx(params (string Name, string Value)[] strings)
		=> "<root>" + string.Concat(strings.Select(s => $"<data name=\"{s.Name}\"><value>{s.Value}</value></data>")) + "</root>";

	[Fact]
	public void CultureFiles_OfTheSameNeutralFile_AreListedWithTheirProgress()
	{
		Write("Form1.resx", Resx(("a", "Open {0}"), ("b", "Close"), ("c", "Save")));
		var french = Write("Form1.fr.resx", Resx(("a", "Ouvrir"), ("b", "Fermer")));
		Write("Form1.de.resx", Resx(("a", "{0} öffnen"), ("b", "Schließen"), ("c", "Speichern")));
		Write("Form1.Designer.resx", Resx());
		Write("Form2.fr.resx", Resx());
		Write("Form1.fr.resx.glossary", "Close = Clore");

		var files = TranslationLanguages.FilesOf(french);
		Assert.Equal(new[] { "Form1.de.resx", "Form1.fr.resx" }, files.Select(Path.GetFileName));
		var progress = files.Select(TranslationLanguages.Read).ToList();
		Assert.Equal(new[] { "100%", "66%" }, progress.Select(p => p.Percent));
		Assert.Equal((3, 2, 1, 2), (progress[1].Total, progress[1].Translated, progress[1].Untranslated, progress[1].Problems));
		Assert.StartsWith("de - ", progress[0].DisplayName);
	}

	[Fact]
	public void PoFiles_OfAFolder_AreListed_AndAMissingFileIsAnError()
	{
		var french = Write("fr.po", "msgid \"\"\nmsgstr \"\"\n\n#, fuzzy\nmsgid \"Close\"\nmsgstr \"Ferme\"\n");
		Write("notalanguage.po", "");
		Assert.Equal(new[] { "fr", "notalanguage" }, TranslationLanguages.FilesOf(french).Select(TranslationLanguages.LanguageOf));
		Assert.Equal(1, TranslationLanguages.Read(french).Fuzzy);
		var missing = TranslationLanguages.Read(Path.Combine(folder, "de.po"));
		Assert.NotEqual("", missing.Error);
		Assert.Equal("", missing.Percent);
		Assert.Empty(TranslationLanguages.FilesOf(Path.Combine(folder, "Form1.resx")));
	}

	[Fact]
	public void AReference_ShowsTheOtherLanguage_AndOutlivesALoad()
	{
		Write("Form1.resx", Resx(("a", "Open"), ("b", "Close")));
		var model = TranslationLanguages.Open(Write("Form1.fr.resx", Resx(("a", "Ouvrir"))));
		model.SetReference(TranslationLanguages.Open(Write("Form1.de.resx", Resx(("a", "Öffnen")))));
		Assert.Equal(new[] { "Öffnen", "" }, model.AllRows.Select(r => r.Reference));
		model.Load(Resx());
		Assert.Equal("Öffnen", model.Find("Open")!.Reference);
		model.SetReference(null);
		Assert.Equal("", model.Find("Open")!.Reference);
	}

	[Fact]
	public void ANameThatIsThereTwice_DoesNotStopTheTranslator()
	{
		Write("Form1.resx", Resx(("a", "Open")));
		Assert.Equal("Ouvrir", TranslationLanguages.Open(Write("Form1.fr.resx", Resx(("a", "Ouvrir"), ("a", "Ouvre")))).Find("Open")!.Translation);
	}
}
