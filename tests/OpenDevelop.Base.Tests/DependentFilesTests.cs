using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Services;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A form's designer code and resources, and a window's code, go along with it.</summary>
public class DependentFilesTests
{
	[Theory]
	[InlineData("cs")]
	[InlineData("vb")]
	public void FormsAndWindowsTakeTheirFilesAlong(string language)
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		string At(string name) => Path.Combine(directory, name);
		(string, string?)[] files = [
			(At("Form1." + language), null), (At("Form1.Designer." + language), "Form1." + language), (At("Form1.resx"), "Form1." + language),
			(At("Form10." + language), null), (At("Form10.resx"), "Form10." + language),
			(At("Window1.xaml"), null), (At("Window1.xaml." + language), "Window1.xaml"),
			(Path.Combine(directory, "Other", "Form1.resx"), "Form1." + language),
		];

		Assert.Equal([At("Form1.Designer." + language), At("Form1.resx")], DependentFiles.Of(At("Form1." + language), files));
		Assert.Equal([At("Window1.xaml." + language)], DependentFiles.Of(At("Window1.xaml"), files));
		Assert.Empty(DependentFiles.Of(At("Form1.resx"), files));
		Assert.Equal("Main.Designer." + language, DependentFiles.Rename("Form1.Designer." + language, "Form1." + language, "Main." + language));
		Assert.Equal("Main.xaml." + language, DependentFiles.Rename("Window1.xaml." + language, "Window1.xaml", "Main.xaml"));
	}

	[Theory]
	[InlineData("Form1.cs", "Form1.Designer.cs Form1.de.resx Form1.resx")]
	[InlineData("Form1.resx", "")] // belongs to the form itself
	[InlineData("Main.xaml", "Main.xaml.cs")]
	[InlineData("Strings.resx", "Strings.Designer.cs")]
	[InlineData("Other.cs", "")]
	[InlineData("App.razor", "App.razor.cs App.razor.css")]
	[InlineData("Index.cshtml", "Index.cshtml.cs")]
	public void AFileOutsideTheProjectHasItsFilesByName(string file, string expected)
	{
		string[] names = ["Form1.cs", "Form1.Designer.cs", "Form1.de.resx", "Form1.Notes.resx", "App.css", "App.razor", "App.razor.cs", "App.razor.css", "Index.cshtml", "Index.cshtml.cs", "Form1.resx", "Form10.resx", "Main.xaml", "Main.xaml.cs", "Other.cs", "Strings.Designer.cs", "Strings.resx"];
		string directory = Path.Combine(Path.GetTempPath(), "App");

		var found = DependentFiles.ByName(Path.Combine(directory, file), names.Select(name => Path.Combine(directory, name)));

		Assert.Equal(expected, string.Join(" ", found.Select(Path.GetFileName)));
	}

	[Theory]
	[InlineData("Pages\\Index.cshtml.cs", "Pages\\Index.cshtml")]
	[InlineData("App.razor.css", "App.razor")]
	[InlineData("Main.xaml.vb", "Main.xaml")]
	[InlineData("Form1.Designer.cs", "Form1.cs")]
	[InlineData("Site.css", null)]
	[InlineData("App.razor", null)]
	public void TheNameTellsWhichFileOneBelongsTo(string path, string? expected) => Assert.Equal(expected, DependentFiles.GetParentByConvention(path));

	[Theory]
	[InlineData("App.xaml", "<!-- x --><Application xmlns='x' />", null, "ApplicationDefinition Generator=MSBuild:Compile SubType=Designer")]
	[InlineData("Main.xaml", "<Window xmlns='x' />", null, "Page Generator=MSBuild:Compile SubType=Designer")]
	[InlineData("Main.xaml.cs", "class Main : Window { Main() { InitializeComponent(); } }", null, "")]
	[InlineData("Form1.cs", "partial class Form1 : BaseForm { }", "partial class Form1 { private void InitializeComponent() { } }", " SubType=Form")]
	[InlineData("Form1.vb", "Public Class Form1\r\nEnd Class", "Partial Class Form1\r\n\tInherits System.Windows.Forms.Form\r\n\tPrivate Sub InitializeComponent()", " SubType=Form")]
	[InlineData("Box.vb", "Class Box\r\nEnd Class", "Partial Class Box\r\n\tInherits System.Windows.Forms.UserControl\r\n\tPrivate Sub InitializeComponent()", " SubType=UserControl")]
	[InlineData("Jobs.cs", "class Jobs : System.ComponentModel.Component { void InitializeComponent() { } }", null, " SubType=Component")]
	[InlineData("Form1.Designer.cs", "partial class Form1 { void InitializeComponent() { } }", null, "")]
	[InlineData("Other.cs", "class Other : Form { }", null, "")]
	public void TheContentTellsWhatAProjectSaysOfAFile(string file, string text, string? designerText, string expected)
	{
		var (itemType, metadata) = DependentFiles.Describe(file, text, designerText);

		Assert.Equal(expected, string.Join(" ", metadata.Select(entry => entry.Name + "=" + entry.Value).Prepend(itemType)).TrimEnd());
	}

	[Fact]
	public void TheProjectFileFollowsARenamedForm()
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		string At(string name) => Path.Combine(directory, "Views", name);
		var root = ProjectRootElement.Create(new ProjectCollection());
		var form = root.CreateItemElement("Compile");
		form.Update = @"Views\Form1.cs";
		root.AddItemGroup().AppendChild(form);
		root.AddItem("Compile", @"Views\Main.Designer.cs", [new("DependentUpon", "Form1.cs")]);
		root.AddItem("Compile", @"Form1.Designer.cs", [new("DependentUpon", "Form1.cs")]);

		MSBuildBasedProject.FollowRenamedFiles(root, directory, [(At("Form1.cs"), At("Main.cs")), (At("Form1.Designer.cs"), At("Main.Designer.cs"))]);

		Assert.Equal(@"Views\Main.cs", form.Update);
		string DependentUponOf(string include) => root.Items.Single(item => item.Include == include).Metadata.Single().Value;
		Assert.Equal("Main.cs", DependentUponOf(@"Views\Main.Designer.cs"));
		Assert.Equal("Form1.cs", DependentUponOf("Form1.Designer.cs")); // of the form in the other folder
	}

	[Fact]
	public void AMovedFormKeepsItsFilesAndAFileAloneDoesNot()
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		string At(string name) => Path.Combine(directory, name);
		var root = ProjectRootElement.Create(new ProjectCollection());
		// The items are at their new paths already.
		var designer = root.AddItem("Compile", @"Sub\Form11.Designer.cs", [new("DependentUpon", "Form1.cs")]);
		var alone = root.AddItem("Compile", @"Sub\Window1.xaml.cs", [new("DependentUpon", "Window1.xaml")]);
		var left = root.AddItem("EmbeddedResource", "Gone.resx", [new("DependentUpon", "Gone.cs")]);

		MSBuildBasedProject.FollowRenamedFiles(root, directory, [
			(At("Form1.cs"), At("Sub/Form11.cs")), (At("Form1.Designer.cs"), At("Sub/Form11.Designer.cs")),
			(At("Window1.xaml.cs"), At("Sub/Window1.xaml.cs")), (At("Gone.cs"), null!)]);

		Assert.Equal("Form11.cs", designer.Metadata.Single().Value);
		Assert.Empty(alone.Metadata);
		Assert.Empty(left.Metadata);
	}

	[Theory]
	[InlineData("New.fs", "New.fs Lib/A.fs Lib/B.fs Program.fs")]
	[InlineData("Lib/New.fs", "Lib/New.fs Lib/A.fs Lib/B.fs Program.fs")]
	[InlineData("Last/New.fs", "Last/New.fs Lib/A.fs Lib/B.fs Program.fs")]
	public void AnAddedFSharpFileGoesAboveTheFilesOfItsFolder(string added, string expected)
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		var root = ProjectRootElement.Create(new ProjectCollection());
		var group = root.AddItemGroup();
		foreach (string file in new[] { "Lib/A.fs", "Lib/B.fs", "Program.fs", added })
			group.AppendChild(root.CreateItemElement("Compile", file));

		MSBuildBasedProject.PlaceAddedFiles(root, directory, [Path.Combine(directory, added)]);

		Assert.Equal(expected, string.Join(" ", root.Items.Select(item => item.Include)));
	}

	[Fact]
	public void AnAddedFSharpFileLeavesTheFilesOfOtherFoldersAbove()
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		var root = ProjectRootElement.Create(new ProjectCollection());
		var group = root.AddItemGroup();
		foreach (string file in new[] { "Lib/A.fs", "Zoo/B.fs", "Zoo/M.fs", "Zoo/N.fs", "Zoo/P.fs", "Program.fs" })
			group.AppendChild(root.CreateItemElement("Compile", file));

		MSBuildBasedProject.PlaceAddedFiles(root, directory, [Path.Combine(directory, "Zoo", "N.fs"), Path.Combine(directory, "Zoo", "M.fs")]);

		Assert.Equal("Lib/A.fs Zoo/N.fs Zoo/M.fs Zoo/B.fs Zoo/P.fs Program.fs", string.Join(" ", root.Items.Select(item => item.Include)));
	}

	[Theory]
	[InlineData("New.fs", false, "Lib/A.fs Lib/B.fs New.fs Mid.fs Program.fs")] // past a folder
	[InlineData("New.fs", true, "New.fs Lib/A.fs Lib/B.fs Mid.fs Program.fs")]
	[InlineData("Mid.fs", true, "New.fs Mid.fs Lib/A.fs Lib/B.fs Program.fs")]
	[InlineData("Mid.fs", false, "New.fs Lib/A.fs Lib/B.fs Program.fs Mid.fs")]
	[InlineData("Lib/B.fs", true, "New.fs Lib/B.fs Lib/A.fs Mid.fs Program.fs")]
	[InlineData("Lib/B.fs", false, "New.fs Lib/A.fs Lib/B.fs Mid.fs Program.fs")] // stays in its folder
	public void AnFSharpFileMovesPastItsNeighbour(string file, bool up, string expected)
	{
		string directory = Path.Combine(Path.GetTempPath(), "App");
		var root = ProjectRootElement.Create(new ProjectCollection());
		var group = root.AddItemGroup();
		foreach (string include in new[] { "New.fs", "Lib/A.fs", "Lib/B.fs", "Mid.fs", "Program.fs" })
			group.AppendChild(root.CreateItemElement("Compile", include));

		MSBuildBasedProject.MoveFileInOrder(root, directory, Path.Combine(directory, file), up);

		Assert.Equal(expected, string.Join(" ", root.Items.Select(item => item.Include)));
	}
}
