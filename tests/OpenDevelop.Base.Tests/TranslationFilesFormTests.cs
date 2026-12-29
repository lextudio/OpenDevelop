using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LeXtudio.Translation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The XLIFF files mark the terms and the code in the texts as the Translator does. It writes all marks of a language when one
/// text is saved, so a file that a script or an editor changed would give the next translator changes that are not theirs.
/// </summary>
public sealed class TranslationFilesFormTests
{
	static readonly string Folder = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "translations");

	public static TheoryData<string> Languages()
	{
		var data = new TheoryData<string>();
		foreach (var file in Directory.GetFiles(Path.Combine(Folder, "xliff"), "*.xlf").Order(StringComparer.Ordinal)) data.Add(Path.GetFileNameWithoutExtension(file));
		return data;
	}

	[Theory]
	[MemberData(nameof(Languages))]
	public void The_marks_are_those_the_Translator_writes(string language)
	{
		var path = Path.Combine(Folder, "xliff", language + ".xlf");
		var before = File.ReadAllText(path);
		var sources = new XliffFile(before, "en", language).Originals.Select(o => Path.GetFullPath(Path.Combine(Folder, "xliff", o))).Where(File.Exists);
		var workspace = new TranslationWorkspace(Path.Combine(Folder, "OpenDevelop.transproj"), sources, language, "OpenDevelop.tbx", "en", "xliff") { BuildsCultureFiles = true };
		Assert.NotEmpty(workspace.Sources);

		var xliff = workspace.OpenXliff(language)!;
		var glossary = workspace.OpenTermbase().GlossaryFor(language);
		foreach (var source in workspace.Sources) xliff.Take(workspace.OpenFile(source, language, xliff), workspace.OriginalOf(source), glossary);

		// A text that was changed in the program and is not in the XLIFF files yet is no fault of the form.
		var after = Texts(xliff.ToText());
		var different = Texts(before).Where(t => after.TryGetValue(t.Key, out var other) && other.Value == t.Value.Value && !XNode.DeepEquals(other, t.Value)).Select(t => t.Key).ToList();
		Assert.True(different.Count == 0, "Choose Update Translation Files in the menu of the project translations/OpenDevelop.transproj: the marks in "
			+ language + ".xlf are not those that the Translator writes, in " + string.Join("; ", different));
	}

	/// <summary>The sources and the translations with their marks, by the file, the name and the kind.</summary>
	static Dictionary<string, XElement> Texts(string xliff) => XDocument.Parse(xliff, LoadOptions.PreserveWhitespace).Descendants()
		.Where(e => e.Name.LocalName is "source" or "target")
		.ToDictionary(e => string.Join(" ", e.Ancestors().Reverse().Select(a => (string?)a.Attribute("original") ?? (string?)a.Attribute("name")).OfType<string>().Append(e.Name.LocalName)), StringComparer.Ordinal);
}
