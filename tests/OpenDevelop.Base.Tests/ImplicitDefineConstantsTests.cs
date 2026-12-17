using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.LanguageServices;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>The expected symbols are those SDK 11.0.100 defines (msbuild -t:AddImplicitDefineConstants), for the few known versions listed here.</summary>
public class ImplicitDefineConstantsTests
{
	static readonly Dictionary<string, (string Include, string? Normalized)[]> items = new() {
		["SupportedNETCoreAppTargetFramework"] = [(".NETCoreApp,Version=v3.1", null), (".NETCoreApp,Version=v5.0", null), (".NETCoreApp,Version=v8.0", null), (".NETCoreApp,Version=v11.0", null)],
		["SupportedNETStandardTargetFramework"] = [(".NETStandard,Version=v1.6", null), (".NETStandard,Version=v2.0", null), (".NETStandard,Version=v2.1", null)],
		["SupportedNETFrameworkTargetFramework"] = [(".NETFramework,Version=v4.7.2", null), (".NETFramework,Version=v4.8", null), (".NETFramework,Version=v4.8.1", null)],
		["SdkSupportedTargetPlatformVersion"] = [("10.0.17763.1", "10.0.17763.0"), ("10.0.19041.0", null), ("10.0.26100.0", null)],
	};

	static string Get(string identifier, string version, params (string Name, string Value)[] more)
	{
		var properties = more.ToDictionary(p => p.Name, p => p.Value);
		properties["TargetFrameworkIdentifier"] = identifier;
		properties["TargetFrameworkVersion"] = version;
		properties.TryAdd("UsingMicrosoftNETSdk", "true");
		return string.Join(" ", ImplicitDefineConstants.Get(properties.GetValueOrDefault,
			type => items.GetValueOrDefault(type, []).Select(item => (item.Include, (Func<string, string?>)(name => name == "NormalizedSupportedTargetPlatformVersion" ? item.Normalized : null)))));
	}

	[Theory]
	[InlineData(".NETCoreApp", "v8.0", "NET NET8_0 NETCOREAPP NETCOREAPP3_1_OR_GREATER NET5_0_OR_GREATER NET8_0_OR_GREATER")]
	[InlineData(".NETCoreApp", "v3.1", "NETCOREAPP NETCOREAPP3_1 NETCOREAPP3_1_OR_GREATER")]
	[InlineData(".NETStandard", "v2.0", "NETSTANDARD NETSTANDARD2_0 NETSTANDARD1_6_OR_GREATER NETSTANDARD2_0_OR_GREATER")]
	[InlineData(".NETFramework", "v4.8", "NETFRAMEWORK NET48 NET472_OR_GREATER NET48_OR_GREATER")]
	public void TheTargetFrameworkGivesItsSymbols(string identifier, string version, string expected)
		=> Assert.Equal(expected, Get(identifier, version));

	[Fact]
	public void TheTargetPlatformGivesItsSymbols()
	{
		string symbols = Get(".NETCoreApp", "v8.0", ("TargetPlatformIdentifier", "Windows"), ("TargetPlatformVersion", "10.0.19041.0"));

		Assert.EndsWith(" WINDOWS WINDOWS10_0_19041_0 WINDOWS10_0_17763_0_OR_GREATER WINDOWS10_0_19041_0_OR_GREATER", symbols);
	}

	[Fact]
	public void AProjectThatTurnsThemOffOrDoesNotUseTheSdkHasNone()
	{
		Assert.Equal("", Get(".NETCoreApp", "v8.0", ("DisableImplicitFrameworkDefines", "true")));
		Assert.Equal("", Get(".NETFramework", "v4.8", ("UsingMicrosoftNETSdk", "")));
	}

	[Fact]
	public void VisualBasicGetsThemWithTheValueTheBuildGivesThem()
	{
		var options = LanguageServiceProjectSnapshotFactory.VisualBasicOptions("Visual Basic",
			name => name == "FinalDefineConstants" ? "DEBUG=-1" : null, [], ["NET", "NET8_0"]);

		Assert.Equal("DEBUG=-1,NET=-1,NET8_0=-1", options["FinalDefineConstants"]);
	}
}
