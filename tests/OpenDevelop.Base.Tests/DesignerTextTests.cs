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

public sealed class DesignerTextTests
{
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
