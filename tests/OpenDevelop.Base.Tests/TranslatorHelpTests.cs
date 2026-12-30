using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Translations;
using LeXtudio.Translation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>What the Translator shows about the selected entry of a translation project: the related entries, and where the program has the text.</summary>
[Collection(ProcessWideStateCollection.Name)]
public sealed class TranslatorHelpTests : IDisposable
{
	readonly string folder = Directory.CreateTempSubdirectory("od-translator-").FullName;

	public TranslatorHelpTests() => SD.TearDownForUnitTests(); // no resource service that another test may have left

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

	[Fact]
	public void The_state_says_how_far_an_entry_is()
	{
		var rows = Model(("A", "Open", ""), ("B", "Close", "Zu")).AllRows.ToDictionary(r => r.Context);
		Assert.Equal((WorkflowStep.Untranslated, WorkflowStep.ToReview), (WorkflowTip.StepOf(rows["A"]), WorkflowTip.StepOf(rows["B"])));
		Assert.Equal(["${res:Translator.State.Next.Untranslated}"], WorkflowTip.Describe(rows["A"]));
		Assert.Equal(["${res:Translator.State.Next.ToReview}"], WorkflowTip.Describe(rows["B"]));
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
	public void A_menu_is_put_together_from_its_files()
	{
		Write("Main.addin", """
			<AddIn>
			  <Path name="/Workbench/MainMenu">
			    <MenuItem id="File" label="${res:Menu.File}" type="Menu">
			      <MenuItem id="Open" label="${res:Menu.Open}" type="Menu" />
			      <MenuItem id="Line" type="Separator" />
			      <Condition name="Any"><MenuItem id="Print" label="${res:Menu.Print}" shortcut="Control|P" /></Condition>
			    </MenuItem>
			  </Path>
			</AddIn>
			""");
		Write("Other.addin", """<AddIn><Path name="/Workbench/MainMenu/File"><MenuItem id="Close" insertafter="Open" label="${res:Menu.Close}" /><MenuItem id="New" insertbefore="Open" label="${res:Menu.New}" /></Path></AddIn>""");
		Write("Commands.cs", """
			class CloneCommand : Command
			{
				public override CommandConfiguration CommandConfiguration => new("${res:Menu.Clone}") { Placements = [CommandPlacement.KnownPlacements.FileMenu] };
			}
			class ToolCommand : Command
			{
				public override CommandConfiguration CommandConfiguration => new("${res:Menu.Tool}") { Placements = [CommandPlacement.KnownPlacements.StandardToolBar] };
			}
			""");
		var names = new HashSet<string> { "Menu.File", "Menu.New", "Menu.Open", "Menu.Close", "Menu.Print", "Menu.Clone", "Menu.Tool" };
		var places = TextPlaces.Find(folder, names, placement => placement == "FileMenu" ? "/Workbench/MainMenu/File" : null);

		var menu = places.MenuOf("Menu.Clone");
		Assert.Equal(["Menu.New", "Menu.Open", "Menu.Close", "", "Menu.Print", "Menu.Clone"], menu.Entries.Select(e => e.Name));
		Assert.Equal(["${res:Menu.File}"], menu.Titles);
		Assert.Equal(("Ctrl+P", true, false), (menu.Entries[4].Shortcut, menu.Entries[1].HasSubmenu, menu.IsBar));
		Assert.True(places.MenuOf("Menu.File").IsBar);
		Assert.Null(places.MenuOf("Menu.Tool"));
	}

	[Theory]
	[InlineData("&File", 'F')]
	[InlineData("\u6587\u4EF6(&f)", 'F')]
	[InlineData("Find && &Replace", 'R')]
	[InlineData("Find && Replace", '\0')]
	public void The_access_key_of_a_menu_item_is_found(string text, char expected) => Assert.Equal(expected, MenuPreview.KeyOf(text));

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

	[Theory]
	[InlineData("Copied {0} of {1:N0}, {0} left", "{0} {1:N0}")]
	[InlineData("${AppName} {{0}}", "${AppName}")]
	[InlineData("Find & Replace", "")]
	public void The_placeholders_of_a_text_are_found(string text, string expected) => Assert.Equal(expected, string.Join(" ", RelatedEntries.PlaceholdersOf(text)));

	[Fact]
	public void The_work_goes_on_where_it_was_left()
	{
		var settings = new ICSharpCode.Core.Properties();
		Assert.Null(LastPlace.Of(settings, "de"));
		Assert.Equal("", LastPlace.LanguageOf(settings));
		var rows = Model(("A", "Open", "Auf"), ("B", "Close", "Zu"), ("C", "Save", "")).AllRows;
		new LastPlace(rows[1].File.Name, "B", "", 2, true, false).Keep(settings, "de");
		new LastPlace(rows[1].File.Name, "Gone", "Strings.resx", 0, false, true).Keep(settings, "zh-Hans");

		var path = Path.Combine(folder, "settings.xml");
		settings.Save(ICSharpCode.Core.FileName.Create(path));
		settings = ICSharpCode.Core.Properties.Load(ICSharpCode.Core.FileName.Create(path));
		Assert.Equal("zh-Hans", LastPlace.LanguageOf(settings));
		var last = LastPlace.Of(settings, "de");
		Assert.Equal(new LastPlace(rows[1].File.Name, "B", "", 2, true, false), last);
		Assert.Same(rows[1], last.FindIn(rows, rows));
		Assert.Same(rows[2], last.FindIn(rows, [rows[0], rows[2]])); // it was reviewed and is hidden now
		Assert.Null(LastPlace.Of(settings, "zh-Hans").FindIn(rows, rows));
	}

	void Write(string path, string text)
	{
		path = Path.Combine(folder, path);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, text);
	}
}
