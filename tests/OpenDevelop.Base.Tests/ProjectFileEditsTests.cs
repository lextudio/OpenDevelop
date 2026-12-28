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

			MSBuildBasedProject.SetItemType(root, project.GetItems("Page").Single(item => item.EvaluatedInclude == "Flow.xaml"), "EmbeddedResource", () => Evaluated(project));
			project.ReevaluateIfNecessary();

			Assert.Equal(expected, string.Join(" ", root.Items.Select(item => item.ItemType + (item.Remove.Length > 0 ? " Remove=" + item.Remove : " Include=" + item.Include))));
			Assert.Equal("Window.xaml", Assert.Single(project.GetItems("Page")).EvaluatedInclude);
			Assert.Equal("Flow.xaml", Assert.Single(project.GetItems("EmbeddedResource")).EvaluatedInclude);
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}

	/// <summary>The rows of the Properties pad write what Visual Studio writes, and going back leaves the project file as it was.</summary>
	[Fact]
	public void BuildActionAndCopyingGoBackToTheirDefaults()
	{
		var (file, project) = Open("<ItemGroup><None Include=\"**/*.txt\" /></ItemGroup>", "a.txt", "b.txt");
		using var directory = new TemporaryFolder(Path.GetDirectoryName(file)!);
		string before = Saved(project, file);

		SetType(project, "a.txt", "EmbeddedResource");
		Assert.Equal("None Include=**/*.txt EmbeddedResource Include=a.txt None Remove=a.txt", Items(project));
		SetCopying(project, "a.txt", "PreserveNewest");
		SetType(project, "a.txt", "Content");
		Assert.Equal(("Content", "PreserveNewest"), Item(project, "a.txt"));

		SetType(project, "a.txt", "None");
		Assert.Equal("None Include=**/*.txt None Update=a.txt CopyToOutputDirectory=PreserveNewest", Items(project));
		Assert.Equal(("None", "PreserveNewest"), Item(project, "a.txt"));
		SetType(project, "a.txt", "Content");
		Assert.Equal("None Include=**/*.txt Content Include=a.txt CopyToOutputDirectory=PreserveNewest None Remove=a.txt", Items(project));
		SetType(project, "a.txt", "None");

		SetCopying(project, "a.txt", "Never");
		Assert.Equal(("None", ""), Item(project, "a.txt"));
		Assert.Equal(before, Saved(project, file));
	}

	/// <summary>OpenAvalon.Sdk adds pictures as Resource after the project file, where no Remove of the project file reaches them.</summary>
	[Fact]
	public void AnExclusionWithoutEffectIsNotWritten()
	{
		var (file, project) = Open("<ItemGroup><None Include=\"*.png\" /></ItemGroup>\n  <Import Project=\"later.txt\" Condition=\"Exists('later.txt')\" />", "a.png");
		using var directory = new TemporaryFolder(Path.GetDirectoryName(file)!);
		File.WriteAllText(Path.Combine(directory.Path, "later.txt"), "<Project><ItemGroup><Resource Include=\"*.png\" /></ItemGroup></Project>");
		project = new Microsoft.Build.Evaluation.Project(file, null, null, new Microsoft.Build.Evaluation.ProjectCollection());
		string before = Items(project);
		Assert.Equal(["None", "Resource"], project.AllEvaluatedItems.Select(item => item.ItemType));

		MSBuildBasedProject.SetItemType(project.Xml, project.GetItems("None").Single(), "Resource", () => Evaluated(project));
		Assert.Equal(before + " None Remove=a.png", Items(project));
		SetType(project, "a.png", "None");
		Assert.Equal(before, Items(project));
	}

	[Fact]
	public void AFileThatNoWildcardBringsStaysIncluded()
	{
		var (file, project) = Open("<ItemGroup><Compile Remove=\"x/a.txt;b.txt\" /><None Include=\"b.txt\" /></ItemGroup>", "b.txt");
		using var directory = new TemporaryFolder(Path.GetDirectoryName(file)!);
		SetType(project, "b.txt", "Compile");
		Assert.Equal("Compile Remove=x/a.txt Compile Include=b.txt", Items(project));
		Assert.Equal(("Compile", ""), Item(project, "b.txt"));
	}

	/// <summary>A value that the item has from a wildcard is written only if it changes, "do not copy" too.</summary>
	[Fact]
	public void TheValueOfAWildcardIsTheDefault()
	{
		var (file, project) = Open("<ItemGroup><Content Include=\"*.json\" CopyToOutputDirectory=\"PreserveNewest\" /></ItemGroup>", "a.json");
		using var directory = new TemporaryFolder(Path.GetDirectoryName(file)!);
		string before = Saved(project, file);
		SetCopying(project, "a.json", "Never");
		Assert.Equal(("Content", "Never"), Item(project, "a.json"));
		SetCopying(project, "a.json", "Always");
		Assert.Equal(("Content", "Always"), Item(project, "a.json"));
		SetCopying(project, "a.json", "PreserveNewest");
		Assert.Equal(before, Saved(project, file));
	}

	sealed class TemporaryFolder(string path) : System.IDisposable
	{
		public string Path => path;
		public void Dispose() => Directory.Delete(path, recursive: true);
	}

	static (string File, Microsoft.Build.Evaluation.Project Project) Open(string items, params string[] files)
	{
		string directory = Directory.CreateTempSubdirectory("opendevelop-item-type-").FullName;
		foreach (string name in files)
			File.WriteAllText(Path.Combine(directory, name), "");
		string file = Path.Combine(directory, "App.csproj");
		File.WriteAllText(file, "<Project>\n\n  <PropertyGroup>\n    <A>1</A>\n  </PropertyGroup>\n\n  " + items + "\n\n</Project>\n");
		var collection = new Microsoft.Build.Evaluation.ProjectCollection();
		return (file, new Microsoft.Build.Evaluation.Project(ProjectRootElement.Open(file, collection, preserveFormatting: true), null, null, collection));
	}

	static string Saved(Microsoft.Build.Evaluation.Project project, string file)
	{
		MSBuildBasedProject.SaveFile(project.Xml, file);
		return File.ReadAllText(file);
	}

	static Microsoft.Build.Evaluation.Project Evaluated(Microsoft.Build.Evaluation.Project project)
	{
		project.ReevaluateIfNecessary();
		return project;
	}

	static Microsoft.Build.Evaluation.ProjectItem Find(Microsoft.Build.Evaluation.Project project, string name)
		=> Evaluated(project).AllEvaluatedItems.Single(item => item.EvaluatedInclude == name);

	static (string Type, string Copying) Item(Microsoft.Build.Evaluation.Project project, string name)
		=> (Find(project, name).ItemType, Find(project, name).GetMetadataValue("CopyToOutputDirectory"));

	static void SetType(Microsoft.Build.Evaluation.Project project, string name, string itemType)
		=> MSBuildBasedProject.SetItemType(project.Xml, Find(project, name), itemType, () => Evaluated(project));

	static void SetCopying(Microsoft.Build.Evaluation.Project project, string name, string value)
		=> MSBuildBasedProject.SetItemMetadata(project.Xml, Find(project, name), "CopyToOutputDirectory", value, "Never");

	static string Items(Microsoft.Build.Evaluation.Project project)
		=> string.Join(" ", project.Xml.Items.Select(item => item.ItemType + (item.Remove.Length > 0 ? " Remove=" + item.Remove : item.Update.Length > 0 ? " Update=" + item.Update : " Include=" + item.Include)
			+ string.Concat(item.Metadata.Select(m => " " + m.Name + "=" + m.Value))));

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
