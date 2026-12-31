using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// An add-in brings its own texts in .vsextension/string-resources.json, with a folder for each language beside it; only the
/// texts of the IDE itself and those that many add-ins share are in data/resources. A key that is in neither place shows up in
/// the UI as "${res:...}", and only when somebody opens that window, so the sources are checked here.
/// </summary>
public sealed class AddInStringResourcesTests
{
	const string FileName = "string-resources.json";
	static readonly string Root = ProductCopyrightTests.RepositoryRoot();
	static readonly string AddIns = Path.Combine(Root, "src", "AddIns");
	static readonly string Resources = Path.Combine(Root, "data", "resources");

	// ${res:A.Key}, {core:Localize A.Key}, ResourceService.GetString("A.Key") and "%A.Key%". A key without a dot is an example in
	// a comment, and one that is put together at run time cannot be read from the source.
	static readonly Regex NamedKey = new Regex("""
		\$\{res:(?<key>\w+(?:\.\w+)+)\}|\{\w+:Localize\s+(?:Key=)?(?<key>\w+(?:\.\w+)+)\s*[,}]|ResourceService\.GetString\("(?<key>\w+(?:\.\w+)+)"\)|"%(?<key>\w+(?:\.\w+)+)%"
		""".Trim(), RegexOptions.CultureInvariant | RegexOptions.Compiled);

	/// <summary>Faults that were there before this test. Take the key out when it has a text.</summary>
	static readonly HashSet<string> KnownMissing = new(StringComparer.Ordinal) { "XML.MainMenu.DebugMenu.Error.IsDebugging" };

	public static TheoryData<string> AddInFolders()
	{
		var data = new TheoryData<string>();
		foreach (string category in Directory.GetDirectories(AddIns))
			foreach (string addIn in Directory.GetDirectories(category))
				data.Add(Path.GetRelativePath(AddIns, addIn).Replace('\\', '/'));
		return data;
	}

	public static TheoryData<string> StringFiles()
	{
		var data = new TheoryData<string>();
		foreach (string addIn in Directory.GetDirectories(AddIns).SelectMany(Directory.GetDirectories))
			foreach (string file in NeutralFiles(addIn))
				data.Add(Path.GetRelativePath(AddIns, file).Replace('\\', '/'));
		return data;
	}

	[Theory]
	[MemberData(nameof(AddInFolders))]
	public void EveryNamedText_IsTheAddInsOwnOrTheIdes(string addIn)
	{
		string folder = Path.Combine(AddIns, addIn);
		var known = IdeKeys();
		foreach (string file in NeutralFiles(folder))
			known.UnionWith(Read(file).Keys);
		AssertKnown(folder, known);
	}

	[Fact]
	public void EveryTextTheIdeNames_IsTheIdes() => AssertKnown(Path.Combine(Root, "src", "Main"), IdeKeys());

	/// <summary>The keys depend on the chosen scheme, so a walkthrough names them with a tag such as ${Key:Build}. An unknown tag would be shown as it stands.</summary>
	[Fact]
	public void AWalkthrough_NamesAKeyByItsTag()
	{
		var texts = XDocument.Load(Path.Combine(Resources, "StringResources.resx")).Root!.Elements("data")
			.Select(data => (Key: (string)data.Attribute("name")!, Text: data.Element("value")!.Value))
			.Concat(Directory.GetDirectories(AddIns).SelectMany(Directory.GetDirectories).SelectMany(NeutralFiles).SelectMany(Read).Select(text => (text.Key, Text: text.Value)));
		var wrong = texts.Where(text => text.Key.StartsWith("Walkthrough.", StringComparison.Ordinal) && Regex.IsMatch(text.Text, @"\bF([1-9]|1[0-2])\b")).Select(text => text.Key).ToList();
		foreach (string file in Directory.GetFiles(Path.Combine(Root, "translations", "xliff"), "*.xlf"))
			wrong.AddRange(Regex.Matches(File.ReadAllText(file), @"\$\{Key:(\w*)\}").Select(tag => tag.Groups[1].Value)
				.Where(tag => !ICSharpCode.Core.Presentation.ShortcutTagProvider.Commands.ContainsKey(tag)).Distinct().Select(tag => Path.GetFileName(file) + ": " + tag));
		Assert.Empty(wrong);
	}
	// A property and its value: SizeToContent="{od:Localize Global.Height}", or the two attributes of a Setter.
	static readonly Regex TextOfAProperty = new Regex("""
		(?:Property="(?<name>[\w.]+)"\s+Value|(?<name>[\w.:]+))="\{(?:\w+:Localize\s|x:Static\s+\w+:Resources\.)
		""".Trim(), RegexOptions.CultureInvariant | RegexOptions.Compiled);

	/// <summary>SizeToContent="Height" was once taken for a text: in German "Höhe" sets nothing, and the window has its default height.</summary>
	[Fact]
	public void OnlyPropertiesThatShowAText_AreTranslated()
	{
		string[] textual = ["Content", "Header", "Text", "ToolTip", "Title", "Description", "AutomationProperties.Name"];
		var wrong = new List<string>();
		int found = 0;
		foreach (string file in Sources(Path.Combine(Root, "src")).Where(file => file.EndsWith(".xaml", StringComparison.Ordinal))) {
			foreach (Match match in TextOfAProperty.Matches(File.ReadAllText(file))) {
				string name = match.Groups["name"].Value;
				found++;
				if (name == "SizeToContent" || !textual.Any(text => name.EndsWith(text, StringComparison.Ordinal)))
					wrong.Add(name + " (" + Path.GetRelativePath(Root, file) + ")");
			}
		}
		Assert.True(found > 500, "found " + found);
		Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
	}

	[Theory]
	[MemberData(nameof(StringFiles))]
	public void EveryLanguage_HasTheSameTexts(string file)
	{
		var neutral = Read(Path.Combine(AddIns, file));
		string folder = TranslatedFiles.Folder("src/AddIns/" + Path.GetDirectoryName(file));
		var languages = Languages();
		Assert.Equal(languages, Directory.GetDirectories(folder).Select(directory => Path.GetFileName(directory)!).Order(StringComparer.Ordinal));
		foreach (string language in languages) {
			var translated = Read(Path.Combine(folder, language, FileName));
			Assert.True(neutral.Keys.ToHashSet().SetEquals(translated.Keys), language + " differs in: "
				+ string.Join(", ", neutral.Keys.Except(translated.Keys).Concat(translated.Keys.Except(neutral.Keys))));
			// string.Format throws for a number that the caller does not pass.
			var extra = translated.Where(pair => Numbered(pair.Value).Except(Numbered(neutral[pair.Key])).Any()).Select(pair => pair.Key).ToList();
			Assert.True(extra.Count == 0, language + " has placeholders English does not have: " + string.Join(", ", extra));
			var damaged = translated.Where(pair => pair.Value.Contains('\uFFFD') || pair.Value.Contains("???")).Select(pair => pair.Key).ToList();
			Assert.True(damaged.Count == 0, language + " has damaged texts: " + string.Join(", ", damaged));
		}
	}

	/// <summary>All texts are looked up in one list, so the first add-in's text would be shown in every other one.</summary>
	[Fact]
	public void ATextThatSeveralAddInsBring_IsTheSame()
	{
		var different = new List<string>();
		foreach (string language in Languages().Prepend("")) {
			var seen = new Dictionary<string, string>(StringComparer.Ordinal);
			foreach (string file in StringFiles().Select(row => row.Data)) {
				foreach (var (key, text) in Read(TranslatedFiles.OfAddIn("src/AddIns/" + Path.GetDirectoryName(Path.GetDirectoryName(file)), language))) {
					if (!seen.TryAdd(key, text) && seen[key] != text)
						different.Add(language + " " + key + " (" + file + ")");
				}
			}
		}
		Assert.True(different.Count == 0, string.Join(Environment.NewLine, different));
	}

	static void AssertKnown(string folder, HashSet<string> known)
	{
		var missing = new SortedSet<string>(StringComparer.Ordinal);
		foreach (string file in Sources(folder)) {
			foreach (Match match in NamedKey.Matches(File.ReadAllText(file))) {
				string key = match.Groups["key"].Value;
				if (!known.Contains(key) && !KnownMissing.Contains(key))
					missing.Add(key + " (" + Path.GetRelativePath(Root, file) + ")");
			}
		}
		Assert.True(missing.Count == 0, "No text for:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
	}

	static IEnumerable<string> Sources(string folder)
	{
		foreach (string file in Directory.EnumerateFiles(folder)) {
			if (Path.GetExtension(file) is ".cs" or ".vb" or ".fs" or ".xaml" or ".addin")
				yield return file;
		}
		foreach (string child in Directory.EnumerateDirectories(folder)) {
			string name = Path.GetFileName(child);
			if (name is "bin" or "obj" or "Test" or "Tests" || name.EndsWith(".Tests", StringComparison.Ordinal))
				continue;
			foreach (string file in Sources(child))
				yield return file;
		}
	}

	static IEnumerable<string> NeutralFiles(string folder)
		=> new[] { folder }.Concat(Directory.GetDirectories(folder)).Concat(Directory.GetDirectories(folder).SelectMany(Directory.GetDirectories))
			.Select(directory => Path.Combine(directory, ".vsextension", FileName)).Where(File.Exists);

	static List<string> Languages() => TranslatedFiles.OfTheIde()
		.Select(file => Path.GetFileNameWithoutExtension(file).Substring("StringResources.".Length)).Order(StringComparer.Ordinal).ToList();

	static HashSet<string> IdeKeys() => XDocument.Load(Path.Combine(Resources, "StringResources.resx")).Root!.Elements("data")
		.Select(data => (string)data.Attribute("name")!).ToHashSet(StringComparer.Ordinal);

	static Dictionary<string, string> Read(string file) => JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))!;

	static IEnumerable<string> Numbered(string text) => Regex.Matches(text, @"\{\d+").Select(match => match.Value);
}
