using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using ICSharpCode.SharpDevelop.Designer.Presentation;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class DesignerTextTests
{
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
		var used = new[] { "src/Main/Designer/Designer.Presentation", "src/Main/SharpDevelop/Gui", "src/AddIns/DisplayBindings/FormsDesigner/Project/Src", "src/AddIns/DisplayBindings/WpfDesign/WpfDesign.AddIn/Src" }
			.SelectMany(directory => Directory.EnumerateFiles(Path.Combine(root, directory), "*.cs", SearchOption.AllDirectories))
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), "DesignerText\\.Get\\(\"([^\"]+)\", \"([^\"]+)\"\\)")).ToArray();
		Assert.NotEmpty(used);
		Assert.All(used, text => Assert.Equal(text.Groups[2].Value, resources.GetValueOrDefault(text.Groups[1].Value)));
	}
}
