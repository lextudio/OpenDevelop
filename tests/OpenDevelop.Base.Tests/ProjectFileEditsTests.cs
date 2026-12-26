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

	[Theory]
	[InlineData("\n", "utf-8")]
	[InlineData("\r\n", "utf-8")]
	[InlineData("\n", "utf-16")]
	[InlineData("", "utf-8")]
	public void ASavedProjectFileEndsAsBefore(string end, string encoding)
	{
		string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".csproj");
		try {
			File.WriteAllText(file, $"<?xml version=\"1.0\" encoding=\"{encoding}\"?>\n<Project>\n</Project>" + end, System.Text.Encoding.GetEncoding(encoding));
			var root = ProjectRootElement.Open(file, new Microsoft.Build.Evaluation.ProjectCollection(), preserveFormatting: true);
			root.AddItemGroup().AddItem("None", "a.txt");

			MSBuildBasedProject.SaveFile(root, file);

			string text = File.ReadAllText(file);
			Assert.Equal(end.Length > 0, text.EndsWith('\n'));
			Assert.EndsWith("</Project>", text.TrimEnd());
			Assert.Single(ProjectRootElement.Open(file, new Microsoft.Build.Evaluation.ProjectCollection()).Items);
		} finally {
			File.Delete(file);
		}
	}

	static ProjectRootElement Read(string xml) => ProjectRootElement.Create(System.Xml.XmlReader.Create(new StringReader(xml)));
}
