using System.Collections.Generic;

using ICSharpCode.SharpDevelop.Templates;

using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class WinUITemplatePackTests
{
	static TemplateSummary Template(string identity, string shortName, string name, params string[] classifications) =>
		new(identity, shortName, name, null, new Dictionary<string, string>(), null, classifications);

	[Fact]
	public void NoTemplates_MeansNotInstalled() => Assert.False(WinUITemplatePack.IsInstalled(new TemplateSummary[0]));

	[Fact]
	public void SdkTemplates_AreNotWinUI() =>
		Assert.False(WinUITemplatePack.IsInstalled(new[] {
			Template("Microsoft.Common.Console", "console", "Console App", "Common", "Console"),
			Template("Microsoft.Wpf.App", "wpf", "WPF Application", "Common", "WPF", "Desktop"),
		}));

	[Theory]
	[InlineData("Microsoft.WinUI.App.CSharp", "winui", "App")]
	[InlineData("x.Id", "winui-app", "App")]
	[InlineData("x.Id", "app", "Blank App, WinUI 3")]
	public void ByIdentityShortNameOrName_IsWinUI(string identity, string shortName, string name) =>
		Assert.True(WinUITemplatePack.IsInstalled(new[] { Template(identity, shortName, name) }));

	[Fact]
	public void ByCategorySegment_IsWinUI() =>
		Assert.True(WinUITemplatePack.IsWinUI(Template("x.Id", "app", "Blank App", "Windows/WinUI")));

	[Fact]
	public void PackageIsPinnedToAPrereleaseVersion()
	{
		// Every published version is a prerelease, which the engine skips unless the version is named.
		Assert.Contains("-", WinUITemplatePack.PackageVersion);
		Assert.Equal("Microsoft.WindowsAppSDK.WinUI.CSharp.Templates", WinUITemplatePack.PackageId);
	}
}
