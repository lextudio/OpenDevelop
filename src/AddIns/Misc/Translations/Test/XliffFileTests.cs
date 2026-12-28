using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.Translations;
using Xunit;

namespace ICSharpCode.Translations.Tests;

public class XliffFileTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("xliff").FullName;
	public void Dispose() => Directory.Delete(folder, true);

	static string Resx(params (string Name, string Text)[] entries)
		=> new XDocument(new XElement("root", entries.Select(e => new XElement("data", new XAttribute("name", e.Name), new XAttribute(XNamespace.Xml + "space", "preserve"), new XElement("value", e.Text))))).ToString();

	string Neutral => Path.Combine(folder, "Texts.resx");
	string German => Path.Combine(folder, "Texts.de.resx");
	string Xliff => Path.Combine(folder, "xliff", "de.xlf");

	void Write(string path, params (string, string)[] entries) => File.WriteAllText(path, Resx(entries));
	TranslationWorkspace Workspace() => new(Path.Combine(folder, "P.transproj"), ["Texts.resx"], "de", null, null, "xliff");

	XliffChanges Sync(bool writes = false, TranslationOrigin? origin = null, Termbase? termbase = null)
	{
		var errors = new System.Collections.Generic.List<TranslationWorkspace.ReadError>();
		var changes = Workspace().Synchronize("de", termbase, writes, errors, origin).Changes;
		Assert.Empty(errors);
		return changes;
	}

	TranslatorModel Open()
	{
		var errors = new System.Collections.Generic.List<TranslationWorkspace.ReadError>();
		var model = Workspace().Open("de", null, errors);
		Assert.Empty(errors);
		return model;
	}

	void EditXliff(string from, string to)
	{
		var text = File.ReadAllText(Xliff);
		Assert.Contains(from, text);
		File.WriteAllText(Xliff, text.Replace(from, to));
	}

	string GermanOf(string name) => XDocument.Load(German).Descendants("data").Single(d => (string?)d.Attribute("name") == name).Element("value")!.Value;

	[Fact]
	public void TheFirstFile_HasAllTexts_AndTheSecondTimeNothingChanges()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close  \n line"), ("C", "Not yet"));
		Write(German, ("A", "Öffnen"), ("B", " <Schließen> &  \n Zeile "));
		var changes = Sync(origin: new TranslationOrigin(Tool: "Claude"));
		Assert.Equal((3, 0, 0), (changes.Added, changes.Changed, changes.Removed));
		var text = File.ReadAllText(Xliff);
		var written = File.GetLastWriteTimeUtc(Xliff);
		var xlf = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
		XNamespace ns = "urn:oasis:names:tc:xliff:document:2.0";
		Assert.Equal(["translated", "translated", "initial"], xlf.Descendants(ns + "segment").Select(s => (string?)s.Attribute("state")));
		Assert.Equal(["Öffnen", " <Schließen> &  \n Zeile "], xlf.Descendants(ns + "target").Select(t => t.Value));
		Assert.Equal("../Texts.resx", (string?)xlf.Descendants(ns + "file").Single().Attribute("original"));

		changes = Sync();
		Assert.Equal((0, 0, 0, 0), (changes.Added, changes.Changed, changes.Removed, changes.Taken));
		Assert.Equal(text, File.ReadAllText(Xliff));
		Assert.Equal(written, File.GetLastWriteTimeUtc(Xliff));
		Assert.Equal("Claude", Open().Find("Open")!.Origin.Tool);
	}

	[Fact]
	public void AnEditInTheXliffFile_GoesIntoTheProgramFile()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"));
		Write(German, ("A", "Öffnen"));
		Sync();
		EditXliff(">Öffnen<", ">Aufmachen<");
		// Reading does not write it, but the list has it.
		Assert.Equal(1, Sync().Taken);
		Assert.Equal("Öffnen", GermanOf("A"));
		Assert.Equal("Aufmachen", Open().Find("Open")!.Translation);
		Assert.Equal(1, Sync(writes: true).Taken);
		Assert.Equal("Aufmachen", GermanOf("A"));
		Assert.Equal(0, Sync(writes: true).Taken);
	}

	[Fact]
	public void AnEditInTheProgramFile_GoesIntoTheXliffFile_AndIsNotReviewed()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"));
		Write(German, ("A", "Öffnen"), ("B", "Zu"));
		Sync(origin: new TranslationOrigin("Anna"));
		var model = Open();
		model.UserName = "Bernd";
		model.Find("Open")!.MarkReviewed();
		Save(model);
		Assert.Equal((ReviewLevel.Done, "Bernd", "Anna"), Known("Open"));

		Write(German, ("A", "Aufmachen"), ("B", "Zu"));
		var changes = Sync(writes: true);
		Assert.Equal((1, 0, 0), (changes.Changed, changes.Taken, changes.ToCheck));
		Assert.Equal((ReviewLevel.None, "", ""), Known("Open"));
		Assert.Equal((ReviewLevel.None, "", "Anna"), Known("Close"));
		Assert.Equal("Aufmachen", GermanOf("A"));

		(ReviewLevel, string, string) Known(string source) { var row = Open().Find(source)!; return (row.Level, row.Reviewer, row.Origin.Person); }
	}

	[Fact]
	public void ATextThatAnotherToolChanged_LosesTheOriginAndTheReviewOfTheOldOne()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"));
		Write(German, ("A", "Öffnen"), ("B", "Zu"));
		Sync(origin: new TranslationOrigin(Tool: "Claude"));
		var model = Open();
		model.UserName = "Bernd";
		model.Find("Open")!.MarkReviewed();
		model.Find("Close")!.MarkReviewed();
		Save(model);
		EditXliff(">Öffnen<", ">Aufmachen<");
		var row = Open().Find("Open")!;
		Assert.Equal(("Aufmachen", ReviewLevel.None, "", TranslationOrigin.Unknown, TranslationState.Translated), (row.Translation, row.Level, row.Reviewer, row.Origin, row.State));
		Assert.Equal(1, Sync(writes: true).Taken);
		Assert.Equal(ReviewLevel.None, Open().Find("Open")!.Level);
		Assert.Single(File.ReadAllText(Xliff).Split("revPerson=\"Bernd\"").Skip(1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WithTheLanguageOpen_ATextThatAnotherToolChanged_IsNotReviewedAfterTheProgramFileWasSaved(bool savesXliffToo)
	{
		Write(Neutral, ("A", "Open"));
		Write(German, ("A", "Öffnen"));
		Sync(origin: new TranslationOrigin("Anna"));
		var model = Open();
		model.UserName = "Bernd";
		model.Find("Open")!.MarkReviewed();
		Save(model);
		EditXliff(">Öffnen<", ">Aufmachen<");
		// The view reads the file again, and Write Program Files saves what is open before it brings the files together.
		var workspace = Workspace();
		var xliff = workspace.OpenXliff("de")!;
		var file = workspace.OpenFile(workspace.Sources[0], "de", xliff);
		Assert.True(file.IsDirty);
		File.WriteAllText(file.Path, file.ToText());
		file.MarkSaved();
		if (savesXliffToo) {
			xliff.Take(file, workspace.OriginalOf(workspace.Sources[0]), null);
			File.WriteAllText(Xliff, xliff.ToText());
		}
		Sync(writes: true);
		var row = Open().Find("Open")!;
		Assert.Equal(("Aufmachen", ReviewLevel.None, "", TranslationOrigin.Unknown), (row.Translation, row.Level, row.Reviewer, row.Origin));
		var text = File.ReadAllText(Xliff);
		Assert.DoesNotContain("Bernd", text);
		Assert.DoesNotContain("reviewed", text);
		Assert.Equal(0, Sync(writes: true).Taken);
		Assert.Equal(text, File.ReadAllText(Xliff));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AReviewSavedBeforeTheProgramFile_IsKept(bool savesTheProgramFile)
	{
		Write(Neutral, ("A", "Open"));
		Write(German, ("A", "Öffnen"));
		Sync(origin: new TranslationOrigin(Tool: "Claude"));
		var workspace = Workspace();
		var xliff = workspace.OpenXliff("de")!;
		var file = workspace.OpenFile(workspace.Sources[0], "de", xliff);
		var model = new TranslatorModel { UserName = "Bernd" };
		model.Load([file]);
		var row = model.Find("Open")!;
		row.Translation = "Aufmachen";
		row.MarkReviewed();
		xliff.Take(file, workspace.OriginalOf(workspace.Sources[0]), null);
		File.WriteAllText(Xliff, xliff.ToText());
		if (savesTheProgramFile) File.WriteAllText(file.Path, file.ToText());
		Sync(writes: true);
		row = Open().Find("Open")!;
		Assert.Equal(("Aufmachen", ReviewLevel.Done, "Bernd"), (row.Translation, row.Level, row.Reviewer));
		Assert.DoesNotContain("od:current", File.ReadAllText(Xliff));
	}

	void Save(TranslatorModel model)
	{
		var workspace = Workspace();
		var xliff = workspace.OpenXliff("de")!;
		foreach (var file in model.Files) {
			if (file.IsDirty) {
				File.WriteAllText(file.Path, file.ToText());
				file.MarkSaved();
			}
			xliff.Take(file, workspace.OriginalOf(workspace.Sources.Single()), null);
		}
		File.WriteAllText(Xliff, xliff.ToText());
	}

	[Fact]
	public void AnEditOnBothSides_KeepsTheProgramFile_AndTheOtherTextInANote()
	{
		Write(Neutral, ("A", "Open"));
		Write(German, ("A", "Öffnen"));
		Sync();
		EditXliff(">Öffnen<", ">Aufmachen<");
		Write(German, ("A", "Auf"));
		Assert.Equal(1, Sync(writes: true).ToCheck);
		Assert.Equal("Auf", GermanOf("A"));
		Assert.Equal("Aufmachen", Open().Find("Open")!.OtherTranslation);
		Assert.Equal(TranslationState.Fuzzy, Open().Find("Open")!.State);
	}

	[Fact]
	public void AnXliffFileThatIsReadAgain_KeepsUnsavedEdits_AndGivesItsNewTexts()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"), ("C", "Save"));
		Write(German, ("A", "Öffnen"), ("B", "Zu"), ("C", "Sichern"));
		Sync();
		var model = Open();
		model.UserName = "Anna";
		model.Find("Open")!.Translation = "Auf";
		model.Find("Close")!.Translation = "Schließen";
		// Another person's file comes in while these are not saved.
		EditXliff(">Zu<", ">Zumachen<");
		EditXliff(">Sichern<", ">Speichern<");
		var workspace = Workspace();
		var original = workspace.OriginalOf(workspace.Sources.Single());
		var xliff = workspace.OpenXliff("de")!;
		var file = model.Files.Single();
		xliff.TakeNewer(file, original);
		Assert.Equal(["Auf", "Schließen", "Speichern"], file.Catalog.Entries.Select(e => e.MsgStr));
		File.WriteAllText(file.Path, file.ToText());
		file.MarkSaved();
		xliff.Take(file, original, null);
		File.WriteAllText(Xliff, xliff.ToText());
		model = Open();
		Assert.Equal(("Auf", "Anna", TranslationState.Translated), (model.Find("Open")!.Translation, model.Find("Open")!.Origin.Person, model.Find("Open")!.State));
		Assert.Equal(("Schließen", "Zumachen", TranslationState.Fuzzy), (model.Find("Close")!.Translation, model.Find("Close")!.OtherTranslation, model.Find("Close")!.State));
		Assert.Equal("Speichern", model.Find("Save")!.Translation);
	}

	[Fact]
	public void ANewSource_AsksForACheck_UnlessTheTranslationIsNewToo()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"), ("Old", "Gone"));
		Write(German, ("A", "Öffnen"), ("B", "Zu"), ("Old", "Weg"));
		Sync();
		Write(Neutral, ("New", "New"), ("A", "Open file"), ("B", "Close file"));
		Write(German, ("A", "Öffnen"), ("B", "Datei schließen"));
		var changes = Sync();
		Assert.Equal((1, 1, 1), (changes.Added, changes.Removed, changes.ToCheck));
		var model = Open();
		Assert.Equal(TranslationState.Fuzzy, model.Find("Open file")!.State);
		Assert.Equal(TranslationProblemKind.SourceChanged, Assert.Single(model.Find("Open file")!.Problems).Kind);
		Assert.Equal(TranslationState.Translated, model.Find("Close file")!.State);
		Assert.True(File.ReadAllText(Xliff).IndexOf("name=\"New\"") < File.ReadAllText(Xliff).IndexOf("name=\"A\""));
		model.UserName = "Anna";
		model.Find("Open file")!.MarkReviewed();
		Save(model);
		Assert.Equal((TranslationState.Translated, "Anna"), (Open().Find("Open file")!.State, Open().Find("Open file")!.Reviewer));
	}

	[Fact]
	public void TheTranslator_RecordsWhoTranslated()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"), ("C", "Save"));
		Write(German, ("A", "Öffnen"));
		Sync();
		var model = Open();
		model.UserName = "Anna";
		model.Find("Close")!.Translation = "Zu";
		model.Find("Save")!.Suggest("Speichern", "Some model");
		model.Filter = TranslationFilter.NotReviewed;
		Assert.Equal(3, model.VisibleRows.Count);
		model.Find("Save")!.IsAccepted = true;
		Save(model);
		model = Open();
		Assert.Equal(("Anna", TranslationState.Translated), (model.Find("Close")!.Origin.Person, model.Find("Close")!.State));
		Assert.Equal(("Some model", TranslationState.Fuzzy), (model.Find("Save")!.Origin.Tool, model.Find("Save")!.State));
		model.Find("Close")!.Translation = "";
		Save(model);
		Assert.Equal((TranslationState.Untranslated, ""), (Open().Find("Close")!.State, Open().Find("Close")!.Origin.Person));
	}

	[Fact]
	public void TermsAndCode_AreMarked_AndTheTextsStayAsTheyAre()
	{
		const string source = "&Projects: {0} uses \"Console.WriteLine\" in a project", target = "&Projekte: {0} nutzt \"Console.WriteLine\" in einem Projekt (&&)";
		Write(Neutral, ("A", source));
		Write(German, ("A", target));
		var termbase = new Termbase();
		var id = termbase.Add("project");
		termbase.SetTerms(id, "de", [new Term("Projekt", TermStatus.Preferred)]);
		Sync(termbase: termbase);
		var text = File.ReadAllText(Xliff);
		var xlf = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
		XNamespace ns = "urn:oasis:names:tc:xliff:document:2.0";
		Assert.Equal(source, xlf.Descendants(ns + "source").Single().Value);
		Assert.Equal(target, xlf.Descendants(ns + "target").Single().Value);
		Assert.Equal(["Projects", "{0}", "Console.WriteLine", "project"], xlf.Descendants(ns + "source").Descendants(ns + "mrk").Select(m => m.Value));
		Assert.Equal(["Projekt", "{0}", "Console.WriteLine", "Projekt"], xlf.Descendants(ns + "target").Descendants(ns + "mrk").Select(m => m.Value));
		// The same thing has the same id on both sides, and an id is there once on each.
		Assert.Equal(xlf.Descendants(ns + "source").Descendants(ns + "mrk").Select(m => (string?)m.Attribute("id")), xlf.Descendants(ns + "target").Descendants(ns + "mrk").Select(m => (string?)m.Attribute("id")));
		Assert.Equal("../P.tbx#" + id, (string?)xlf.Descendants(ns + "mrk").First().Attribute("ref"));
		Assert.Equal(["no", "no"], xlf.Descendants(ns + "target").Descendants(ns + "mrk").Where(m => m.Attribute("translate") != null).Select(m => (string?)m.Attribute("translate")));
		Assert.DoesNotContain("xmlns", text.Substring(text.IndexOf("<file")));
		Assert.Equal(0, Sync(termbase: termbase).Changed);
		Assert.Equal(text, File.ReadAllText(Xliff));
	}

	[Fact]
	public void WhatOtherToolsWrote_Stays()
	{
		Write(Neutral, ("A", "Open"), ("B", "Close"));
		Write(German, ("A", "Öffnen"));
		Sync();
		EditXliff("<segment state=\"translated\"", "<notes><note id=\"n1\">Ask Anna</note></notes><segment id=\"s1\" state=\"final\"");
		EditXliff("<source>Close</source>", "<source>Close</source><target><pc id=\"1\">Zu</pc></target>");
		Assert.Equal(1, Sync(writes: true).Taken);
		Assert.Equal("Zu", GermanOf("B"));
		var text = File.ReadAllText(Xliff);
		Assert.Contains("<note id=\"n1\">Ask Anna</note>", text);
		Assert.Contains("id=\"s1\" state=\"final\"", text);
		Assert.Equal(ReviewLevel.Done, Open().Find("Open")!.Level);
	}

	[Theory]
	[InlineData("a\u0001b")]
	[InlineData("line\r\nbreak \U0001F600")]
	[InlineData(" two  spaces ")]
	public void EveryText_ComesBackAsItWas(string text)
	{
		var neutral = Path.Combine(folder, "string-resources.json");
		File.WriteAllText(neutral, System.Text.Json.JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, string> { ["A"] = text }));
		Directory.CreateDirectory(Path.Combine(folder, "de"));
		File.Copy(neutral, Path.Combine(folder, "de", "string-resources.json"));
		var workspace = new TranslationWorkspace(Path.Combine(folder, "P.transproj"), ["string-resources.json"], "de", null, null, "xliff");
		var errors = new System.Collections.Generic.List<TranslationWorkspace.ReadError>();
		Assert.Equal(1, workspace.Synchronize("de", null, true, errors).Changes.Added);
		var changes = workspace.Synchronize("de", null, true, errors).Changes;
		Assert.Equal((0, 0), (changes.Changed, changes.Taken));
		Assert.Empty(errors);
		File.WriteAllText(Path.Combine(folder, "de", "string-resources.json"), "{}");
		// Emptied outside: the program file counts.
		workspace.Synchronize("de", null, true, errors);
		Assert.Equal(TranslationState.Untranslated, Assert.Single(workspace.Open("de", null, errors).AllRows).State);
	}

	[Theory]
	[InlineData("<xliff")]
	[InlineData("<root/>")]
	[InlineData("<xliff version=\"1.2\" xmlns=\"urn:oasis:names:tc:xliff:document:1.2\"/>")]
	public void AnotherFile_IsRefused(string text) => Assert.Throws<FormatException>(() => new XliffFile(text, "en", "de"));
}
