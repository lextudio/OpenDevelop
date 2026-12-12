using ICSharpCode.AddInManager2.Model;
using Xunit;

namespace OpenDevelop.Base.Tests;

public class ProductReleaseTests
{
	[Theory]
	[InlineData(null, true)]          // a local or CI build: no release tag made it
	[InlineData("", true)]
	[InlineData("v6.0.0-rc1", true)]  // a pre-release: its testers want the add-ins built for it
	[InlineData("v6.0.0-beta.2", true)]
	[InlineData("v6.0.0", false)]     // a final release hides pre-release add-ins by default
	[InlineData("v5.9.8", false)]
	public void IsPrerelease_ByReleaseTag(string? tag, bool expected)
	{
		Assert.Equal(expected, ProductRelease.IsPrerelease(tag!));
	}

	[Fact]
	public void ATestBuild_HasNoReleaseTag_AndCountsAsAPrerelease()
	{
		// This test assembly references a build that no release tag made (OD_RELEASE_TAG is set only by release.yml).
		Assert.Null(ProductRelease.Tag);
		Assert.True(ProductRelease.IsPrereleaseBuild);
	}
}
