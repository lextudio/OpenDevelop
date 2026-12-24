using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The tab is the only place that says a file is decompiled.</summary>
public class DecompiledDocumentTests
{
	[Fact]
	public void OnlyFilesOfADecompiledAssembly_AreMarked()
	{
		string root = Path.Combine(Path.GetTempPath(), "od-decompiled-" + Guid.NewGuid().ToString("N"));
		var from = new DecompiledFrom("Newtonsoft.Json", "13.0.3", new Version(13, 0, 0, 0), Path.Combine(root, "Newtonsoft.Json.dll"));
		var decompiled = new ReadOnlyProject("Newtonsoft.Json 13.0.3", Path.Combine(root, "json"), ["JsonConvert.cs"]) { DecompiledFrom = from };
		var other = new ReadOnlyProject("Sources", Path.Combine(root, "sources"), ["A.cs"]);
		Assert.True(ReadOnlyProjects.Open(decompiled));
		Assert.True(ReadOnlyProjects.Open(other));
		try {
			Assert.Same(from, DecompiledDocument.Find(Path.Combine(root, "json", "JsonConvert.cs")));
			Assert.Null(DecompiledDocument.Find(Path.Combine(root, "sources", "A.cs")));
			// Not by the look of the path
			Assert.Null(DecompiledDocument.Find(Path.Combine(root, "json-2", "JsonConvert.cs")));
			Assert.Null(DecompiledDocument.Find(null));
		} finally {
			ReadOnlyProjects.Close(decompiled);
			ReadOnlyProjects.Close(other);
		}
		Assert.Null(DecompiledDocument.Find(Path.Combine(root, "json", "JsonConvert.cs")));
	}

	[Theory]
	[InlineData("JsonConvert [decompiled]", "JsonConvert", " [decompiled]")]
	[InlineData("Program.cs", "Program.cs", "")]
	[InlineData("a [1].cs", "a [1].cs", "")]
	[InlineData("[x]", "[x]", "")]
	[InlineData("", "", "")]
	public void ATitle_IsCutBeforeTheMark(string title, string name, string suffix)
		=> Assert.Equal((name, suffix), DecompiledDocument.SplitTitle(title));

	[Fact]
	public void EveryLanguageKeepsThePlaceholders()
	{
		string folder = AppContext.BaseDirectory;
		while (!Directory.Exists(Path.Combine(folder, "data", "resources")))
			folder = Path.GetDirectoryName(folder)!;
		var files = Directory.GetFiles(Path.Combine(folder, "data", "resources"), "StringResources*.resx");
		Assert.Equal(22, files.Length);
		foreach (string file in files) {
			var texts = XDocument.Load(file).Root!.Elements("data").ToLookup(data => (string)data.Attribute("name")!, data => data.Element("value")!.Value);
			string title = Assert.Single(texts["MainWindow.DecompiledDocument.Title"]);
			Assert.Contains("${Name}", title);
			// The tab cuts the name of a long title and keeps the rest.
			Assert.Equal("${Name}", DecompiledDocument.SplitTitle(title).Name);
			string toolTip = Assert.Single(texts["MainWindow.DecompiledDocument.ToolTip"]);
			Assert.Contains("${Name}", toolTip);
			Assert.Contains("${Version}", toolTip);
			Assert.Contains("${Version}", Assert.Single(texts["MainWindow.DecompiledDocument.AssemblyVersion"]));
		}
	}
}
