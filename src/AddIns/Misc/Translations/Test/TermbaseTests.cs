using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TermbaseTests
{
	static Term Preferred(string text) => new(text, TermStatus.Preferred);

	[Fact]
	public void AConcept_IsWrittenAsTbx_AndReadAgain()
	{
		var terms = new Termbase();
		var id = terms.Add("project item");
		terms.SetDefinition(id, "A file of a project.");
		terms.SetTerms(id, "fr", [Preferred("élément de projet"), new Term("élément", TermStatus.Admitted), new Term("éléments de projet", TermStatus.Form), new Term("item", TermStatus.Deprecated)]);
		terms.SetTerms(id, "de", [Preferred("Projektelement")]);
		var text = terms.ToText();
		Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<tbx type=\"TBX-Basic\" style=\"dca\" xml:lang=\"en\" xmlns=\"urn:iso:std:iso:30042:ed-2\">", text);
		// The source language first, then the others by their codes.
		Assert.Equal(new[] { "en", "de", "fr" }, System.Text.RegularExpressions.Regex.Matches(text, "langSec xml:lang=\"(.*?)\"").Select(m => m.Groups[1].Value));

		var again = new Termbase(text);
		var concept = Assert.Single(again.Concepts);
		Assert.Equal(("c-project-item", "A file of a project."), (concept.Id, concept.Definition));
		Assert.Equal(terms.Concepts[0].In("fr"), concept.In("FR"));
		Assert.Equal(text, again.ToText());
		Assert.Equal("c-project-item-2", again.Add("Project Item"));
		again.SetTerms(id, "de", []);
		again.SetDefinition(id, "");
		Assert.Equal(new[] { "en", "fr" }, again.Concepts[0].Terms.Keys);
		again.Remove(id);
		Assert.Equal("c-project-item-2", Assert.Single(again.Concepts).Id);
	}

	[Fact]
	public void WhatElseTheFileSays_StaysWhenATermChanges()
	{
		var terms = new Termbase("""
			<tbx type="TBX-Basic" style="dca" xml:lang="en" xmlns="urn:iso:std:iso:30042:ed-2"><tbxHeader/><text><body><conceptEntry id="c1"><descrip type="subjectField">software</descrip>
			<langSec xml:lang="en"><termSec><term>folder</term><termNote type="partOfSpeech">noun</termNote></termSec></langSec>
			<langSec xml:lang="fr"><termSec><term>dossier</term><termNote type="partOfSpeech">noun</termNote></termSec></langSec></conceptEntry></body></text></tbx>
			""");
		terms.SetTerms("c1", "fr", [Preferred("dossier"), new Term("répertoire", TermStatus.Deprecated)]);
		var text = terms.ToText();
		Assert.Contains("subjectField", text);
		Assert.Equal(3, text.Split("partOfSpeech").Length);
		Assert.Equal(new[] { Preferred("dossier"), new Term("répertoire", TermStatus.Deprecated) }, new Termbase(text).Concepts[0].In("fr"));
	}

	[Fact]
	public void AChange_KeepsTheFormOfTheFile()
	{
		var terms = new Termbase();
		var id = terms.Add("folder");
		terms.SetTerms(id, "de", [Preferred("Ordner")]);
		terms.SetTerms(id, "fr", [Preferred("dossier")]);
		var before = terms.ToText();
		var read = new Termbase(before);
		Assert.Equal(before, read.ToText());
		read.SetTerms(id, "de", [Preferred("Verzeichnis")]);
		read.SetTerms(id, "es", [Preferred("carpeta")]);
		read.SetTerms(id, "es", []);
		Assert.Equal(before.Replace("Ordner", "Verzeichnis"), read.ToText());
	}

	[Theory]
	[InlineData("<tbx>")]
	[InlineData("<other/>")]
	public void WhatIsNoTbx_IsRefused(string text) => Assert.Throws<FormatException>(() => new Termbase(text));

	// Microsoft's terminology: the older layout, with a DTD and the languages of regions.
	const string Older = """
		<?xml version='1.0' encoding="UTF-8"?><!DOCTYPE martif SYSTEM "TBXcoreStructV02.dtd">
		<martif type="TBX" xml:lang="en-US"><martifHeader/><text><body>
		<termEntry id="1_1"><langSet xml:lang="en-US"><descripGrp><descrip type="definition">A container of files.</descrip></descripGrp><ntig><termGrp><term id="1">folder</term><termNote type="partOfSpeech">Noun</termNote></termGrp></ntig></langSet><langSet xml:lang="fr-FR"><ntig><termGrp><term id="2">dossier</term></termGrp></ntig></langSet></termEntry>
		<termEntry id="2_1"><langSet xml:lang="en-US"><ntig><termGrp><term id="3">solution</term></termGrp></ntig></langSet><langSet xml:lang="fr-FR"><ntig><termGrp><term id="4">autre</term></termGrp></ntig></langSet></termEntry>
		<termEntry id="3_1"><langSet xml:lang="en-US"><ntig><termGrp><term id="5">bandwidth</term></termGrp></ntig></langSet><langSet xml:lang="fr-FR"><ntig><termGrp><term id="6">bande passante</term></termGrp></ntig></langSet></termEntry>
		</body></text></martif>
		""";

	[Fact]
	public void Import_TakesWhatIsWanted_AndLeavesWhatIsThere()
	{
		var terms = new Termbase();
		terms.SetTerms(terms.Add("Solution"), "fr", [Preferred("solution")]);
		Assert.Equal(1, terms.Import(new Termbase(Older), word => word != "bandwidth", ["de", "fr"]));
		Assert.Equal("Solution: solution; folder: dossier", string.Join("; ", terms.Concepts.Select(c => c.In("en")[0].Text + ": " + c.In("fr")[0].Text)));
		Assert.Equal("A container of files.", terms.Concepts[1].Definition);
		Assert.Equal(0, terms.Import(new Termbase(Older), word => word != "bandwidth", ["de", "fr"]));
	}

	[Theory]
	[InlineData("Solution", true)]
	[InlineData("solution item", true)]
	[InlineData("folder", true)]
	[InlineData("fold", false)]
	[InlineData("read-only file", true)]
	public void AWordIsUsed_AsAWhole(string word, bool expected)
		=> Assert.Equal(expected, Termbase.UsedIn(["Add &solution items...", "Folders of {0}", "a read-only file"])(word));

	[Theory]
	[InlineData("fr-FR", "fr")]
	[InlineData("zh-CN", "zh-Hans")]
	[InlineData("zh-TW", "zh-Hant")]
	[InlineData("PT-BR", "pt-br")]
	[InlineData("pt-PT", "pt")]
	[InlineData("ja", null)]
	[InlineData("no such", null)]
	public void ALanguage_IsFoundByItsRegion(string code, string? expected)
		=> Assert.Equal(expected, Termbase.MatchLanguage(code, ["fr", "zh-Hans", "zh-Hant", "pt", "pt-br"]));

	[Fact]
	public void AGlossary_AcceptsFormsAndProposesOnlyTheTerm()
	{
		var terms = new Termbase();
		var id = terms.Add("project");
		terms.SetTerms(id, "en", [Preferred("project"), new Term("assembly project", TermStatus.Admitted)]);
		terms.SetTerms(id, "ru", [Preferred("проект"), new Term("проекц", TermStatus.Form), new Term("план", TermStatus.Deprecated)]);
		var glossary = terms.GlossaryFor("ru");
		Assert.Equal(new[] { "assembly project", "project" }, glossary.Terms.Select(t => t.Source));
		Assert.Empty(glossary.Check("Open the project", "Открыть проекцию"));
		Assert.Equal("план → проект", Assert.Single(glossary.Check("Open the project", "Открыть план")).Detail);
		Assert.Equal("project → проект", Assert.Single(glossary.Check("Open the project", "Открыть")).Detail);
		Assert.Empty(terms.GlossaryFor("fr").Check("Open the project", "Ouvrir")); // nothing is said about French
	}
}
