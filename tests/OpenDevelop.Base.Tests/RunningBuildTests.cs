using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Project;
using Xunit;

namespace OpenDevelop.Base.Tests;

public sealed class RunningBuildTests
{
	RunningBuild? current;
	bool designer;
	object solution = new();

	Task<RunningBuild.Turn> Ask() => RunningBuild.WaitForTurnAsync(() => current, () => designer, () => solution);

	void End()
	{
		var build = current!;
		current = null;
		designer = false;
		build.End();
	}

	[Fact]
	public async Task NoBuild_BuildsAtOnce()
	{
		var turn = Ask();
		Assert.True(turn.IsCompleted);
		Assert.Equal(RunningBuild.Turn.Build, await turn);
	}

	[Fact]
	public async Task BuildOfTheUser_RefusesASecondOne()
	{
		current = new RunningBuild();
		Assert.Equal(RunningBuild.Turn.Refused, await Ask());
	}

	/// <summary>The solution before was closed while it was built; the new one has to wait for the end of that build's process.</summary>
	[Fact]
	public async Task CancelledBuild_IsWaitedFor()
	{
		current = new RunningBuild();
		current.Cancel();
		var turn = Ask();
		Assert.False(turn.IsCompleted);
		End();
		Assert.Equal(RunningBuild.Turn.Build, await turn);
	}

	[Fact]
	public async Task BuildOfADesigner_IsWaitedFor()
	{
		current = new RunningBuild();
		designer = true;
		var turn = Ask();
		Assert.False(turn.IsCompleted);
		End();
		Assert.Equal(RunningBuild.Turn.Build, await turn);
	}

	[Fact]
	public async Task CancellingTheDesignersBuild_CancelsTheOneThatWaits()
	{
		current = new RunningBuild();
		designer = true;
		var turn = Ask();
		current.Cancel();
		End();
		Assert.Equal(RunningBuild.Turn.Cancelled, await turn);
	}

	[Fact]
	public async Task AnotherSolution_CancelsTheOneThatWaits()
	{
		current = new RunningBuild();
		current.Cancel();
		var turn = Ask();
		solution = new object();
		End();
		Assert.Equal(RunningBuild.Turn.Cancelled, await turn);
	}

	[Fact]
	public async Task OfTwoThatWait_OnlyOneBuilds()
	{
		current = new RunningBuild();
		current.Cancel();
		var first = Ask();
		var ended = current;
		current = new RunningBuild(); // what the first of them starts
		ended.End();
		Assert.Equal(RunningBuild.Turn.Refused, await first);
	}
}
