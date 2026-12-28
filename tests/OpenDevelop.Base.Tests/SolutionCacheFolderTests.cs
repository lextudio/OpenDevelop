using System.IO;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class SolutionCacheFolderTests
{
	[Fact]
	public void GitIgnoresTheFolder_AndTheUsersOwnFileStays()
	{
		string root = Directory.CreateTempSubdirectory("od-cache").FullName;
		try {
			string file = Path.Combine(root, ".od", "roslyn-reference-cache", "a.json");
			string ignore = Path.Combine(root, ".od", ".gitignore");
			SolutionCacheFolder.CreateFor(file);
			Assert.True(Directory.Exists(Path.GetDirectoryName(file)));
			Assert.Equal("*\n", File.ReadAllText(ignore));

			File.WriteAllText(ignore, "mine");
			SolutionCacheFolder.CreateFor(file);
			Assert.Equal("mine", File.ReadAllText(ignore));
			Assert.False(File.Exists(Path.Combine(root, ".gitignore")));
		} finally {
			Directory.Delete(root, true);
		}
	}
}
