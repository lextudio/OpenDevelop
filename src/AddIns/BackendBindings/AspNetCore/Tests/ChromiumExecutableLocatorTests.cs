using System;
using System.IO;
using ICSharpCode.AspNetCore;
using Xunit;

namespace AspNetCore.Tests;

public sealed class ChromiumExecutableLocatorTests
{
	[Fact]
	public void SelectsFirstExistingCandidateAndSkipsBlankOnes()
	{
		var root = Path.Combine(Path.GetTempPath(), "OpenDevelop-browser-locator-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		var first = Path.Combine(root, "first");
		var second = Path.Combine(root, "second");
		File.WriteAllText(first, string.Empty);
		File.WriteAllText(second, string.Empty);
		try {
			Assert.Equal(Path.GetFullPath(first), ChromiumExecutableLocator.Find(new[] { null, " ", Path.Combine(root, "missing"), first, second }));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void ReturnsNullWhenNoCandidateExists()
	{
		Assert.Null(ChromiumExecutableLocator.Find(new[] { Path.Combine(Path.GetTempPath(), "OpenDevelop-no-such-browser-" + Guid.NewGuid().ToString("N")) }));
		Assert.Null(ChromiumExecutableLocator.Find(Array.Empty<string>()));
		Assert.Throws<ArgumentNullException>(() => ChromiumExecutableLocator.Find(null));
	}

	[Fact]
	public void InstalledBrowserIsNullOrAnExistingAbsolutePath()
	{
		var found = ChromiumExecutableLocator.FindInstalled();
		Assert.True(found is null || (Path.IsPathRooted(found) && File.Exists(found)));
	}
}
