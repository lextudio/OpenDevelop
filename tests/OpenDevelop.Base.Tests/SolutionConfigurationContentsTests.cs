using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class SolutionConfigurationContentsTests
{
	static string CreateFor(int count) => SolutionConfigurationContents.Create(
		Enumerable.Range(0, count).Select(i => (Guid.NewGuid(), Path.Combine(Path.GetTempPath(), "My Project\u3000" + i, "p.csproj"),
			new ConfigurationAndPlatform("Debug", i == 0 ? "Any CPU" : "x64"))).ToList());

	[Fact]
	public void ListsEachProjectByGuidAndPathWithMSBuildPlatformNames()
	{
		var projects = XElement.Parse(CreateFor(2)).Elements("ProjectConfiguration").ToList();

		Assert.Equal(new[] { "Debug|AnyCPU", "Debug|x64" }, projects.Select(p => p.Value));
		Assert.All(projects, p => Assert.EndsWith("p.csproj", (string)p.Attribute("AbsolutePath")));
		Assert.All(projects, p => Assert.True(Guid.TryParse((string)p.Attribute("Project"), out _)));
	}

	[Fact]
	public void ArgumentIsEscapedAndUnescapesToTheContents()
	{
		string contents = CreateFor(2);

		string argument = SolutionConfigurationContents.ToArgument(contents);

		Assert.StartsWith("-p:CurrentSolutionConfigurationContents=", argument);
		string value = argument.Substring(argument.IndexOf('=') + 1);
		Assert.DoesNotContain(value, c => " \"<>{};|".IndexOf(c) >= 0);
		Assert.Equal(contents, Uri.UnescapeDataString(value));
	}

	[Fact]
	public void LongContentsGoIntoAResponseFile()
	{
		string contents = CreateFor(300);

		string argument = SolutionConfigurationContents.ToArgument(contents);

		Assert.StartsWith("@", argument);
		Assert.Equal(argument, SolutionConfigurationContents.ToArgument(contents));
		string written = File.ReadAllText(argument.Substring(1));
		Assert.Equal(contents, Uri.UnescapeDataString(written.Substring(written.IndexOf('=') + 1)));
		File.Delete(argument.Substring(1));
	}
}

public class ReferenceResolutionTraversalConfigurationTests
{
	[Fact]
	public void EachProjectGetsItsConfigurationAndTheSharedTable()
	{
		var xml = XElement.Parse(ReferenceResolutionBatch.CreateResolveReferencesTraversal(
			new[] { ("a.csproj", (string)null, (string)null), ("b.csproj", (string)null, (string)null) }, null,
			new[] { ("Debug", "x64"), ("Release", (string)null) },
			"<SolutionConfiguration />"));

		var properties = xml.Elements("ItemGroup").Elements("ODProject").Select(p => (string)p.Attribute("Properties")).ToList();
		Assert.EndsWith(";Configuration=Debug;Platform=x64", properties[0]);
		Assert.EndsWith(";Configuration=Release", properties[1]);
		Assert.Equal("<SolutionConfiguration />", Uri.UnescapeDataString((string)xml.Element("PropertyGroup")));
		// Every call that resolves a project names the table, so each sees the same global properties.
		Assert.All(xml.Descendants("MSBuild"), call => Assert.EndsWith(
			";CurrentSolutionConfigurationContents=$(ODSolutionConfiguration)", (string)call.Attribute("Properties")));
	}
}
