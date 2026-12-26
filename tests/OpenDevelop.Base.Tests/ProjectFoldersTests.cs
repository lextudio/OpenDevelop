using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Services;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Folders without a file in the Projects pad.</summary>
public sealed class ProjectFoldersTests : IDisposable
{
	readonly string project = Directory.CreateTempSubdirectory("od-folders-").FullName;

	public void Dispose() => Directory.Delete(project, true);

	string At(params string[] parts) => Path.Combine([project, .. parts]);

	[Fact]
	public void NamedFolders_AreShownWhileTheyExist()
	{
		Directory.CreateDirectory(At("Sub", "Inner"));
		Assert.Equal(["Sub", Path.Combine("Sub", "Inner")], ProjectFolders.Existing(project, ["Sub\\", "Sub\\Inner\\", "Sub/Inner", "Gone\\", "..\\", ".\\"]));
	}

	[Fact]
	public void ANewFolder_IsNamedWithinTheProject()
	{
		Assert.Equal("Sub\\NewFolder\\", ProjectFolders.IncludeOf(project, At("Sub", "NewFolder")));
		Assert.Null(ProjectFolders.IncludeOf(At("Sub"), At("NewFolder")));
		Assert.Null(ProjectFolders.IncludeOf(project, project));
	}

	[Fact]
	public void OnDisk_HasEveryFileAndFolderButThoseLeftOut()
	{
		foreach (var folder in new[] { "Empty", ".git", "bin" })
			Directory.CreateDirectory(At(folder));
		File.WriteAllText(At("bin", "App.dll"), "");
		File.WriteAllText(At("logo.png"), "");
		File.WriteAllText(At(".git", "HEAD"), "");
		Directory.CreateSymbolicLink(At("Empty", "Loop"), project);

		var found = ProjectFolders.OnDisk(project).ToArray();
		Assert.Equal([("Empty", true), (Path.Combine("Empty", "Loop"), true), ("bin", true), (Path.Combine("bin", "App.dll"), false), ("logo.png", false)],
			found.OrderBy(entry => entry.Path, StringComparer.Ordinal));
		Assert.True(Array.IndexOf(found, ("bin", true)) < Array.IndexOf(found, (Path.Combine("bin", "App.dll"), false)));
	}

	[Fact]
	public void AFolderThatLostItsLastFile_IsNamed()
	{
		Directory.CreateDirectory(At("Sub", "Inner"));
		Directory.CreateDirectory(At("Sub2"));

		Assert.Equal("Sub\\Inner\\", ProjectFolders.IncludeOfEmptied(project, At("Sub", "Inner", "A.cs"), [At("Sub", "B.cs")]));
		Assert.Equal("Sub\\", ProjectFolders.IncludeOfEmptied(project, At("Sub", "A.cs"), [At("Sub2", "B.cs"), At("C.cs")])); // Sub2 is not in Sub

		Assert.Null(ProjectFolders.IncludeOfEmptied(project, At("Sub", "A.cs"), [At("Sub", "Inner", "B.cs")]));
		Assert.Null(ProjectFolders.IncludeOfEmptied(project, At("Sub", "A.cs"), [At("Sub")])); // named already
		Assert.Null(ProjectFolders.IncludeOfEmptied(project, At("Gone", "A.cs"), []));
		Assert.Null(ProjectFolders.IncludeOfEmptied(project, At("A.cs"), []));
		Assert.Null(ProjectFolders.IncludeOfEmptied(At("Sub"), At("Sub2", "A.cs"), [])); // a linked file
	}
}
