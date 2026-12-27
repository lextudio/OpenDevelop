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
	[InlineData("<Page Include=\"**/*.xaml\" />", "Page Include=**/*.xaml EmbeddedResource Include=Flow.xaml Page Remove=Flow.xaml")]
	[InlineData("<Page Include=\"Flow.xaml\" /><Page Include=\"Window.xaml\" />", "EmbeddedResource Include=Flow.xaml Page Include=Window.xaml")]
	public void AFileGetsAnotherBuildAction(string items, string expected)
	{
		string directory = Directory.CreateTempSubdirectory("opendevelop-item-type-").FullName;
		try {
			File.WriteAllText(Path.Combine(directory, "Flow.xaml"), "");
			File.WriteAllText(Path.Combine(directory, "Window.xaml"), "");
			var root = Read("<Project><ItemGroup>" + items + "</ItemGroup></Project>");
			root.FullPath = Path.Combine(directory, "App.csproj");
			var project = new Microsoft.Build.Evaluation.Project(root, null, null, new Microsoft.Build.Evaluation.ProjectCollection());

			MSBuildBasedProject.SetItemType(root, project.GetItems("Page").Single(item => item.EvaluatedInclude == "Flow.xaml"), "EmbeddedResource");
			project.ReevaluateIfNecessary();

			Assert.Equal(expected, string.Join(" ", root.Items.Select(item => item.ItemType + (item.Remove.Length > 0 ? " Remove=" + item.Remove : " Include=" + item.Include))));
			Assert.Equal("Window.xaml", Assert.Single(project.GetItems("Page")).EvaluatedInclude);
			Assert.Equal("Flow.xaml", Assert.Single(project.GetItems("EmbeddedResource")).EvaluatedInclude);
		} finally {
			Directory.Delete(directory, recursive: true);
		}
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

	[Theory]
	[InlineData("\n", false)]
	[InlineData("\r\n", false)]
	[InlineData("\r\n", true)]
	public void SavingKeepsBlankLinesAndLineBreaks(string lineBreak, bool mark)
	{
		string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".csproj");
		try {
			string text = "<Project>\n\n  <PropertyGroup>\n    <A>é</A>\n  </PropertyGroup>\n\n  <!-- b -->\n\n</Project>\n";
			File.WriteAllText(file, text.Replace("\n", lineBreak), new System.Text.UTF8Encoding(mark));
			var root = ProjectRootElement.Open(file, new Microsoft.Build.Evaluation.ProjectCollection(), preserveFormatting: true);
			root.AddItemGroup().AddItem("None", "a.txt");

			MSBuildBasedProject.SaveFile(root, file);

			Assert.Equal(mark, File.ReadAllBytes(file)[0] == 0xEF);
			string added = "\n\n  <ItemGroup>\n    <None Include=\"a.txt\" />\n  </ItemGroup>";
			Assert.Equal(text.Replace("\n  </PropertyGroup>", "\n  </PropertyGroup>" + added).Replace("\n", lineBreak), File.ReadAllText(file));
		} finally {
			File.Delete(file);
		}
	}

	static ProjectRootElement Read(string xml) => ProjectRootElement.Create(System.Xml.XmlReader.Create(new StringReader(xml)));
}
