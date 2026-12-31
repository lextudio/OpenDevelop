using ICSharpCode.SharpDevelop.Project;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Run and Run Without Debugging that are chosen while a designer builds its page's project start when that build has ended.</summary>
public sealed class StartAfterDesignerBuildTests
{
	readonly StartAfterDesignerBuild build = new();
	readonly object solution = new();
	string started = "";

	[Fact]
	public void TheLastChoice_StartsOnce_WhenTheBuildHasEnded()
	{
		Assert.False(build.Keep(solution, () => started += "early"));
		build.BuildStarts();
		Assert.True(build.IsBuilding);
		Assert.True(build.Keep(solution, () => started += "debug"));
		Assert.True(build.Keep(solution, () => started += "run"));
		Assert.Equal("", started);
		build.BuildEnded(solution, cancelled: false)!();
		Assert.Equal("run", started);
		Assert.False(build.IsBuilding);
		build.BuildStarts();
		Assert.Null(build.BuildEnded(solution, cancelled: false));
	}

	[Fact]
	public async Task CodeThatBuilds_WaitsForTheEnd()
	{
		var token = TestContext.Current.CancellationToken;
		await build.WaitForEndAsync(token);
		build.BuildStarts();
		var waiting = build.WaitForEndAsync(token);
		Assert.False(waiting.IsCompleted);
		build.BuildEnded(solution, cancelled: true);
		await waiting.WaitAsync(TimeSpan.FromSeconds(10), token);
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public void NothingStarts_AfterACancelledBuild_OrInAnotherSolution(bool cancelled, bool otherSolution)
	{
		build.BuildStarts();
		build.Keep(solution, () => started += "run");
		Assert.Null(build.BuildEnded(otherSolution ? new object() : solution, cancelled));
	}
}
