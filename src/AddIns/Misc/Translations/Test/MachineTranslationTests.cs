using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class MachineTranslationTests
{
	static string Resx(params (string Name, string Value)[] strings)
		=> "<root>" + string.Concat(strings.Select(s => $"<data name=\"{s.Name}\"><value>{s.Value}</value></data>")) + "</root>";

	static TranslatorModel Open(string neutral, string culture, string glossary = "")
	{
		var model = new TranslatorModel(new ResxFormat(neutral, "de", TranslationReviews.Parse("")));
		model.Load(culture);
		model.Glossary = new TranslationGlossary(glossary);
		return model;
	}

	readonly List<string> prompts = new();

	Func<TextGenerationRequest, CancellationToken, Task<TextGenerationResult>> Agent(params string[] answers) => (request, _) => {
		prompts.Add(request.Prompt);
		return Task.FromResult(new TextGenerationResult(answers[prompts.Count - 1], 10, 2));
	};

	static Task OnThisThread(Action action)
	{
		action();
		return Task.CompletedTask;
	}

	static Task Run(MachineTranslation plan, Func<TextGenerationRequest, CancellationToken, Task<TextGenerationResult>> agent)
		=> plan.RunAsync(agent, OnThisThread, TestContext.Current.CancellationToken);

	[Fact]
	public async Task OnlyWhatTheFileDoesNotSay_IsAskedFor_OnceAndWithoutItsName()
	{
		var model = Open(Resx(("Old", "Close the file"), ("New", "Close the file"), ("Menu.Open", "Open"), ("Long.Name.One", "Save all the files"), ("Two", "Save all the files"), ("Number", "{0}")),
			Resx(("Old", "Datei schließen")));
		var plan = new MachineTranslation(model, "German");
		Assert.Equal((5, 2, 2, 1), (plan.EntryCount, plan.CopiedCount, plan.TextCount, plan.RequestCount));

		await Run(plan, Agent("```json\n{\"1\":\"Öffnen\",\"2\":\"Alle Dateien speichern\"}\n```"));

		Assert.Contains("[\"Open\",\"Menu.Open\"]", prompts.Single());
		Assert.Contains("\"2\":\"Save all the files\"", prompts.Single());
		Assert.DoesNotContain("Long.Name", prompts.Single());
		Assert.DoesNotContain("Close", prompts.Single());
		Assert.Equal(new[] { "Datei schließen", "Datei schließen", "Öffnen", "Alle Dateien speichern", "Alle Dateien speichern", "{0}" }, model.AllRows.Select(r => r.Translation));
		Assert.Equal((5, 5), (model.FuzzyCount, plan.TranslatedCount)); // all but the old one are to be confirmed
		Assert.Equal((10, 2), (plan.InputTokens, plan.OutputTokens));
	}

	[Fact]
	public async Task AnAnswerWithAnError_IsAskedForOnceMore_AndLeftOutWhenItStaysWrong()
	{
		var model = Open(Resx(("a", "Delete {0} files now"), ("b", "Copy the {0} files"), ("c", "Move the files")), Resx());
		await Run(new MachineTranslation(model, "German"), Agent("""{"1":"{1} Dateien löschen","2":"{0 Dateien kopieren"}""", """{"1":"{0} Dateien jetzt löschen","2":"{0 Dateien kopieren","3":"Dateien verschieben"}"""));

		Assert.Equal(2, prompts.Count);
		Assert.Contains("UnknownPlaceholder {1}", prompts[1]);
		Assert.Equal(new[] { "{0} Dateien jetzt löschen", "", "Dateien verschieben" }, model.AllRows.Select(r => r.Translation));
	}

	[Fact]
	public async Task ALostPlaceholder_IsNeverTaken_ButAnAccessKeyIsLeftToThePerson()
	{
		var model = Open(Resx(("a", "Delete {0} files"), ("b", "&amp;Open")), Resx());
		const string answer = """{"1":"Dateien löschen","2":"Öffnen"}""";
		await Run(new MachineTranslation(model, "German"), Agent(answer, answer));

		Assert.Contains("MissingPlaceholder", prompts[1]);
		Assert.Contains("MissingAccessKey", prompts[1]);
		Assert.Equal(new[] { "", "Öffnen" }, model.AllRows.Select(r => r.Translation));
	}

	[Fact]
	public async Task GettextPlaceholders_AreChecked()
	{
		var model = new TranslatorModel();
		model.Load("msgid \"Delete %s now\"\nmsgstr \"\"\n\nmsgid \"Copy {0} now\"\nmsgstr \"\"\n\n#, no-c-format\nmsgid \"Use 100% of it\"\nmsgstr \"\"\n");
		const string answer = """{"1":"Jetzt löschen","2":"Jetzt kopieren","3":"Alles nutzen"}""";
		await Run(new MachineTranslation(model, "German"), Agent(answer, answer));
		Assert.Contains("MissingPlaceholder %1$s", prompts[1]);
		Assert.Equal(new[] { "", "", "Alles nutzen" }, model.AllRows.Select(r => r.Translation));
	}

	[Fact]
	public async Task WithoutAReviewState_NothingIsTranslated()
	{
		var model = new TranslatorModel(new ResxFormat(Resx(("a", "Open the file")), "de"));
		model.Load(Resx());
		await Run(new MachineTranslation(model, "German"), Agent("""{"1":"Datei öffnen"}"""));
		Assert.Equal("", model.AllRows.Single().Translation);
	}

	[Fact]
	public async Task OnlyTheTermsOfTheRequest_AreSent()
	{
		var model = Open(Resx(("a", "Build the solution")), Resx(), "Solution = Projektmappe ! Lösung\nBreakpoint = Haltepunkt");
		await Run(new MachineTranslation(model, "German"), Agent("""{"1":"Projektmappe erstellen"}"""));
		Assert.Contains("Solution = Projektmappe (not: Lösung)", prompts.Single());
		Assert.DoesNotContain("Breakpoint", prompts.Single());
	}

	[Fact]
	public async Task AFailure_KeepsTheRequestsBefore_AndAnEntryTranslatedMeanwhileIsLeftAlone()
	{
		var model = Open(Resx(Enumerable.Range(1, MachineTranslation.MaxTexts + 1).Select(i => ("n" + i, "Text number " + i)).ToArray()), Resx());
		var plan = new MachineTranslation(model, "German");
		Assert.Equal(2, plan.RequestCount);
		int calls = 0;
		await Assert.ThrowsAsync<InvalidOperationException>(() => Run(plan, (_, _) => {
			if (++calls == 2) throw new InvalidOperationException("no quota");
			model.AllRows[0].Translation = "Von Hand";
			return Task.FromResult(new TextGenerationResult("{" + string.Join(",", Enumerable.Range(1, MachineTranslation.MaxTexts).Select(i => $"\"{i}\":\"Text {i}\"")) + "}", null, null));
		}));
		Assert.Equal("Von Hand", model.AllRows[0].Translation);
		Assert.Equal(TranslationState.Translated, model.AllRows[0].State);
		Assert.Equal((MachineTranslation.MaxTexts - 1, 1), (plan.TranslatedCount, model.UntranslatedCount));
	}

	[Fact]
	public async Task GettextContexts_AreAskedForApart_AndTheTranslationsAreFuzzy()
	{
		var model = new TranslatorModel();
		model.Load("msgctxt \"menu\"\nmsgid \"Open\"\nmsgstr \"\"\n\nmsgctxt \"state\"\nmsgid \"Open\"\nmsgstr \"\"\n");
		await Run(new MachineTranslation(model, "German"), Agent("""{"1":"Öffnen","2":"Offen"}"""));
		Assert.Equal(new[] { "Öffnen", "Offen" }, model.AllRows.Select(r => r.Translation));
		Assert.Contains("#, fuzzy", model.ToText());
	}

	[Fact]
	public void AnArray_AnswersWithItsFirstText() => Assert.Equal("Öffnen", MachineTranslation.Parse("""{"1":["Öffnen","Menu.Open"],"2":[]}""").Single().Value);

	[Theory]
	[InlineData("Sorry, I cannot do that.")]
	[InlineData("{\"1\": \"cut o")]
	[InlineData("{\"1\": 5, \"x\": \"y\"}")]
	public void WhatIsNoAnswer_GivesNone(string answer) => Assert.Empty(MachineTranslation.Parse(answer));
}
