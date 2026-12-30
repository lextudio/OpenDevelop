using System.IO;

using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace ICSharpCode.SharpDevelop.Tests;

public class ProjectFolderSnapshotTests
{
	static readonly string Root = Path.Combine(Path.GetTempPath(), "FolderSnapshots");
	static readonly string SharedProject = Path.Combine(Root, "Shared", "Shared.projitems");

	static ProjectFileSnapshot File(string relativePath, bool shared) =>
		new(Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar)), "Compile") { SharedProjectPath = shared ? SharedProject : null };

	static string Folder(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

	[Fact]
	public void AFolderIsSharedOnlyWhenAllFilesBelowItAre()
	{
		var folders = Extensibility.SDExtensibilityHost.SharedProjectsOfFolders([
			File("Shared/A.cs", true), File("Shared/Deep/B.cs", true),
			File("Mixed/C.cs", true), File("Mixed/Own/D.cs", false), File("Mixed/E.cs", true),
			File("Own/F.cs", false)
		]);

		Assert.Equal(SharedProject, folders[Folder("Shared")]);
		Assert.Equal(SharedProject, folders[Folder("Shared/Deep")]);
		Assert.Null(folders[Folder("Mixed")]);
		Assert.Null(folders[Folder("Mixed/Own")]);
		Assert.Null(folders[Folder("Own")]);
		Assert.Null(folders[Root]);
	}
}
