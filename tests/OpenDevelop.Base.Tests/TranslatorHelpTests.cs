using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.Translations;
using LeXtudio.Translation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Translator shows about the selected entry of a translation project: the related entries, and where the program has the text.</summary>
public sealed class TranslatorHelpTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("od-translator-").FullName;

	public void Dispose() => Directory.Delete(folder, true);

	internal static TranslatorModel Model(params (string Name, string Source, string Translation)[] entries)
	{
		static string Json(IEnumerable<(string Name, string Text)> texts) => "{" + string.Join(",", texts.Select(t => "\"" + t.Name + "\": \"" + t.Text + "\"")) + "}";
		var model = new TranslatorModel { Glossary = new TranslationGlossary("folder = Ordner") };
		model.SetFormat(new JsonStringsFormat(Json(entries.Select(e => (e.Name, e.Source))), "de"));
		model.Load(Json(entries.Where(e => e.Translation.Length > 0).Select(e => (e.Name, e.Translation))));
		return model;
	}

	[Fact]
	public void Related_entries_are_listed_once_with_the_most_telling_reason_first()
	{
		var model = Model(("Menu.Open", "&Open Folder...", "&Ordner öffnen..."), ("Menu.Close", "Close", ""), ("Page.Open", "Open folder", "Verzeichnis öffnen"),
			("Page.OpenLast", "Open last folder", "Letzten Ordner öffnen"), ("Page.Save", "Save", "Speichern"), ("Page.Missing", "Open Folder", ""));
		var related = new RelatedEntries(model.AllRows).Of(model.AllRows.First(r => r.Context == "Menu.Open"));

		// "Page.Missing" has nothing to compare with; "Menu.Close" stands beside the entry.
		Assert.Equal([("Page.Open", EntryRelation.SameText), ("Page.OpenLast", EntryRelation.SimilarText), ("Menu.Close", EntryRelation.Nearby)],
			related.Select(r => (r.Row.Context, r.Relation)));
	}

	[Theory]
	[InlineData("Save &As...", "Save As...")]
	[InlineData("保存(&S)", "保存")]
	[InlineData("Find & Replace", "Find & Replace")]
	public void The_access_key_is_left_out(string text, string expected) => Assert.Equal(expected, RelatedEntries.WithoutAccessKey(text));

	[Theory]
	[InlineData("XML.MainMenu.FileMenu.New", true)]
	[InlineData("XML.MainMenu.FileMenu.New.Description", false)]
	[InlineData("Global.OK", true)]
	[InlineData("My.Global.OK", false)]
	[InlineData("XMLxMainMenu.FileMenu", false)]
	public void A_project_names_the_texts_to_start_with(string name, bool expected)
	{
		Assert.Equal(expected, new NamePatterns(" XML.MainMenu.*;\n Global.*; !*.Description ").Matches(name));
		Assert.False(new NamePatterns("").Matches(name));
	}

	[Fact]
	public void A_place_says_the_page_the_heading_and_the_control()
	{
		Write("src/Pages.cs", """
			[Contribution]
			public sealed class GeneralPage : OptionsPage
			{
				public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:Page.Title}") { ParentCategory = KnownSettingCategories.TextEditor };
				object Content => new GeneralView();
			}

			public sealed class CloneCommand : Command
			{
				CommandConfiguration Configuration => new("${res:Clone.Title}") { Placements = [CommandPlacement.KnownPlacements.FileMenu] };
			}
			""");
		Write("src/GeneralView.xaml", """
			<UserControl x:Class="Sample.GeneralView" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" xmlns:core="core">
			  <GroupBox Header="{core:Localize Page.Group}">
			    <CheckBox Content="{core:Localize Page.Wrap}" />
			  </GroupBox>
			</UserControl>
			""");
		Write("src/bin/Copy.cs", "// Page.Wrap");
		Write("other/.git", "gitdir: elsewhere");
		Write("other/Copy.cs", "// Page.Wrap");
		Write("src/Broken.xaml", "<Page Page.Wrap");

		var places = TextPlaces.Find(folder, new HashSet<string> { "Page.Title", "Page.Group", "Page.Wrap", "Clone.Title", "Unused" });

		const string options = "${res:Dialog.Options.TreeViewOptions.DialogName}";
		var wrap = Assert.Single(places.Of("Page.Wrap"));
		Assert.Equal([options, "Text Editor", "${res:Page.Title}", "${res:Page.Group}", "Check Box"], wrap.Parts);
		Assert.Equal(("GeneralView.xaml", 3), (Path.GetFileName(wrap.Path), wrap.Line));
		Assert.Equal([options, "Text Editor", "${res:Page.Title}", "Group Box"], Assert.Single(places.Of("Page.Group")).Parts);
		Assert.Equal([options, "Text Editor"], Assert.Single(places.Of("Page.Title")).Parts);
		Assert.Equal(["File Menu"], Assert.Single(places.Of("Clone.Title")).Parts);
		Assert.Empty(places.Of("Unused"));
	}

	[Fact]
	public void The_sources_are_found_in_a_repository_and_in_a_source_archive()
	{
		var project = Path.Combine(folder, "code", "translations", "App.transproj");
		string[] files = [Path.Combine(folder, "code", "data", "Strings.resx"), Path.Combine(folder, "code", "src", "AddIn", "string-resources.json")];
		Assert.Equal(Path.Combine(folder, "code"), TextPlaces.RootOf(project, files));
		Assert.Equal(Path.Combine(folder, "code", "translations"), TextPlaces.RootOf(project, []));
		Write(".git", "gitdir: elsewhere");
		Assert.Equal(folder, TextPlaces.RootOf(project, files));
	}

	void Write(string path, string text)
	{
		path = Path.Combine(folder, path);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
	}
}
