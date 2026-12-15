using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A change to one of these properties can turn a project (un)startable, so the solution re-announces its startup state.</summary>
public sealed class StartabilityPropertiesTests
{
	[Theory]
	[InlineData("StartAction")]
	[InlineData("StartProgram")]
	[InlineData("StartURL")]
	[InlineData("OutputType")]
	[InlineData("startprogram")]
	public void StartabilityDecidingProperties_Affect(string name) => Assert.True(StartabilityProperties.Affects(name));

	[Theory]
	[InlineData("StartArguments")]
	[InlineData("StartWorkingDirectory")]
	[InlineData("RootNamespace")]
	[InlineData("")]
	[InlineData(null)]
	public void OtherProperties_DoNot(string? name) => Assert.False(StartabilityProperties.Affects(name!));
}
