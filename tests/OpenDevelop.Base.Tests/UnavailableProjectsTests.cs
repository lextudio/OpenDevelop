using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>When a project that could not be loaded makes the build fail.</summary>
public sealed class UnavailableProjectsTests
{
	[Theory]
	[InlineData(true, new[] { true, false }, true)] // asked for, with a dependency that can be built
	[InlineData(false, new[] { true, true }, true)] // nothing was built
	[InlineData(false, new[] { true, false }, false)] // the others decide
	[InlineData(false, new bool[0], false)] // only unloaded projects
	public void FailBuild(bool askedForIsUnavailable, bool[] areUnavailable, bool fails)
		=> Assert.Equal(fails, UnavailableProjects.FailBuild(askedForIsUnavailable, areUnavailable));
}
