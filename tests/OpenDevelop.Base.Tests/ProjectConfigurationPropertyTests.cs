using System.IO;
using System.Linq;
using System.Xml;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.Build.Construction;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProjectConfigurationPropertyTests
{
	static ProjectRootElement Parse(string xml) => ProjectRootElement.Create(XmlReader.Create(new StringReader(xml)));

	const string Release = " '$(Configuration)' == 'Release' ";
	const string ReleaseAnyCpu = "'$(Configuration)|$(Platform)'=='Release|AnyCPU'";

	static string Groups(ProjectRootElement root) => string.Join(" / ", root.PropertyGroups.Select(g => {
		var of = ConfigurationAndPlatform.FromCondition(g.Condition);
		return $"{of.Configuration}|{of.Platform}:" + string.Join(",", g.Properties.Select(p => p.Name + "=" + p.Value));
	}));

	[Fact]
	public void AValueForOneConfigurationLeavesTheOthers()
	{
		var root = Parse("<Project><PropertyGroup><A>base</A></PropertyGroup></Project>");
		MSBuildBasedProject.SetPropertyIn(root, new ConfigurationAndPlatform("Release", null), "A", "r");
		MSBuildBasedProject.SetPropertyIn(root, new ConfigurationAndPlatform("Debug", "AnyCPU"), "A", "d");
		Assert.Equal("|:A=base / Release|:A=r / Debug|AnyCPU:A=d", Groups(root));
		MSBuildBasedProject.SetPropertyIn(root, new ConfigurationAndPlatform("Release", null), "A", null!);
		Assert.Equal("|:A=base / Debug|AnyCPU:A=d", Groups(root));
	}

	[Fact]
	public void AValueReplacesTheNarrowerOnesAndGoesAfterTheWiderOnes()
	{
		var root = Parse($"<Project><PropertyGroup Condition=\"{Release}\"><A>old</A><B>b</B></PropertyGroup><PropertyGroup><A>base</A></PropertyGroup><PropertyGroup Condition=\"{ReleaseAnyCpu}\"><A>narrow</A></PropertyGroup></Project>");
		MSBuildBasedProject.SetPropertyIn(root, new ConfigurationAndPlatform("Release", null), "A", "new");
		Assert.Equal("Release|:B=b / |:A=base / Release|:A=new", Groups(root));
	}

	[Theory]
	[InlineData("<Configurations>Debug;Release;Staging</Configurations>", "Debug,Release,Staging")]
	[InlineData("<Configurations>$(Configurations);Staging</Configurations>", "Debug,Release,Staging")]
	[InlineData("<Configurations>$(Others)</Configurations>", null)]
	[InlineData("", null)]
	public void DeclaredConfigurationsAreReadWhenTheyAreText(string property, string? names)
	{
		var read = MSBuildBasedProject.DeclaredNames(Parse($"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{property}</PropertyGroup></Project>"), "Configurations");
		Assert.Equal(names, read == null ? null : string.Join(",", read));
	}
}
