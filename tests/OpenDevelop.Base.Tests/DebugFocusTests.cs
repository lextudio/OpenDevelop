using System;
using Debugger.AddIn.Service;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>Which of several programs being debugged the pads and the commands follow.</summary>
public class DebugFocusTests
{
	sealed class Program : IDebugFocusItem
	{
		public bool IsStopped { get; set; }
	}

	DateTime now = new(2026, 1, 1);
	readonly DebugFocus<Program> focus;
	readonly Program a = new(), b = new(), c = new();

	public DebugFocusTests()
	{
		focus = new(() => now);
		focus.Add(a);
		focus.Add(b);
		focus.Add(c);
	}

	bool Stop(Program program)
	{
		program.IsStopped = true;
		return focus.Stopped(program);
	}

	[Fact]
	public void AStoppedProgram_IsShown_WhenTheCurrentOneRuns()
	{
		Assert.Same(a, focus.Current);
		Assert.True(Stop(b));
		Assert.Same(b, focus.Current);
	}

	[Fact]
	public void TheProgramInUse_IsNotTakenAway_AndTheOthersFollowInTheirOrder()
	{
		Assert.True(Stop(a));
		Assert.False(Stop(c));
		Assert.False(Stop(b));
		Assert.Same(a, focus.Current);
		Assert.Null(focus.MoveToWaiting());

		a.IsStopped = false;
		Assert.Same(c, focus.MoveToWaiting());
		c.IsStopped = false;
		Assert.Same(b, focus.MoveToWaiting());
		b.IsStopped = false;
		Assert.Null(focus.MoveToWaiting());
		Assert.Same(b, focus.Current);
	}

	[Fact]
	public void AStep_KeepsTheProgram_UntilItTakesTooLong()
	{
		Stop(a);
		focus.Stepping();
		a.IsStopped = false;
		Assert.False(Stop(b));
		Assert.Null(focus.MoveToWaiting());
		Assert.True(Stop(a));

		focus.Stepping();
		a.IsStopped = false;
		now += DebugFocus<Program>.StepGrace;
		Assert.Same(b, focus.MoveToWaiting());
	}

	[Fact]
	public void Continue_EndsTheWaitForAStep()
	{
		Stop(a);
		Stop(b);
		focus.Stepping();
		Assert.Same(b, focus.Continuing());
	}

	[Fact]
	public void Continue_ShowsTheWaitingProgram_AlsoWhenTheOtherStopsAgainAtOnce()
	{
		Stop(a);
		Stop(b);
		Assert.Same(b, focus.Continuing());
		// It never looked like a running one.
		Assert.False(Stop(a));
		Assert.Same(b, focus.Current);
		Assert.Same(a, focus.Continuing());
	}

	[Fact]
	public void Continue_DoesNotShowAProgramThatRunsOnToo()
	{
		Stop(a);
		Stop(b);
		Assert.Null(focus.Continuing(b));
		Assert.Same(a, focus.Current);
	}

	[Fact]
	public void ChosenAgainBeforeTheContinueIsAnswered_TheProgramKeepsTheFocus()
	{
		Stop(a);
		Stop(b);
		Assert.Same(b, focus.Continuing());
		// The adapter has not said yet that a runs, so it still counts as stopped.
		Assert.True(focus.Select(a));
		a.IsStopped = false;
		Assert.Equal((null, true), focus.RanOn(a));
		Assert.Same(a, focus.Current);
	}

	[Fact]
	public void ChosenAgainBeforeTheContinueIsAnswered_AProgramThatStopsLaterIsStillShown()
	{
		Stop(a);
		Stop(b);
		focus.Continuing();
		focus.Select(a);
		Assert.False(Stop(c));
		a.IsStopped = false;
		Assert.Equal((c, true), focus.RanOn(a));
		Assert.Same(c, focus.Current);
	}

	[Fact]
	public void AProgramThatRunsOnByItself_GivesWayToTheWaitingOne()
	{
		Stop(a);
		Stop(b);
		a.IsStopped = false;
		Assert.Equal((b, false), focus.RanOn(a));
	}

	[Fact]
	public void AProgramLeftStopped_WaitsForItsTurnAgain()
	{
		Stop(a);
		Stop(b);
		Assert.True(focus.Select(b));
		Assert.False(focus.Select(b));
		b.IsStopped = false;
		Assert.Same(a, focus.MoveToWaiting());
	}

	[Fact]
	public void WhenTheCurrentProgramEnds_AStoppedOneTakesItsPlace()
	{
		Stop(a);
		Stop(c);
		Assert.Equal((true, false), focus.Remove(a));
		Assert.Same(c, focus.Current);
		Assert.Equal((false, false), focus.Remove(b));
		Assert.Equal((false, false), focus.Remove(b));
		Assert.Equal((true, true), focus.Remove(c));
		Assert.Null(focus.Current);
		Assert.False(focus.Stopped(c));
	}
}
