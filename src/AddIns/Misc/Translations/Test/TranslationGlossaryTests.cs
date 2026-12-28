using System.Linq;
using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslationGlossaryTests
{
	const string Glossary = "# Terms\n\nGeneral = 一般 ! 常規\nProject = 專案 ! 項目\nProject item = 專案項目\nOptions = 選項 | 設定\nSave as = ! 另存\r\n";

	[Theory]
	[InlineData("Ge&neral", "一般(&G)", "")]
	[InlineData("General", "常規", "常規 → 一般")]
	[InlineData("General settings", "基本設定", "General → 一般")]
	[InlineData("Generalize", "概括", "")]
	[InlineData("Open projects", "開啟方案", "Project → 專案")]
	[InlineData("Open ${Project}", "開啟 ${Project}", "")]
	[InlineData("Project item", "專案項目", "")] // the avoided word is a part of the right one, and "Project" of the longer term
	[InlineData("Project", "專案項目", "項目 → 專案")]
	[InlineData("options", "設定", "")]
	[InlineData("Save as", "另存", "另存")]
	[InlineData("Save as", "儲存為", "")]
	[InlineData("General", "", "")]
	public void Terms_AreChecked(string source, string translation, string expected)
		=> Assert.Equal(expected, string.Join(", ", new TranslationGlossary(Glossary).Check(source, translation).Select(p => p.Detail)));

	[Theory]
	[InlineData("Click beside Console.WriteLine.", "Cliquez à côté de Console.WriteLine.", 0)]
	[InlineData("Open Directory.Packages.props", "Ouvrir Directory.Packages.props", 0)]
	[InlineData("Use --console or 'console'.", "Utilisez --console ou 'console'.", 0)]
	[InlineData("Put this in:\n\nif (console) { }", "Ajoutez :\n\nif (console) { }", 0)]
	// A word of the text is still one to translate, also beside code, and so is code that the translation changed.
	[InlineData("The console shows Console.WriteLine.", "Le terminal montre Console.WriteLine.", 1)]
	[InlineData("Open the 'console'", "Ouvrir le « terminal »", 1)]
	[InlineData("Clear the console", "Clear the console", 1)]
	[InlineData("Clear the console; stop", "Clear the shell; stop", 1)]
	public void CodeThatStaysAsItIs_IsNoTerm(string source, string translation, int problems)
		=> Assert.Equal(problems, new TranslationGlossary("Console = Console de\nDirectory = Répertoire").Check(source, translation).Count());

	[Fact]
	public void InvalidLines_AreNumbered()
	{
		Assert.Empty(new TranslationGlossary(Glossary).InvalidLines);
		Assert.Empty(new TranslationGlossary(TranslationGlossary.Template).Terms);
		Assert.Equal(new[] { 1, 3, 4, 5 }, new TranslationGlossary("General\nA = b\n = c\nA =\nA = b ! c ! d").InvalidLines);
	}

	static TranslatorModel Open(string culture, string reviews = "")
	{
		var model = new TranslatorModel(new ResxFormat("<root><data name=\"a\"><value>&amp;Search</value></data><data name=\"b\"><value>Search</value></data><data name=\"c\"><value>Search</value></data></root>", "fr", TranslationReviews.Parse(reviews)));
		model.Load(culture);
		return model;
	}
	const string Culture = "<root><data name=\"a\"><value>&amp;Rechercher</value></data><data name=\"b\"><value>Rechercher</value></data><data name=\"c\"><value>Chercher</value></data></root>";

	static string Inconsistent(TranslatorModel model) => string.Join(", ", model.AllRows.Where(r => r.Problems.Any(p => p.Kind == TranslationProblemKind.Inconsistent))
		.Select(r => r.Context + " " + r.Problems.Single(p => p.Kind == TranslationProblemKind.Inconsistent).Detail));

	[Fact]
	public void TheOddOneOut_IsInconsistent_AndEditingAnEntryChecksTheOthers()
	{
		var model = Open(Culture);
		Assert.Equal("c Rechercher", Inconsistent(model));
		model.Find("Search", "b")!.Translation = "Chercher";
		Assert.Equal("a Chercher", Inconsistent(model));
		model.Find("Search", "b")!.Translation = ""; // one each: neither is right
		Assert.Equal("a Chercher, c Rechercher", Inconsistent(model));
		model.Find("Search", "c")!.Translation = "Rechercher";
		Assert.Equal("", Inconsistent(model));
	}

	[Fact]
	public void AGlossary_IsAppliedAtOnce_AndEachTermIsAcceptedOnItsOwn()
	{
		var model = Open(Culture);
		model.Glossary = new TranslationGlossary("Search = Trouver");
		var row = model.Find("Search", "b")!;
		Assert.Equal(TranslationProblemKind.Terminology, row.Problems.Single().Kind);
		row.IsAccepted = true;
		Assert.Empty(row.Problems);

		var again = Open(Culture, model.Reviews!.ToText());
		again.Glossary = new TranslationGlossary("Search = Trouver");
		Assert.Empty(again.Find("Search", "b")!.Problems);
		again.Glossary = new TranslationGlossary("Search = Trouvez");
		Assert.Single(again.Find("Search", "b")!.Problems);
	}

	[Fact]
	public void PoEntries_AreNotCompared()
	{
		var model = new TranslatorModel { Glossary = new TranslationGlossary("Open = Ouvrir") };
		model.Load("msgid \"\"\nmsgstr \"\"\n\nmsgctxt \"a\"\nmsgid \"Open\"\nmsgstr \"Ouvert\"\n\nmsgctxt \"b\"\nmsgid \"Open\"\nmsgstr \"Ouvre\"\n");
		Assert.Equal(0, model.ProblemCount);
	}
}
