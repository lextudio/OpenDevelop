using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Templates;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The name New Item proposes.</summary>
public class ItemNameProposalTests
{
	[Theory]
	[InlineData("Class1", "Class1")]
	[InlineData("Class1", "Class2", "/p/Class1.cs")]
	[InlineData("Class1", "Class3", "/p/class1.cs", "/p/Class2.razor.css")]
	[InlineData("Index", "Index")]
	[InlineData("Index", "Index1", "/p/Index.cshtml")]
	[InlineData("global.json", "global.json", "/p/global.json")]
	[InlineData(null, "File2", "/p/File1.txt")]
	public void ItIsFree(string defaultName, string expected, params string[] files)
		=> Assert.Equal(expected, new TemplateSummary("id", "short", "Name", null, new Dictionary<string, string>()) { DefaultName = defaultName }.ProposeItemName(files));

	[Fact]
	public async Task TheClassTemplateOfTheSdkProposesClass1()
	{
		using var service = new TemplateDiscoveryService();
		var templates = await service.GetInstalledTemplatesAsync(TestContext.Current.CancellationToken);
		Assert.All(templates.Where(t => t.ShortName == "class" && t.Language == "C#"), t => Assert.Equal("Class1", t.DefaultName));
		Assert.Contains(templates, t => t.ShortName == "class" && t.Language == "C#");
	}

	[Fact]
	public void EachItemTemplateOfTheIdeHasAName()
	{
		var folder = Path.Combine(ProductCopyrightTests.RepositoryRoot(), "src", "Main", "SharpDevelop", "Templates", "Bundled");
		var items = Directory.EnumerateFiles(folder, "template.json", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
			.Select(file => JsonDocument.Parse(File.ReadAllText(file)).RootElement)
			.Where(t => t.GetProperty("tags").GetProperty("type").GetString() == "item").ToList();
		Assert.NotEmpty(items);
		Assert.All(items, t => Assert.False(string.IsNullOrEmpty(t.GetProperty("defaultName").GetString())));
	}
}
