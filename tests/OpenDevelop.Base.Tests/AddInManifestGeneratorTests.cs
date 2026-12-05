using System.Linq;
using System.Xml.Linq;
using OpenDevelop.Extensibility.Build;
using Xunit;

namespace OpenDevelop.Base.Tests;

// The generator runs over this test assembly, whose only [Contribution] command is
// ExtensionCommandFactoryTests.RecordingCommand (placed in the Tools menu) and which has no [Contribution] Extension.
public class AddInManifestGeneratorTests
{
	static XElement Generate() => AddInManifestGenerator.Generate(typeof(AddInManifestGeneratorTests).Assembly).Root!;

	[Fact]
	public void Manifest_ImportsTheAssembly_AndFallsBackToItsNameWithoutExtensionMetadata()
	{
		XElement addIn = Generate();
		string name = typeof(AddInManifestGeneratorTests).Assembly.GetName().Name!;
		Assert.Equal("AddIn", addIn.Name.LocalName);
		Assert.Equal(name, (string?)addIn.Element("Manifest")!.Element("Identity")!.Attribute("name"));
		Assert.Equal(name + ".dll", (string?)addIn.Element("Runtime")!.Element("Import")!.Attribute("assembly"));
	}

	[Fact]
	public void Manifest_PlacesEachContributedCommandAsAMenuItem_OnlyForContributions()
	{
		XElement addIn = Generate();
		var items = addIn.Elements("Path").SelectMany(p => p.Elements("MenuItem").Select(i => (Path: (string?)p.Attribute("name"), Item: i))).ToArray();
		var (path, item) = Assert.Single(items);
		Assert.Equal("/SharpDevelop/Workbench/MainMenu/Tools", path);
		string type = typeof(ExtensionCommandFactoryTests.RecordingCommand).FullName!;
		Assert.Equal(type, (string?)item.Attribute("class"));
		Assert.Equal(type, (string?)item.Attribute("id"));
		Assert.Equal("Record", (string?)item.Attribute("label"));
		// ThrowingCommand has no [Contribution] and must not appear.
		Assert.DoesNotContain(items, i => ((string?)i.Item.Attribute("class"))!.EndsWith("ThrowingCommand"));
	}
}
