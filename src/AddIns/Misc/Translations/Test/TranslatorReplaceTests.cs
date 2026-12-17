using System.Linq;
using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslatorReplaceTests
{
	static string Resx(params (string Name, string Value)[] strings)
		=> "<root>" + string.Concat(strings.Select(s => $"<data name=\"{s.Name}\"><value>{s.Value}</value></data>")) + "</root>";

	static readonly string Neutral = Resx(("a", "General"), ("b", "General {0}"), ("c", "Show exception"), ("d", "Open ${Name}"));
	static readonly string Culture = Resx(("a", "常規"), ("b", "常規 {0}"), ("c", "顯示例外"), ("d", "開啟 ${Name} Name"));

	static TranslatorModel Open(string neutral, string culture, string reviews = "")
	{
		var model = new TranslatorModel(new ResxFormat(neutral, "zh-Hant", TranslationReviews.Parse(reviews)));
		model.Load(culture);
		return model;
	}

	[Fact]
	public void APreview_ChangesNothing_AndOnlyTheSelectedOnesAreReplacedInOneEdit()
	{
		var model = Open(Neutral, Culture);
		var changes = 0;
		model.Changed += (_, _) => changes++;
		Assert.Equal(new[] { "一般", "一般 {0}" }, model.PreviewReplacements("常規", "一般", true).Select(r => r.Replacement));
		Assert.Equal(Culture, model.ToText());
		Assert.Equal(2, model.SelectedReplacementCount);
		Assert.Equal(2, model.ApplyReplacements());
		Assert.Equal(1, changes);
		Assert.Null(model.Replacements);
		Assert.Contains("<value>一般 {0}</value>", model.ToText());

		// "示例" is also a part of "顯示例外": the preview shows it, and it can be left out.
		var row = model.PreviewReplacements("示例", "範例", true).Single();
		Assert.Equal("顯範例外", row.Replacement);
		row.IsReplacementSelected = false;
		Assert.Equal(0, model.ApplyReplacements());
		Assert.Equal("顯示例外", row.Translation);
		Assert.Equal("", row.Replacement);
	}

	[Fact]
	public void Placeholders_AreLeftAlone_AndCaseIsMatchedOnRequest()
	{
		var model = Open(Neutral, Culture);
		Assert.Equal("開啟 ${Name} Nom", model.PreviewReplacements("name", "Nom", false).Single().Replacement);
		Assert.Empty(model.PreviewReplacements("name", "Nom", true));
		Assert.Empty(model.PreviewReplacements("", "Nom", true));
	}

	[Fact]
	public void OnlyListedTranslations_AreReplaced()
	{
		var model = Open(Neutral, Culture);
		model.Search = "{0}";
		Assert.Equal("b", model.PreviewReplacements("常規", "一般", true).Single().Context);
	}

	[Fact]
	public void AReplacementThatAddsAProblem_IsNotSelected()
	{
		var model = Open(Neutral, Culture);
		model.Glossary = new TranslationGlossary("General = 常規");
		var rows = model.PreviewReplacements("常規", "一般", true);
		Assert.All(rows, r => Assert.Equal("Terminology: General → 常規", r.ReplacementProblems));
		Assert.Equal(0, model.SelectedReplacementCount);
	}

	[Fact]
	public void Replacing_ConfirmsNothing()
	{
		var model = Open(Neutral, Culture);
		model.Find("General")!.IsFuzzy = true;
		model.Find("General {0}")!.Translation = "常規: {0}";
		model.PreviewReplacements("常規", "一般", true);
		model.ApplyReplacements();
		Assert.Equal(TranslationState.Fuzzy, model.Find("General")!.State);

		var again = Open(Resx(("a", "General"), ("b", "Common {0}")), model.ToText(), model.Reviews!.ToText());
		Assert.Equal(TranslationState.Fuzzy, again.Find("General")!.State);
		Assert.Equal(TranslationProblemKind.SourceChanged, again.Find("Common {0}")!.Problems[0].Kind);
	}

	[Fact]
	public void TypingOrLoading_EndsThePreview()
	{
		var model = Open(Neutral, Culture);
		model.PreviewReplacements("常規", "一般", true);
		model.Find("General")!.Translation = "普通";
		Assert.Null(model.Replacements);
		Assert.Equal(0, model.ApplyReplacements());
		model.PreviewReplacements("普通", "一般", true);
		model.Load(Culture);
		Assert.Null(model.Replacements);
	}

	[Fact]
	public void InAPoFile_AFuzzyTranslationStaysFuzzy()
	{
		var model = new TranslatorModel();
		model.Load("msgid \"\"\nmsgstr \"\"\n\n#, fuzzy\nmsgid \"Close\"\nmsgstr \"Ferme\"\n");
		model.PreviewReplacements("Ferme", "Fermer", true);
		Assert.Equal(1, model.ApplyReplacements());
		Assert.Equal("Fermer", model.Find("Close")!.Translation);
		Assert.Equal(1, model.FuzzyCount);
	}
}
