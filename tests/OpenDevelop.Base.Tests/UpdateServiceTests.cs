using ICSharpCode.SharpDevelop.Updates;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Release candidates are regular releases, so the update check has to order them, and the final release after them.</summary>
public class UpdateServiceTests
{
	[Theory]
	[InlineData("5.9.8", "v6.0.0-rc8")]
	[InlineData("5.9.8", "v6.0.0")]
	[InlineData("v6.0.0-beta2", "v6.0.0-rc1")]
	[InlineData("v6.0.0-rc8", "v6.0.0-rc9")]
	[InlineData("v6.0.0-rc9", "v6.0.0-rc10")]
	[InlineData("v6.0.0-rc9", "v6.0.0-rc9.1")]
	[InlineData("v6.0.0-rc9.1", "v6.0.0-rc10")]
	[InlineData("v6.0.0-rc10", "v6.0.0")]
	[InlineData("v6.0.0", "v6.0.1-rc1")]
	[InlineData("v6.0.0", "v6.0.1")]
	[InlineData("v6.0.9", "v6.0.10")]
	[InlineData("5.2", "v5.2.1")]
	[InlineData("1.2.3.4", "1.2.3.5")]
	public void ANewerReleaseComparesHigher(string older, string newer)
	{
		Assert.True(UpdateService.ParseVersion(newer) > UpdateService.ParseVersion(older));
		Assert.False(UpdateService.ParseVersion(older) > UpdateService.ParseVersion(newer));
	}

	[Theory]
	[InlineData("v6.0.0", "6.0.0.0")]
	[InlineData("V5.2", "5.2.0")]
	[InlineData("v6.0.0-rc8", "6.0.0-RC08")]
	public void TheSameReleaseIsNoUpdate(string one, string other)
	{
		Assert.Equal(UpdateService.ParseVersion(one), UpdateService.ParseVersion(other));
	}

	[Fact]
	public void ABuildWithoutATagCountsAsTheFinalRelease()
	{
		// The tests run on a build that no release tag made.
		string numeric = AppUpdateService.CurrentVersion.ToString(3);
		Assert.Equal(numeric, AppUpdateService.CurrentRelease);
		Assert.False(UpdateService.IsNewer(null));
		Assert.False(UpdateService.IsNewer(Release("v" + numeric + "-rc99")));
		Assert.False(UpdateService.IsNewer(Release("v" + numeric)));
		Assert.True(UpdateService.IsNewer(Release("v" + (AppUpdateService.CurrentVersion.Major + 1) + ".0.0-rc1")));
	}

	static AvailableUpdate Release(string tag) => new(tag, UpdateService.ParseVersion(tag), "");

	[Theory]
	[InlineData("6.0.0 final")]
	[InlineData("latest")]
	public void ATagThatIsNoVersionIsAnError(string tag)
	{
		Assert.ThrowsAny<ArgumentException>(() => UpdateService.ParseVersion(tag));
	}
}
