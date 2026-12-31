using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class DesignerTextTests : IDisposable
{
	public void Dispose() => SD.TearDownForUnitTests();

	/// <summary>Only what the design host says about a collection or a transform: a text of the user can look the same.</summary>
	[Theory]
	[InlineData("Collection", "ItemsCollection", "(0 items)", "({0} items) in German 0")]
	[InlineData("Collection", "ItemsCollection", "(1 page)", "(1 page) in German")]
	[InlineData("Collection", "", "(Collection)", "(Collection)")]
	[InlineData("Collection", "", "(3 wishes)", "(3 wishes)")]
	[InlineData("String", "", "(2 items)", "(2 items)")]
	[InlineData("String", "Transform", "(none)", "(none) in German")]
	[InlineData("String", "ResourceImage", "(none)", "(none)")]
	public void Value_TranslatesOnlyTheTextsOfTheHost(string kind, string editor, string value, string expected)
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) => name != "GetString" ? null : arguments[0] switch {
			"Designer.Count.Item" => "({0} items) in German {0}",
			"Designer.Count.Page.One" => "(1 page) in German",
			"Designer.Properties.None" => "(none) in German",
			_ => null
		}));
		Assert.Equal(expected.Replace("{0}", "0"), DesignerText.Value(new DesignerPropertyInfo { Kind = kind, EditorKind = editor, Value = value }));
	}

	[Theory]
	[InlineData("LinearGradient", 3, "3 Stopps")]
	[InlineData("LinearGradient", 1, "Linear gradient (1 stop)")]
	[InlineData("RadialGradient", 2, "Radial gradient (2 stops)")]
	[InlineData("Null", 0, "No brush")]
	[InlineData("Image", 0, "Bild (a.png)")]
	[InlineData("Drawing", 0, "Drawing brush")]
	[InlineData("Solid", 0, "from the host")]
	[InlineData("Resource", 0, "from the host")]
	[InlineData("ColorResource", 0, "from the host")]
	public void Value_NamesTheBrush(string kind, int stops, string expected)
	{
		Answer(new() { ["Designer.Brush.LinearStops"] = "{0} Stopps", ["Designer.Brush.Image"] = "Bild" });
		var brush = new DesignerBrushInfo { Kind = kind, ImageSource = "a.png" };
		for (var i = 0; i < stops; i++) brush.Stops.Add(new());
		Assert.Equal(expected, DesignerText.Value(new DesignerPropertyInfo { EditorKind = "Brush", Brush = brush, Value = "from the host" }));
	}

	/// <summary>A property of the user's control keeps its name, also where it reads like one of the host's rows.</summary>
	[Theory]
	[InlineData("Inlines", "Formatted Text", "RichText", "Formatierter Text", "")]
	[InlineData("ShowSampleData", "Show Sample Data", "", "Beispieldaten anzeigen", "Nur im Designer")]
	[InlineData("Caption", "Formatted Text", "", "Formatted Text", "")]
	[InlineData("Sample", "Show Sample Data", "", "Show Sample Data", "")]
	[InlineData("Width", "", "", "Width", "")]
	public void Name_TranslatesOnlyTheRowsOfTheHost(string name, string displayName, string editor, string expected, string description)
	{
		Answer(new() { ["Designer.FormattedText.Title"] = "Formatierter Text", ["Designer.SampleData.Show"] = "Beispieldaten anzeigen", ["Designer.SampleData.Show.Description"] = "Nur im Designer" });
		var property = new DesignerPropertyInfo { Name = name, DisplayName = displayName, EditorKind = editor };
		Assert.Equal((expected, description), (DesignerText.Name(property), DesignerText.Description(property)));
	}

	/// <summary>The commands for the rows and columns of a TableLayoutPanel were English in every language.</summary>
	[Theory]
	[InlineData("Remove This Column", "Diese Spalte entfernen")]
	[InlineData("Column Size: AutoSize", "Spaltengröße: AutoSize")]
	[InlineData("Row Size: Percent", "Row Size: Percent")]
	[InlineData("Edit Rows and Columns...", "Zeilen und Spalten bearbeiten...")]
	[InlineData("Verb: of a control", "Verb: of a control")]
	public void TableCommand_IsTranslated(string english, string expected)
	{
		Answer(new() { ["Designer.Menu.RemoveThisColumn"] = "Diese Spalte entfernen", ["Designer.Grid.ColumnSize"] = "Spaltengröße: {0}", ["Designer.Grid.EditRowsAndColumns"] = "Zeilen und Spalten bearbeiten" });
		Assert.Equal(expected, DesignerText.TableCommand(english));
	}

	static void Answer(Dictionary<string, string> texts)
	{
		SD.InitializeForUnitTests();
		SD.Services.AddService(typeof(IResourceService), FileChangeWatcherTests.Answering<IResourceService>.Create((name, arguments) =>
			name == "GetString" ? texts.GetValueOrDefault((string)arguments[0]!) : null));
	}

	/// <summary>Get falls back to the English text without a word, so a wrong name would never be noticed.</summary>
	[Fact]
	public void EveryDesignerText_HasItsResource()
	{
		var root = AppContext.BaseDirectory;
		while (!File.Exists(Path.Combine(root, "OpenDevelop.Mvp.slnx"))) root = Path.GetDirectoryName(root)!;
		var resources = XDocument.Load(Path.Combine(root, "data/resources/StringResources.resx")).Root!.Elements("data")
			.ToDictionary(data => data.Attribute("name")!.Value, data => data.Element("value")!.Value);
		foreach (var addIn in new[] { "FormsDesigner/Project", "WpfDesign/WpfDesign.AddIn", "DesignerCanvas" })
			OptionsPageResourcesTests.AddStringsOf("src/AddIns/DisplayBindings/" + addIn, "", resources);

		Assert.All(DesignerText.MenuWords, word => Assert.Equal(word, resources.GetValueOrDefault(DesignerText.MenuResource(word))));
		Assert.All(DesignerText.CategoryWords, word => Assert.Equal(word, resources.GetValueOrDefault(DesignerText.CategoryResource(word))));
		Assert.All(DesignerText.CountWords, word => Assert.Equal(($"(1 {word})", $"({{0}} {word}s)"),
			(resources.GetValueOrDefault(DesignerText.CountResource(word, one: true)), resources.GetValueOrDefault(DesignerText.CountResource(word, one: false)))));
		var used = new[] { "src/Main/Designer/Designer.Presentation", "src/Main/SharpDevelop/Gui", "src/AddIns/DisplayBindings/FormsDesigner/Project/Src", "src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src" }
			.SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), "DesignerText\\.Get\\(\"([^\"]+)\", \"([^\"]+)\"\\)")).ToArray();
		Assert.NotEmpty(used);
		Assert.All(used, text => Assert.Equal(Regex.Unescape(text.Groups[2].Value), resources.GetValueOrDefault(text.Groups[1].Value)));
	}
}
