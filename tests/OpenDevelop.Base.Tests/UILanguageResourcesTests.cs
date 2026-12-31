using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Every UI language the IDE offers must have a resource file named by a real culture: with a made-up code (SharpDevelop's
/// "jp" for Japanese) a system that reports "ja-JP" starts in English, MSBuild builds no satellite assembly, and the
/// Translator view cannot open the file.
/// </summary>
public sealed class UILanguageResourcesTests
{
	static readonly string Resources = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "data", "resources");

	public static TheoryData<string> OfferedLanguages()
	{
		var data = new TheoryData<string>();
		foreach (XElement language in XDocument.Load(Path.Combine(Resources, "languages", "LanguageDefinition.xml")).Root!.Elements("Languages"))
			data.Add((string)language.Attribute("code")!);
		return data;
	}

	[Theory]
	[MemberData(nameof(OfferedLanguages))]
	public void OfferedLanguage_IsARealCultureWithAResourceFile(string code)
	{
		Assert.False(string.IsNullOrEmpty(CultureInfo.GetCultureInfo(code, predefinedOnly: true).Name));
		// "se" is a real code, but Northern Sami's; the other codes were not cultures at all.
		Assert.DoesNotContain(code, new[] { "cz", "jp", "kr", "se" });
		if (code != "en")
			Assert.True(File.Exists(ResourceFile(code)), "There is no resource file for " + code);
	}

	// "Chinese (Simplified)" says nothing to somebody who looks for 简体中文.
	[Theory]
	[MemberData(nameof(OfferedLanguages))]
	public void OfferedLanguage_HasItsOwnName(string code)
	{
		string name = (string)XDocument.Load(Path.Combine(Resources, "languages", "LanguageDefinition.xml")).Root!.Elements("Languages")
			.Single(language => (string)language.Attribute("code")! == code).Attribute("name")!;
		string expected = code switch {
			"zh-Hans" => "简体中文",
			"zh-Hant-TW" => "繁體中文",
			_ => CultureInfo.GetCultureInfo(code.Split('-')[0]).NativeName,
		};
		Assert.StartsWith(expected, name, StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[MemberData(nameof(OfferedLanguages))]
	public void Translation_KeepsThePlaceholdersOfEnglish(string code)
	{
		if (code == "en")
			return;
		Dictionary<string, string> english = Read(Path.Combine(Resources, "StringResources.resx"));
		// Older translations may name other properties in ${...}; the numbered ones are string.Format's, and one the caller
		// does not pass throws.
		var extra = Read(ResourceFile(code)).Where(pair => english.TryGetValue(pair.Key, out string? source) && Numbered(pair.Value).Except(Numbered(source)).Any())
			.Select(pair => pair.Key).ToList();
		Assert.True(extra.Count == 0, code + " has placeholders English does not have: " + string.Join(", ", extra));
	}

	[Theory]
	[MemberData(nameof(OfferedLanguages))]
	public void Translation_IsNotDestroyedByAnEncodingError(string code)
	{
		if (code == "en")
			return;
		// The Japanese file was once saved in a code page without Japanese: 1202 texts had become question marks.
		var destroyed = Read(ResourceFile(code)).Where(pair => pair.Value.Contains("???") || pair.Value.Contains('\uFFFD')).Select(pair => pair.Key).ToList();
		Assert.True(destroyed.Count == 0, code + " has destroyed texts: " + string.Join(", ", destroyed));
	}

	[Theory]
	[MemberData(nameof(OfferedLanguages))]
	public void Translation_HasEveryEntryAtTheTopLevel(string code)
	{
		string path = code == "en" ? Path.Combine(Resources, "StringResources.resx") : ResourceFile(code);
		// A script once inserted a one-line entry after the opening line of a multi-line one, so it sat inside it and
		// took that entry's value away.
		var nested = XDocument.Load(path).Root!.Elements("data").Where(data => data.Elements("data").Any() || data.Element("value") == null)
			.Select(data => (string)data.Attribute("name")!).ToList();
		Assert.True(nested.Count == 0, code + " has entries without their own value or with another entry inside: " + string.Join(", ", nested));
	}

	static IEnumerable<string> Numbered(string value) => Regex.Matches(value, @"\{(\d+)[^}]*\}").Select(match => match.Groups[1].Value);

	// The same fallback as ResourceService: zh-Hant-TW uses the zh-Hant file.
	static string ResourceFile(string code)
	{
		string path = Path.Combine(TranslatedFiles.Folder("data/resources"), "StringResources." + code + ".resx");
		int separator = code.LastIndexOf('-');
		return File.Exists(path) || separator < 0 ? path : ResourceFile(code.Substring(0, separator));
	}

	static Dictionary<string, string> Read(string path)
		=> XDocument.Load(path).Root!.Elements("data").ToDictionary(data => (string)data.Attribute("name")!, data => (string?)data.Element("value") ?? "");
}
