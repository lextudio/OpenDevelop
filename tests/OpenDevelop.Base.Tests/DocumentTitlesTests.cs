using System.IO;
using ICSharpCode.SharpDevelop.Gui;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Two tabs of one name have to be told apart.</summary>
public class DocumentTitlesTests
{
	static string Native(string path) => path.Replace('/', Path.DirectorySeparatorChar);

	[Theory]
	[InlineData("/work/a/hello.cs", "hello.cs")]
	[InlineData("/work/a/hello.cs /work/a/other.cs", "hello.cs other.cs")]
	[InlineData("/work/a/hello.cs /work/b/hello.cs /work/b/other.cs", "hello.cs[a] hello.cs[b] other.cs")]
	// The last folder is the same, too.
	[InlineData("/work/a/src/hello.cs /work/b/src/hello.cs /work/c/hello.cs", "hello.cs[a/src] hello.cs[b/src] hello.cs[c]")]
	// One folder is the end of the other: the whole path.
	[InlineData("/a/hello.cs /work/a/hello.cs", "hello.cs[/a] hello.cs[/work/a]")]
	// One file in two documents is no reason, and a document without a folder has none to show.
	[InlineData("/work/a/hello.cs /work/a/hello.cs", "hello.cs hello.cs")]
	[InlineData("/work/a/hello.cs hello.cs", "hello.cs[a] hello.cs")]
	public void FilesOfOneName_ShowTheirFolder(string files, string titles)
	{
		var documents = files.Split(' ').Select(file => (Path.GetFileName(file), (string?)Native(file))).ToList();
		Assert.Equal(titles.Split(' ').Select(title => Native(title).Replace("[", " [")), DocumentTitles.Of(documents));
	}

	[Fact]
	public void ADocumentWithoutAFile_KeepsItsName()
		=> Assert.Equal(["Start Page", "Start Page"], DocumentTitles.Of([("Start Page", null), ("Start Page", null)]));

	/// <summary>A narrow tab cuts the name and not the folder.</summary>
	[Fact]
	public void TheFolderStaysBesideACutName()
		=> Assert.Equal(("hello.cs*", " [src]"), DecompiledDocument.SplitTitle("hello.cs* [src]"));
}
