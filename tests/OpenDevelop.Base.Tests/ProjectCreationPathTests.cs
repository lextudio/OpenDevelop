using System;
using System.IO;
using ICSharpCode.SharpDevelop.Gui.OptionPanels;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The folder the New Project window and the Options page offer for new projects.</summary>
public class ProjectCreationPathTests
{
	static readonly string Root = Path.Combine(Path.GetTempPath(), "OpenDevelop.app", "Contents", "Resources");
	static readonly string Binaries = Path.Combine(Root, "bin");

	[Fact]
	public void NothingStored_IsAFolderOutsideTheApplication()
	{
		string path = ProjectAndSolutionOptions.GetProjectCreationPath("", Root, Binaries);

		Assert.True(Path.IsPathRooted(path));
		Assert.Equal("OpenDevelop Projects", Path.GetFileName(path));
		Assert.NotEqual(Environment.CurrentDirectory, Path.GetDirectoryName(path));
	}

	[Fact]
	public void StoredApplicationFolder_IsIgnored()
	{
		string expected = ProjectAndSolutionOptions.GetProjectCreationPath("", Root, Binaries);

		Assert.Equal(expected, ProjectAndSolutionOptions.GetProjectCreationPath(Root, Root, Binaries));
		Assert.Equal(expected, ProjectAndSolutionOptions.GetProjectCreationPath(Root + Path.DirectorySeparatorChar, Root, Binaries));
		Assert.Equal(expected, ProjectAndSolutionOptions.GetProjectCreationPath(Path.Combine(Binaries, "sub"), Root, Binaries));
	}

	[Fact]
	public void StoredUserFolder_IsKept()
	{
		string stored = Path.Combine(Path.GetTempPath(), "work");

		Assert.Equal(stored, ProjectAndSolutionOptions.GetProjectCreationPath(stored, Root, Binaries));
	}
}
