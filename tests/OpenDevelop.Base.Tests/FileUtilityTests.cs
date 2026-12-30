using ICSharpCode.Core;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class FileUtilityTests
{
	// Every FileName is normalized, so a URL that loses a slash is no longer recognized as one.
	[Theory]
	[InlineData("ilspy://Users/me/App.dll/module.cs")]
	[InlineData("ilspy://C:/lib/App.dll/N.Type.cs")]
	[InlineData("ilspy://selection.cs")]
	[InlineData("https://example.com/")]
	[InlineData("https://example.com/a/b.html")]
	public void NormalizePath_KeepsUrls(string url)
	{
		Assert.Equal(url, FileUtility.NormalizePath(url));
		Assert.True(FileUtility.IsUrl(FileName.Create(url)));
	}

	[Theory]
	[InlineData("https://example.com/a/../b/./c", "https://example.com/b/c")]
	[InlineData(@"ilspy://C:\lib\App.dll/N.Type.cs", "ilspy://C:/lib/App.dll/N.Type.cs")]
	public void NormalizePath_ResolvesSegmentsOfUrls(string url, string expected)
		=> Assert.Equal(expected, FileUtility.NormalizePath(url));

	[Fact]
	public void NormalizePath_KeepsOneSeparatorInPaths()
	{
		string root = OperatingSystem.IsWindows() ? @"C:\" : "/";
		char s = Path.DirectorySeparatorChar;
		Assert.Equal(root + "a" + s + "b" + s + "c.cs", FileUtility.NormalizePath(root + "a//b/./x/../c.cs"));
		Assert.False(FileUtility.IsUrl(FileName.Create(root + "a/b.cs")));
	}

	/// <summary>The nodes of the target frameworks below Dependencies in the Projects pad have no path.</summary>
	[Theory]
	[InlineData("/a", "")]
	[InlineData("", "/a")]
	[InlineData("/a", null)]
	public void NothingIsInOrBelowAnEmptyPath(string baseDirectory, string testDirectory)
		=> Assert.False(FileUtility.IsBaseDirectory(baseDirectory, testDirectory));

	/// <summary>The External Tools page of the options parses this for its default tools, on every system.</summary>
	[Fact]
	public void AToolThatNoSdkHasIsNotFound()
	{
		Assert.Null(FileUtility.GetSdkPath("no-such-tool.exe"));
		Assert.Equal("${SdkToolPath:no-such-tool.exe}", StringParser.Parse("${SdkToolPath:no-such-tool.exe}"));
	}
}
