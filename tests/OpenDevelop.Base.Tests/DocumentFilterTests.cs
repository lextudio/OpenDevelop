using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>DocumentFilter (VisualStudio.Extensibility's) and how the text editor extension doozer applies it.</summary>
public sealed class DocumentFilterTests
{
	[Theory]
	[InlineData("**/*.xaml", "/src/App/MainWindow.xaml", true)]
	[InlineData("**/*.xaml", "C:/src/App/MainWindow.XAML", true)]
	[InlineData("**/*.xaml", "/src/App/MainWindow.xaml.cs", false)]
	[InlineData("*.md", "/repo/docs/readme.md", true)]
	[InlineData("docs/*.md", "/repo/docs/readme.md", true)]
	[InlineData("docs/*.md", "/repo/docs/sub/readme.md", false)]
	[InlineData("docs/**/*.md", "/repo/docs/sub/readme.md", true)]
	[InlineData("docs/*.md", "/repo/mydocs/readme.md", false)] // a whole folder name
	[InlineData("**/*.Designer.?s", "/p/Form1.Designer.cs", true)]
	[InlineData("/repo/*.txt", "/repo/a.txt", true)]
	[InlineData("/repo/*.txt", "/other/repo/a.txt", false)]
	public void AGlobPattern_MatchesTheEndOfTheFullPath(string glob, string path, bool expected)
	{
		var filter = DocumentFilter.FromGlobPattern(glob);
		Assert.Empty(filter.Extensions);
		Assert.Equal(expected, TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), filter.FileNamePattern!, path));
	}

	[Fact]
	public void ADocumentType_GivesItsExtensions_AndTheDoozerAttachesByExtensionOrPattern()
	{
		var filter = DocumentFilter.FromDocumentType(new FileType("test.md", "Markdown", ".md", ".markdown"));
		Assert.Equal(new[] { ".md", ".markdown" }, filter.Extensions);
		Assert.Null(filter.FileNamePattern);

		string pattern = DocumentFilter.FromGlobPattern("**/*.txt").FileNamePattern!;
		Assert.True(TextEditorExtensionDoozer.CanAttach(new[] { ".md" }, pattern, @"C:\docs\a.MD"));
		Assert.True(TextEditorExtensionDoozer.CanAttach(new[] { ".md" }, pattern, @"C:\docs\a.txt")); // a Windows path matches with '/'
		Assert.False(TextEditorExtensionDoozer.CanAttach(new[] { ".md" }, pattern, @"C:\docs\a.cs"));
		// Neither: every file; only a pattern: not every file.
		Assert.True(TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), "", "/a.cs"));
		Assert.False(TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), pattern, "/a.cs"));
		Assert.False(TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), pattern, ""));
		Assert.Throws<ArgumentException>(() => DocumentFilter.FromGlobPattern(" "));
	}

	// VS's FromGlobPattern(pattern, relativePath): relative patterns match the end of the path, others the whole path.
	[Theory]
	[InlineData("docs/*.md", true, "/repo/docs/readme.md", true)]
	[InlineData("docs/*.md", false, "/repo/docs/readme.md", false)]
	[InlineData("/repo/**/*.md", false, "/repo/docs/sub/readme.md", true)]
	[InlineData("/repo/*.md", false, "/other/repo/a.md", false)]
	public void AGlobPattern_IsRelativeOrMatchesTheWholePath(string glob, bool relativePath, string path, bool expected)
	{
		var filter = DocumentFilter.FromGlobPattern(glob, relativePath);
		Assert.Equal(relativePath, filter.RelativePath);
		Assert.Equal(expected, TextEditorExtensionDoozer.CanAttach(Array.Empty<string>(), filter.FileNamePattern!, path));
	}

	[Fact]
	public void RelativePath_FollowsTheOneArgumentGlobAndIsFalseForAFileType()
	{
		Assert.True(DocumentFilter.FromGlobPattern("**/*.md").RelativePath);
		Assert.False(DocumentFilter.FromGlobPattern("/repo/*.md").RelativePath);
		Assert.False(DocumentFilter.FromDocumentType(new FileType("test.md", "Markdown", ".md")).RelativePath);
	}
}
