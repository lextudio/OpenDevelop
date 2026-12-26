#nullable enable
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.Build.Construction;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProjectFileEditsTests
{
	[Theory]
	[InlineData("<ItemGroup><Compile Remove=\"Sub\\A.cs\" /></ItemGroup>", "")]
	[InlineData("<ItemGroup><Compile Remove=\"Sub/A.cs\" /><None Include=\"b.txt\" /></ItemGroup>", "None Include=b.txt")]
	[InlineData("<ItemGroup><Compile Remove=\"B.cs;Sub\\A.cs\" /></ItemGroup>", "Compile Remove=B.cs")]
	[InlineData("<ItemGroup><Compile Remove=\"Sub\\*.cs\" /></ItemGroup>", "Compile Remove=Sub\\*.cs")]
	[InlineData("<ItemGroup Condition=\"'$(Configuration)' == 'Debug'\"><Compile Remove=\"Sub\\A.cs\" /></ItemGroup>", "Compile Remove=Sub\\A.cs")]
	public void AFileIncludedAgainIsNotExcludedAnyMore(string items, string expected)
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		var root = Read("<Project>" + items + "</Project>");

		MSBuildBasedProject.TakeBackExclusions(root, directory, [Path.Combine(directory, "Sub", "A.cs")]);

		Assert.Equal(expected, string.Join(" ", root.Items.Select(item => item.ItemType + (item.Remove.Length > 0 ? " Remove=" + item.Remove : " Include=" + item.Include))));
		Assert.DoesNotContain(root.ItemGroups, group => group.Count == 0);
	}

	static ProjectRootElement Read(string xml) => ProjectRootElement.Create(System.Xml.XmlReader.Create(new StringReader(xml)));
}
