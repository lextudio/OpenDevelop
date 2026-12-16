using Debugger.AddIn.PackagedApp;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// A packaged WinUI project started as a plain process dies with errors that do not name the cause
/// (REGDB_E_CLASSNOTREG, then 0x80073D57). Rebound.Shell is the reference case. The advisor must say
/// so, with both ways out, and must stay silent for every project it cannot be sure about.
/// </summary>
public sealed class PackagedAppLaunchAdvisorTests
{
	[Fact]
	public void PackagedProjectWithDeveloperModeOff_ExplainsBothWaysOut()
	{
		string? message = PackagedAppLaunchAdvisor.GetBlockingMessage("Rebound.Shell", hasPackageManifest: true,
			windowsPackageType: null, usesWinUiOrMsixTooling: true, developerModeEnabled: false);

		Assert.NotNull(message);
		Assert.Contains("'Rebound.Shell' is a packaged (MSIX) app", message);
		Assert.Contains("Developer Mode", message);
		Assert.Contains("WindowsPackageType", message);
		Assert.Contains("0x80073D57", message);
	}

	[Fact]
	public void DeveloperModeOn_DoesNotBlock()
	{
		Assert.Null(PackagedAppLaunchAdvisor.GetBlockingMessage("App", true, null, true, developerModeEnabled: true));
	}

	[Theory]
	[InlineData("None")]
	[InlineData("none")]
	[InlineData(" None ")]
	public void ExplicitlyUnpackagedProject_IsNeverBlocked(string packageType)
	{
		Assert.Null(PackagedAppLaunchAdvisor.GetBlockingMessage("App", true, packageType, true, developerModeEnabled: false));
	}

	[Fact]
	public void ProjectWithoutManifest_IsNeverBlocked()
	{
		Assert.Null(PackagedAppLaunchAdvisor.GetBlockingMessage("App", hasPackageManifest: false, null, true, developerModeEnabled: false));
	}

	[Fact]
	public void NonWinUiProjectWithAManifest_IsNeverBlocked()
	{
		Assert.Null(PackagedAppLaunchAdvisor.GetBlockingMessage("App", true, null, usesWinUiOrMsixTooling: false, developerModeEnabled: false));
	}

	[Theory]
	[InlineData("MSIX")]
	[InlineData("")]
	[InlineData(null)]
	public void AnythingButNone_IsPackaged(string? packageType)
	{
		Assert.True(PackagedAppLaunchAdvisor.IsPackagedProject(true, packageType, true));
	}
}
