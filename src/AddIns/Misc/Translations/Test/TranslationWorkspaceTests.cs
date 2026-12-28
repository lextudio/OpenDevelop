using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslationWorkspaceTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("translations").FullName;

	public void Dispose() => Directory.Delete(folder, true);

	string Write(string path, string text)
	{
		path = Path.Combine(folder, path);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	static string Resx(string name, string value) => $"<root>\n  <data name=\"{name}\" xml:space=\"preserve\">\n    <value>{value}</value>\n  </data>\n</root>\n";

	// The IDE's texts and two add-ins, one of which has no French yet.
	TranslationWorkspace Workspace(string languages = "de;fr")
	{
		Write("data/Texts.resx", Resx("Menu", "Open project"));
		Write("data/Texts.fr.resx", Resx("Menu", "Ouvrir le projet"));
		Write("src/Git/Project/.vsextension/string-resources.json", "{\n  \"Menu\": \"Open project\",\n  \"Commit\": \"Commit\"\n}\n");
		Write("src/Git/Project/.vsextension/fr/string-resources.json", "{\n  \"Menu\": \"Ouvrir projets\",\n  \"Commit\": \"Valider\"\n}\n");
		Write("src/Chat/.vsextension/string-resources.json", "{\n  \"Ask\": \"Ask about the project\"\n}\n");
		return new TranslationWorkspace(Path.Combine(folder, "All.transproj"), [@"data\Texts.resx", "data/Texts.fr.resx", "src/Git/Project/.vsextension/string-resources.json", "src/Chat/.vsextension/string-resources.json", "readme.txt"], languages, null);
	}

	static TranslatorModel Open(TranslationWorkspace workspace, string language, Termbase? terms = null)
	{
		var errors = new List<TranslationWorkspace.ReadError>();
		var model = workspace.Open(language, terms, errors);
		Assert.Empty(errors);
		return model;
	}

	static Termbase Terms(params Term[] french)
	{
		var terms = new Termbase();
		terms.SetTerms(terms.Add("project"), "fr", french);
		return terms;
	}

	[Fact]
	public void TheProject_NamesItsFilesAndLanguages()
	{
		var workspace = Workspace();
		Assert.Equal(new[] { "Chat", "Git", "Texts" }, workspace.Sources.Select(s => s.Name));
		Assert.Equal(new[] { "de", "fr" }, workspace.Languages);
		Assert.Equal(new[] { "fr" }, Workspace("").Languages); // none named: those there are
		Assert.Equal(Path.Combine(folder, "All.tbx"), workspace.TermbasePath);
		Assert.Equal(Path.Combine(folder, "data", "Texts.de.resx"), workspace.Sources[2].FileFor("de"));
	}

	[Fact]
	public void FilesWithTheSameName_AreCalledByTheirPaths()
	{
		var a = Write("a/Forms/Texts.resx", Resx("a", "A"));
		var b = Write("b/Forms/Texts.resx", Resx("a", "A"));
		Assert.Equal(new[] { "a/Forms/Texts.resx", "b/Forms/Texts.resx" }, new TranslationWorkspace(Path.Combine(folder, "All.transproj"), [a, b], "fr", null).Sources.Select(s => s.Name));
	}

	[Fact]
	public void AllFilesOfALanguage_AreOneList_AndEachIsWrittenByItself()
	{
		var model = Open(Workspace(), "fr");
		Assert.Equal(new[] { "Chat Ask", "Git Menu", "Git Commit", "Texts Menu" }, model.AllRows.Select(r => r.File.Name + " " + r.Context));
		Assert.Equal((4, 3, 1), (model.Total, model.TranslatedCount, model.UntranslatedCount));
		model.FileName = "Git";
		Assert.Equal(2, model.VisibleRows.Count);
		model.FileName = null;

		// The same source in two files.
		Assert.Equal(2, model.AllRows.Count(r => r.Problems.Any(p => p.Kind == TranslationProblemKind.Inconsistent)));
		model.AllRows[1].Translation = "Ouvrir le projet";
		Assert.Equal(0, model.ProblemCount);
		Assert.Equal(new[] { "Git" }, model.Files.Where(f => f.IsDirty).Select(f => f.Name));
		Assert.Contains("\"Menu\": \"Ouvrir le projet\"", model.Files[1].ToText());
		Assert.Equal(1, model.Files[1].Reviews!.Count);
		Assert.Equal(0, model.Files[2].Reviews!.Count);

		// A file that is not there yet.
		model.AllRows[0].Translation = "Interroger";
		Assert.Equal("{\n  \"Ask\": \"Interroger\"\n}\n", model.Files[0].ToText());
		model.Files[0].MarkSaved();
		Assert.False(model.Files[0].IsDirty);
		Assert.True(model.IsDirty);
	}

	[Fact]
	public void ANewResx_IsAWholeFile()
	{
		var model = Open(Workspace(), "de");
		model.AllRows.Single(r => r.File.Name == "Texts").Translation = "Projekt öffnen";
		Assert.Contains("ResXResourceReader", model.Files[2].ToText());
		Assert.Contains("<value>Projekt öffnen</value>", model.Files[2].ToText());
	}

	[Fact]
	public void ATermIsLinkedToTheEntriesThatUseIt()
	{
		var model = Open(Workspace(), "fr", Terms(new Term("projet", TermStatus.Preferred), new Term("solution", TermStatus.Deprecated)));
		var use = Assert.Single(model.TermUses());
		Assert.Equal(("project", 3, 0), (use.Term.Source, use.Count, use.WrongCount));
		Assert.Equal(new[] { "Ask", "Menu", "Menu" }, model.RowsWith("c-project").Select(r => r.Context));
		Assert.Empty(model.AllRows.Single(r => r.Context == "Commit").Terms);
		model.AllRows[1].Translation = "Ouvrir la solution";
		Assert.Equal(1, model.TermUses()[0].WrongCount);
	}

	[Fact]
	public void AChangedTerm_ListsTheEntriesToChange_AndKeepsTheirCapitals()
	{
		var model = Open(Workspace(), "fr", Terms(new Term("projet", TermStatus.Preferred)));
		model.AllRows[3].Translation = "Projet à ouvrir";
		model.Glossary = Terms(new Term("dossier", TermStatus.Preferred)).GlossaryFor("fr");
		Assert.Equal(2, model.TermUses()[0].WrongCount);
		model.ConceptId = "c-project";
		var found = model.PreviewReplacements("projet", "dossier", false, true);
		Assert.Equal(new[] { "Ouvrir dossiers", "Dossier à ouvrir" }, found.Select(r => r.Replacement));
		Assert.All(found, r => Assert.True(r.IsReplacementSelected));
		Assert.Equal(2, model.ApplyReplacements());
		Assert.Equal(0, model.TermUses()[0].WrongCount);
	}

	[Theory]
	[InlineData("Projektordner öffnen", "Projektverzeichnis öffnen")]
	[InlineData("Ordner und Projektmappenordner", "Verzeichnis und Projektmappenverzeichnis")]
	[InlineData("MeinOrdner", "MeinVerzeichnis")]
	public void InACompound_TheReplacementHasTheLetterOfTheOldWord(string text, string expected)
	{
		var model = Open(Workspace(), "fr", Terms());
		model.AllRows[3].Translation = text;
		Assert.Equal(expected, Assert.Single(model.PreviewReplacements("Ordner", "Verzeichnis", false, true)).Replacement);
	}

	[Fact]
	public void AFilesOwnTerm_GoesBeforeTheProjects()
	{
		var workspace = Workspace();
		Write("src/Git/Project/.vsextension/fr/string-resources.json.glossary", "project = dossier");
		var model = Open(workspace, "fr", Terms(new Term("projet", TermStatus.Preferred)));
		Assert.Equal(new[] { "Git" }, model.AllRows.Where(r => r.Problems.Any(p => p.Kind == TranslationProblemKind.Terminology)).Select(r => r.File.Name));
	}

	[Fact]
	public void AReference_IsShownForTheSameFile()
	{
		var workspace = Workspace();
		var model = Open(workspace, "de");
		model.SetReference(Open(workspace, "fr"));
		Assert.Equal(new[] { "", "Ouvrir projets", "Valider", "Ouvrir le projet" }, model.AllRows.Select(r => r.Reference));
	}

	[Fact]
	public void ABrokenFile_IsLeftOutAndNamed()
	{
		var workspace = Workspace();
		Write("src/Git/Project/.vsextension/fr/string-resources.json", "{ \"Menu\": ");
		var errors = new List<TranslationWorkspace.ReadError>();
		Assert.Equal(new[] { "Chat", "Texts" }, workspace.Open("fr", null, errors).Files.Select(f => f.Name));
		Assert.Equal("Git", Assert.Single(errors).Name);
	}

	[Fact]
	public void Progress_IsCountedByLanguageAndByFile()
	{
		var (languages, sources) = Workspace().Progress(TestContext.Current.CancellationToken);
		Assert.Equal(new[] { "de 0/4", "fr 3/4" }, languages.Select(l => $"{l.Language} {l.Translated}/{l.Total}"));
		Assert.Equal(new[] { "Chat 1 0% de, fr", "Git 2 50% de", "Texts 1 50% de" }, sources.Select(s => $"{s.Name} {s.Entries} {s.Percent}% {s.Incomplete}"));
	}
}
