using ICSharpCode.Translations;
using Xunit;

namespace Translations.Tests;

public sealed class TranslationCheckerTests
{
	static string Check(string source, string translation)
		=> string.Join(", ", TranslationChecker.Check(source, translation).Select(p => (p.Kind + " " + p.Detail).Trim()));

	[Theory]
	[InlineData("Open {0} of {1}", "{1}: {0} öffnen")]
	[InlineData("{0:N2} of {1,5}", "{0} von {1}")]
	[InlineData("{0} and {{braces}}", "{0} und {{Klammern}}")]
	[InlineData("{{{0}}}", "{{{0}}}")]
	[InlineData("A { in code", "Eine { im Code")]
	[InlineData("${Count} files", "${Count} Dateien")]
	[InlineData("&Open...", "開啟(&O)...")]
	[InlineData("&Open...", "打开(&O)…")]
	[InlineData("&Name:", "名称：(&N)")]
	[InlineData("Save && close", "Sichern && schließen")]
	[InlineData("What???", "Was???")]
	[InlineData("Run with code coverage", "Mit ${res:CodeCoverage} starten")]
	[InlineData("Not translated {0}", "")]
	public void AGoodOrMissingTranslationHasNoProblems(string source, string translation)
		=> Assert.Equal("", Check(source, translation));

	[Theory]
	[InlineData("Open", "????", "Damaged")]
	[InlineData("Open", "�ffnen", "Damaged")]
	[InlineData("Save {0}", "Enregistrer {0]", "BrokenPlaceholder, MissingPlaceholder {0}")]
	[InlineData("Save {0}", "Lagre {0} {1}", "UnknownPlaceholder {1}")]
	[InlineData("Save {0}", "Lagre", "MissingPlaceholder {0}")]
	[InlineData("${Count} files", "${Cuont} Dateien", "UnknownPlaceholder ${Cuont}, MissingPlaceholder ${Count}")]
	[InlineData("&Open", "Öffnen", "MissingAccessKey")]
	[InlineData("Open", "Ö&ffnen", "ExtraAccessKey")]
	[InlineData("Error: ", "Fehler:", "Whitespace")]
	[InlineData("Open", "\nÖffnen", "Whitespace")]
	[InlineData("&Open...", "Ö&ffnen", "Ending")]
	[InlineData("Name:", "Name", "Ending")]
	public void AProblemIsNamed(string source, string translation, string expected)
		=> Assert.Equal(expected, Check(source, translation));

	[Theory]
	[InlineData("Git", "Git", true)]
	[InlineData("Git", "git", false)]
	[InlineData("{0}: ${Name}", "{0}: ${Name}", false)]
	public void SameAsSource_NeedsLetters(string source, string translation, bool expected)
		=> Assert.Equal(expected, TranslationChecker.IsSameAsSource(source, translation));
}
