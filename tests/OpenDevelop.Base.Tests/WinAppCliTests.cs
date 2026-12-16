using System;
using System.IO;
using System.Linq;

using Debugger.AddIn.PackagedApp;
using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// The IDE starts a packaged WinUI project through the winapp CLI and reads its answer. The shapes below are
/// the ones winapp 0.8.0 produced when it started Rebound.Shell: a banner before the version, the build's own
/// output before the JSON, and an "Error" object when Developer Mode is off.
/// </summary>
public sealed class WinAppCliTests
{
	const string VersionOutput = @"            _                                 _ _
  __      _(_)_ __   __ _ _ __  _ __      ___| (_)
 Windows App Development CLI - Version 0.8.0
Welcome to the Windows App Development CLI! By using this tool, you agree to the
collection of anonymous usage data. Privacy policy: https://go.microsoft.com/fwlink/?LinkId=521839

0.8.0
";

	[Fact]
	public void ParseVersion_TakesTheLastVersionAfterTheBanner()
	{
		Assert.Equal(new Version(0, 8, 0), WinAppCli.ParseVersion(VersionOutput));
	}

	[Theory]
	[InlineData("")]
	[InlineData(null)]
	[InlineData("no version here")]
	public void ParseVersion_NoVersion_IsNull(string? output)
	{
		Assert.Null(WinAppCli.ParseVersion(output!));
	}

	[Fact]
	public void FindExecutable_ReturnsTheFirstDirectoryThatHasIt_AndSkipsBadEntries()
	{
		string root = Path.Combine(Path.GetTempPath(), "od-winapp-" + Guid.NewGuid().ToString("N"));
		string first = Path.Combine(root, "a");
		string second = Path.Combine(root, "b");
		Directory.CreateDirectory(first);
		Directory.CreateDirectory(second);
		try {
			File.WriteAllBytes(Path.Combine(second, "winapp.exe"), Array.Empty<byte>());
			Assert.Equal(Path.Combine(second, "winapp.exe"),
				WinAppCli.FindExecutable(new[] { "", "  ", "\0bad", first, second }));
			Assert.Null(WinAppCli.FindExecutable(new[] { first }));
			Assert.Null(WinAppCli.FindExecutable(null!));
		} finally {
			Directory.Delete(root, recursive: true);
		}
	}

	[Theory]
	[InlineData("x64", "x64")]
	[InlineData("ARM64", "arm64")]
	[InlineData("x86", "x86")]
	[InlineData("AnyCPU", null)]
	[InlineData("", null)]
	[InlineData(null, null)]
	public void ToArchitecture_MapsOnlyConcretePlatforms(string? platform, string? expected)
	{
		Assert.Equal(expected, WinAppCli.ToArchitecture(platform!));
	}

	[Fact]
	public void BuildRunArguments_DetachesAndAsksForJson()
	{
		var arguments = WinAppCli.BuildRunArguments(@"C:\src\Rebound.Shell.csproj", "Debug", "x64");

		Assert.Equal(new[] { "run", @"C:\src\Rebound.Shell.csproj", "--arch", "x64", "--configuration", "Debug", "--detach", "--json" }, arguments);
	}

	[Fact]
	public void BuildRunArguments_OmitsWhatIsNotKnown()
	{
		var arguments = WinAppCli.BuildRunArguments("App.csproj", "", "AnyCPU");

		Assert.Equal(new[] { "run", "App.csproj", "--detach", "--json" }, arguments);
		Assert.DoesNotContain("--arch", arguments);
	}

	[Fact]
	public void ParseRunOutput_ReadsTheJsonThatFollowsTheBuildOutput()
	{
		string output = "Build succeeded.\r\n    85 Warning(s)\r\n    0 Error(s)\r\n{\r\n  \"AUMID\": \"Rebound.Shell_rcz2tbwv5qzb8!App\",\r\n  \"ProcessId\": 5340,\r\n  \"devTools\": {\r\n    \"nodeCount\": 78\r\n  }\r\n}\r\n";

		var result = WinAppCli.ParseRunOutput(output);

		Assert.NotNull(result);
		Assert.Equal(5340, result!.ProcessId);
		Assert.Equal("Rebound.Shell_rcz2tbwv5qzb8!App", result.AppUserModelId);
		Assert.Null(result.Error);
	}

	[Fact]
	public void ParseRunOutput_ReadsTheErrorWhenDeveloperModeIsOff()
	{
		string output = "{\n  \"Error\": \"Developer Mode is not enabled on this machine. Please enable Developer Mode and try again.\",\n  \"devTools\": { \"mode\": \"on\" }\n}";

		var result = WinAppCli.ParseRunOutput(output);

		Assert.NotNull(result);
		Assert.Null(result!.ProcessId);
		Assert.Contains("Developer Mode", result.Error);
	}

	[Theory]
	[InlineData("")]
	[InlineData("Build FAILED. no json at all")]
	[InlineData("{ not json")]
	public void ParseRunOutput_WithoutUsableJson_IsNull(string output)
	{
		Assert.Null(WinAppCli.ParseRunOutput(output));
	}

	[Fact]
	public void CliMessage_WhenMissing_NamesTheInstallCommandAndTheUnpackagedWayOut()
	{
		string? message = PackagedAppLaunchAdvisor.GetCliMessage("Rebound.Shell", cliPath: null, cliVersion: null);

		Assert.NotNull(message);
		Assert.Contains("winapp", message);
		Assert.Contains(WinAppCli.InstallCommand, message);
		Assert.Contains("WindowsPackageType", message);
	}

	[Fact]
	public void CliMessage_WhenTooOld_NamesBothVersionsAndTheUpgradeCommand()
	{
		string? message = PackagedAppLaunchAdvisor.GetCliMessage("App", @"C:\x\winapp.exe", new Version(0, 7, 2));

		Assert.NotNull(message);
		Assert.Contains("0.7.2", message);
		Assert.Contains(WinAppCli.MinimumVersion.ToString(), message);
		Assert.Contains("winget upgrade", message);
	}

	[Theory]
	[InlineData("0.8.0")]
	[InlineData("0.9.1")]
	[InlineData("1.0.0")]
	public void CliMessage_WhenCurrentEnough_IsNull(string version)
	{
		Assert.Null(PackagedAppLaunchAdvisor.GetCliMessage("App", @"C:\x\winapp.exe", Version.Parse(version)));
	}

	[Fact]
	public void CliMessage_WhenTheVersionCannotBeRead_IsNotBlocking()
	{
		// An unreadable version must not stop a start that may well work.
		Assert.Null(PackagedAppLaunchAdvisor.GetCliMessage("App", @"C:\x\winapp.exe", cliVersion: null));
	}
}
