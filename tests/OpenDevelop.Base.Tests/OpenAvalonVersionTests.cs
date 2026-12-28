using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A project that uses a newer OpenAvalon than the IDE is not designed.</summary>
public class OpenAvalonVersionTests
{
	[Theory]
	[InlineData("12.0.0-preview.255", "12.0.0-preview.231", "12.0.0-preview.255")]
	[InlineData("12.0.0-preview.1000", "12.0.0-preview.999", "12.0.0-preview.1000")]
	[InlineData("12.0.0", "12.0.0-preview.231", "12.0.0")]
	[InlineData("12.0.1-preview.1", "12.0.0", "12.0.1-preview.1")]
	[InlineData("12.0.0-preview.231", "12.0.0-preview.231", null)]
	[InlineData("12.0.0-preview.231+abc", "12.0.0-preview.231", null)]
	[InlineData("12.0.0-preview.99", "12.0.0-preview.231", null)]
	[InlineData("", "12.0.0-preview.231", null)]
	[InlineData(null, "12.0.0-preview.231", null)]
	[InlineData("12.0.0-preview.255", "", null)]
	public void OnlyANewerVersionIsReported(string? project, string ide, string? expected)
		=> Assert.Equal(expected, OpenAvalonVersion.Newer(project, ide));

	[Fact]
	public void TheIdeKnowsItsOwnVersion()
	{
		Assert.StartsWith("12.", OpenAvalonVersion.OfTheIde);
		Assert.Null(OpenAvalonVersion.NewerThanTheIde(name => name == "OpenAvalonSdkVersion" ? OpenAvalonVersion.OfTheIde : null));
		Assert.Equal("99.0.0", OpenAvalonVersion.NewerThanTheIde(name => name == "OpenAvalonSdkVersion" ? "99.0.0" : null));
		Assert.Null(OpenAvalonVersion.NewerThanTheIde(null));
	}
}
