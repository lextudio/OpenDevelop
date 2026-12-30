using System.Linq;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class SlnxConfigurationsTests
{
	static readonly string[] AnyCpu = { "Any CPU" };

	static (XElement Root, XElement Project) Parse(string xml)
	{
		var root = XElement.Parse(xml);
		return (root, root.Descendants("Project").Single());
	}

	[Fact]
	public void AProjectHasTheSameIdAtEveryOpen()
	{
		Assert.Equal(new System.Guid("4266023a-1992-4155-e6e3-b5a0b849d3ba"), SlnxConfigurations.ProjectId("src/A/A.csproj"));
		Assert.Equal(SlnxConfigurations.ProjectId("src/A/A.csproj"), SlnxConfigurations.ProjectId(@"src\A\A.csproj"));
		Assert.NotEqual(SlnxConfigurations.ProjectId("src/A/A.csproj"), SlnxConfigurations.ProjectId("src/B/A.csproj"));
	}

	[Fact]
	public void TheDefaultConfigurationsAreLeftOutOfTheFile()
	{
		var (root, project) = Parse("""<Solution><Project Path="A.csproj" /></Solution>""");
		SlnxConfigurations.Update(root, ["Debug", "Release"], AnyCpu, [(project, new ConfigurationMapping(), false)]);
		Assert.Null(root.Element("Configurations"));
	}

	[Fact]
	public void ANewConfigurationIsListedAndKeepsItsMapping()
	{
		var (root, project) = Parse("""<Solution><Project Path="A.csproj" /></Solution>""");
		var mapping = new ConfigurationMapping();
		mapping.CopySolutionConfiguration(new ConfigurationAndPlatform("Release", "Any CPU"), new ConfigurationAndPlatform("Staging", "Any CPU"));
		SlnxConfigurations.Update(root, ["Debug", "Release", "Staging"], AnyCpu, [(project, mapping, false)]);
		Assert.Equal("""<Solution><Configurations><BuildType Name="Debug" /><BuildType Name="Release" /><BuildType Name="Staging" /></Configurations><Project Path="A.csproj"><BuildType Solution="Staging|*" Project="Release" /></Project></Solution>""",
			root.ToString(SaveOptions.DisableFormatting));
	}

	[Fact]
	public void ARemovedConfigurationTakesItsRulesWithIt()
	{
		var (root, project) = Parse("""<Solution><Configurations><BuildType Name="Debug" /><BuildType Name="Staging" /><Platform Name="x64" /></Configurations><Project Path="A.csproj"><BuildType Solution="Staging|*" Project="Release" /><Platform Solution="*|x64" Project="x64" /></Project></Solution>""");
		SlnxConfigurations.Update(root, ["Debug"], ["x64"], [(project, new ConfigurationMapping(), false)]);
		Assert.Equal("""<Solution><Configurations><BuildType Name="Debug" /><Platform Name="x64" /></Configurations><Project Path="A.csproj"><Platform Solution="*|x64" Project="x64" /></Project></Solution>""",
			root.ToString(SaveOptions.DisableFormatting));
	}

	[Fact]
	public void AProjectNewInTheFileGetsTheRulesOfItsMapping()
	{
		var (root, project) = Parse("""<Solution><Project Path="Renamed.csproj" /></Solution>""");
		var mapping = new ConfigurationMapping();
		mapping.SetProjectConfiguration(new ConfigurationAndPlatform("Debug", "Any CPU"), new ConfigurationAndPlatform("Debug", "x64"));
		SlnxConfigurations.Update(root, ["Debug", "Release"], AnyCpu, [(project, mapping, true)]);
		Assert.Equal("""<Solution><Project Path="Renamed.csproj"><Platform Solution="Debug|Any CPU" Project="x64" /></Project></Solution>""", root.ToString(SaveOptions.DisableFormatting));
	}

	[Fact]
	public void ANewConfigurationDoesNotInventAPlatformForAProject()
	{
		var (root, project) = Parse("""<Solution><Configurations><Platform Name="Any CPU" /><Platform Name="x64" /></Configurations><Project Path="A.csproj" /></Solution>""");
		var mapping = new ConfigurationMapping();
		foreach (string platform in new[] { "Any CPU", "x64" })
			mapping.CopySolutionConfiguration(new ConfigurationAndPlatform("Release", platform), new ConfigurationAndPlatform("Staging", platform));
		SlnxConfigurations.Update(root, ["Debug", "Release", "Staging"], ["Any CPU", "x64"], [(project, mapping, false)]);
		Assert.Equal("""<Project Path="A.csproj"><BuildType Solution="Staging|*" Project="Release" /></Project>""", project.ToString(SaveOptions.DisableFormatting));
	}
}
