using System;
using System.Linq;
using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslationReviewsTests
{
	static string Resx(params (string Name, string Value)[] strings)
		=> "<root>" + string.Concat(strings.Select(s => $"<data name=\"{s.Name}\"><value>{s.Value}</value></data>")) + "</root>";

	static TranslatorModel Open(string neutral, string culture, string reviews = "")
	{
		var model = new TranslatorModel(new ResxFormat(neutral, "fr", TranslationReviews.Parse(reviews)));
		model.Load(culture);
		return model;
	}

	[Fact]
	public void AChangedSource_IsShownUntilTheTranslationIsConfirmed()
	{
		var culture = Resx(("a", "Ouvrir"), ("b", "Fermer"));
		var model = Open(Resx(("a", "Open"), ("b", "Close")), culture);
		Assert.Equal(2, model.ConfirmListed());
		Assert.False(model.IsDirty); // the resource file itself is unchanged

		var changed = Open(Resx(("a", "Open file"), ("b", "Close")), culture, model.Reviews!.ToText());
		var row = changed.Find("Open file")!;
		Assert.Equal(TranslationState.Fuzzy, row.State);
		Assert.Equal(TranslationProblemKind.SourceChanged, row.Problems.Single().Kind);
		Assert.Equal(TranslationState.Translated, changed.Find("Close")!.State);

		row.IsFuzzy = false;
		Assert.Empty(row.Problems);
		Assert.Equal(TranslationState.Translated, Open(Resx(("a", "Open file"), ("b", "Close")), culture, changed.Reviews!.ToText()).Find("Open file")!.State);
	}

	[Fact]
	public void Typing_ConfirmsForTheSourceOfNow_AndClearingForgets()
	{
		var model = Open(Resx(("a", "Open")), Resx(("a", "Ouvrir")));
		model.Find("Open")!.Translation = "Ouvrez";
		Assert.Equal(1, model.Reviews!.Count);
		Assert.Equal(TranslationState.Fuzzy, Open(Resx(("a", "Open it")), model.ToText(), model.Reviews.ToText()).Find("Open it")!.State);
		model.Find("Open")!.Translation = "";
		Assert.Equal(0, model.Reviews.Count);
	}

	[Fact]
	public void Accepting_HidesTheProblemsUntilATextChanges()
	{
		var neutral = Resx(("a", "Git:"), ("b", "Git"));
		var culture = Resx(("a", "Git"), ("b", "Git"));
		var model = Open(neutral, culture);
		Assert.Equal(1, model.ProblemCount);
		foreach (var row in model.AllRows) row.IsAccepted = true;

		var again = Open(neutral, culture, model.Reviews!.ToText());
		Assert.Equal(0, again.ProblemCount);
		Assert.True(again.Find("Git")!.IsAccepted);
		Assert.False(again.Find("Git")!.IsSameAsSource);
		again.Find("Git:")!.IsAccepted = false;
		Assert.Equal(1, again.ProblemCount);

		// Changed outside the translator: the decision was about another text.
		Assert.Equal(1, Open(neutral, Resx(("a", "git"), ("b", "Git")), model.Reviews.ToText()).ProblemCount);
		Assert.Equal(new[] { TranslationProblemKind.SourceChanged, TranslationProblemKind.Ending },
			Open(Resx(("a", "Git::")), culture, model.Reviews.ToText()).Find("Git::")!.Problems.Select(p => p.Kind));
	}

	[Fact]
	public void Unconfirmed_IsKeptAndCanBeTakenBack()
	{
		var neutral = Resx(("a", "Open"), ("b", "Close"));
		var culture = Resx(("a", "Ouvrir"));
		var model = Open(neutral, culture);
		model.Find("Open")!.IsFuzzy = true;
		model.Find("Close")!.IsFuzzy = true; // not translated: nothing to confirm
		Assert.Equal(1, model.FuzzyCount);
		Assert.Equal(culture, model.ToText());
		var again = Open(neutral, culture, model.Reviews!.ToText());
		Assert.Equal(1, again.FuzzyCount);
		again.Find("Open")!.IsFuzzy = false;
		Assert.Equal(0, again.FuzzyCount);
	}

	[Fact]
	public void TheFile_HasOneLinePerEntryInTheOrderOfTheNames()
	{
		var model = Open(Resx(("b", "Open"), ("a", "Close")), Resx(("b", "Ouvrir"), ("a", "Fermer")));
		model.ConfirmListed();
		var text = model.Reviews!.ToText();
		Assert.Equal(new[] { "{", "  \"version\": 1,", "  \"entries\": {" }, text.Split('\n').Take(3));
		Assert.StartsWith("    \"a\": {\"source\":", text.Split('\n')[3]);
		Assert.Equal(text, TranslationReviews.Parse(text).ToText());
		Assert.Equal(0, TranslationReviews.Parse(new TranslationReviews().ToText()).Count);
		Assert.Throws<FormatException>(() => TranslationReviews.Parse("<<<<<<< HEAD"));
		Assert.Throws<FormatException>(() => TranslationReviews.Parse("{\"entries\": {\"a\": 1}}"));
	}

	[Fact]
	public void Problems_CanBeListedByKind()
	{
		var model = Open(Resx(("a", "Open {0}"), ("b", "&amp;Close")), Resx(("a", "Ouvrir"), ("b", "Fermer")));
		model.Filter = TranslationFilter.Problems;
		Assert.Equal(2, model.VisibleRows.Count);
		model.ProblemKind = TranslationProblemKind.MissingAccessKey;
		Assert.Equal("b", model.VisibleRows.Single().Context);
	}
}
