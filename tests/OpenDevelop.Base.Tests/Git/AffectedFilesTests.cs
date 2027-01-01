using System.IO;

using ICSharpCode.GitAddIn.Repositories;

using Xunit;

namespace OpenDevelop.Base.Tests.Git;

/// <summary>The unsaved files Git Commit asks about.</summary>
public sealed class AffectedFilesTests
{
	static string Full(params string[] parts) => Path.Combine([Path.GetTempPath(), "affected", .. parts]);

	static readonly string solution = Full("All.slnx");
	static readonly string project = Full("App", "App.csproj");
	static readonly string source = Full("App", "Models", "Person.cs");
	static readonly string other = Full("Application", "Other.cs");

	static string[] Asked(string node) => AffectedFiles.Under(AffectedFiles.FolderOf(node, [project, solution]), [source, other, "https://example.org/a.cs"]).ToArray();

	[Fact]
	public void The_node_of_a_project_or_solution_is_about_the_files_in_its_folder()
	{
		Assert.Equal([source, other], Asked(solution));
		Assert.Equal([source], Asked(project));
	}

	[Fact]
	public void The_node_of_a_file_or_folder_is_about_itself()
	{
		Assert.Equal([source], Asked(source));
		Assert.Equal([source], Asked(Full("App", "Models")));
		Assert.Empty(Asked(Full("App", "Program.cs")));
		Assert.Empty(Asked(Full("App", "Loose.csproj"))); // not a project of the solution
	}
}
