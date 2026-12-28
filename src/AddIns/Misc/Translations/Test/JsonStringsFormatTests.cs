using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class JsonStringsFormatTests : IDisposable
{
	const string Neutral = "{\n  \"a\": \"Open {0}\",\n  \"b\": \"Close\",\n  \"c\": \"Save\",\n  \"d\": \"Find\"\n}\n";

	readonly string folder = Directory.CreateTempSubdirectory("translations").FullName;

	public void Dispose() => Directory.Delete(folder, true);

	string Write(string name, string text)
	{
		var path = Path.Combine(folder, name);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
		return path;
	}

	/// <summary>The culture file after setting these translations.</summary>
	static string Edit(string text, params (string Name, string Translation)[] edits)
	{
		var model = new TranslatorModel(new JsonStringsFormat(Neutral, "fr"));
		model.Load(text);
		foreach (var (name, translation) in edits) model.AllRows.Single(r => r.Context == name).Translation = translation;
		return model.ToText();
	}

	[Theory]
	[InlineData("fr/string-resources.json", "fr")]
	[InlineData(".vsextension/zh-Hans/string-resources.json", "zh-Hans")]
	[InlineData(".vsextension/pt-br/string-resources.json", "pt-br")]
	[InlineData(".vsextension/string-resources.json", null)]
	[InlineData("string-resources.json", null)]
	[InlineData("fr/other.json", null)]
	public void Culture_ComesFromTheFolder(string path, string? expected)
	{
		Assert.Equal(expected, JsonStringsFormat.CultureOf(path));
		Assert.Equal(expected, ResourceFormat.CultureOf(path));
	}

	[Fact]
	public void Entries_AreTheNeutralTexts_WithTheirTranslations()
	{
		var model = new TranslatorModel(new JsonStringsFormat(Neutral, "fr"));
		model.Load("{ \"b\": \"Fermer\", \"a\": \"Ouvrir\", \"old\": \"Ancien\", \"n\": 1 }");
		Assert.Equal(["Open {0}", "Close", "Save", "Find", "old"], model.AllRows.Select(r => r.Source));
		Assert.Equal(["Ouvrir", "Fermer", "", "", "Ancien"], model.AllRows.Select(r => r.Translation));
		Assert.Equal((4, 2, 1, "fr"), (model.Total, model.UntranslatedCount, model.ObsoleteCount, model.Language));
		Assert.Contains(model.AllRows[0].Problems, p => p.Kind == TranslationProblemKind.MissingPlaceholder);
		// The file has no place for a comment.
		model.AllRows[0].TranslatorComment = "note";
		Assert.False(model.IsDirty);
	}

	[Fact]
	public void AnEdit_ChangesNothingElseInTheFile()
	{
		const string text = "{\r\n\t// kept\r\n\t\"b\" :  \"Ferm\\u00e9\", \"x\": [1, \"}\"],\r\n\t\"c\": \"Un\u00a0texte \U0001F600\"\r\n}";
		Assert.Equal(text, Edit(text));
		Assert.Equal(text.Replace("\"Ferm\\u00e9\"", "\"\u00ab\u00a0Fermer\u00a0\u00bb \\\"\\\\\\n\U0001F600\""), Edit(text, ("b", "\u00ab\u00a0Fermer\u00a0\u00bb \"\\\r\n\U0001F600")));
	}

	[Fact]
	public void ANewText_GoesWhereTheNeutralFileHasIt()
	{
		Assert.Equal("{\n    \"a\": \"A\",\n    \"b\": \"B\",\n    \"c\": \"C\",\n    \"d\": \"D\"\n}\n",
			Edit("{\n    \"b\": \"B\"\n}\n", ("a", "A"), ("c", "C"), ("d", "D")));
		foreach (var empty in new[] { "", "{}\n", "{\n}\n" })
			Assert.Equal("{\n  \"a\": \"A\",\n  \"d\": \"D\"\n}\n", Edit(empty, ("d", "D"), ("a", "A")));
	}

	[Fact]
	public void AnEmptiedText_LeavesTheFile()
	{
		const string all = "{\n  \"a\": \"A\",\n  \"b\": \"B\",\n  \"c\": \"C\",\n  \"d\": \"D\"\n}\n";
		Assert.Equal("{\n  \"b\": \"B\",\n  \"d\": \"D\"\n}\n", Edit(all, ("a", ""), ("c", "")));
		Assert.Equal("{\n  \"c\": \"C\"\n}\n", Edit(all, ("a", ""), ("b", ""), ("d", "")));
		Assert.Equal("{\n}\n", Edit(all, ("a", ""), ("b", ""), ("c", ""), ("d", "")));
		// Together with a new text at each place.
		Assert.Equal("{\n  \"a\": \"A\",\n  \"c\": \"C\"\n}\n", Edit("{\n  \"b\": \"B\",\n  \"d\": \"D\"\n}\n", ("a", "A"), ("b", ""), ("c", "C"), ("d", "")));
		Assert.Equal("{\n  \"a\": \"A\",\n  \"c\": \"C\",\n  \"d\": \"D\"\n}\n", Edit("{\n  \"b\": \"B\",\n  \"d\": \"D\"\n}\n", ("a", "A"), ("b", ""), ("c", "C")));
	}

	[Fact]
	public void ANameThatIsThereTwice_CountsAsInTheIde()
	{
		const string text = "{ \"b\": \"1\", \"b\": \"2\", \"c\": \"C\" }";
		var model = new TranslatorModel(new JsonStringsFormat(Neutral));
		model.Load(text);
		Assert.Equal("2", model.Find("Close")!.Translation);
		Assert.Equal("{ \"b\": \"1\", \"b\": \"3\", \"c\": \"C\" }", Edit(text, ("b", "3")));
		Assert.Equal("{ \"c\": \"C\" }", Edit(text, ("b", "")));
	}

	[Theory]
	[InlineData("{ \"a\": ")]
	[InlineData("[]")]
	[InlineData("{} x")]
	public void ABrokenFile_HasNoEntriesToEdit(string text)
	{
		Assert.NotEqual("", JsonStringsFormat.ErrorOf(text));
		var model = new TranslatorModel(new JsonStringsFormat(Neutral));
		model.Load(text);
		Assert.Empty(model.AllRows);
		Write("string-resources.json", Neutral);
		var progress = TranslationLanguages.Read(Write(Path.Combine("fr", "string-resources.json"), text));
		Assert.NotEqual("", progress.Error);
		Assert.Equal("", progress.Percent);
	}

	[Fact]
	public void CultureFolders_AreListedWithTheirProgress()
	{
		Write("string-resources.json", Neutral);
		var french = Write(Path.Combine("fr", "string-resources.json"), "{ \"b\": \"Fermer\" }");
		Write(Path.Combine("de", "string-resources.json"), "{ \"a\": \"{0} \u00f6ffnen\", \"b\": \"Schlie\u00dfen\", \"c\": \"Speichern\", \"d\": \"Suchen\" }");
		Write(Path.Combine("images", "string-resources.json"), "{}");
		Directory.CreateDirectory(Path.Combine(folder, "it"));

		var files = TranslationLanguages.FilesOf(french);
		Assert.Equal(["de", "fr"], files.Select(TranslationLanguages.LanguageOf));
		Assert.Equal(["100%", "25%"], files.Select(f => TranslationLanguages.Read(f).Percent));
	}
}
