using System;
using System.Threading;
using ICSharpCode.SharpDevelop.Designer.Surface;
using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>A double click is two presses made close together, however late the second one is handled.</summary>
public sealed class SystemDoubleClickTimeTests
{
	static int Interval => (int)SystemDoubleClickTime.Interval.TotalMilliseconds;

	[Fact]
	public void A_second_press_that_is_handled_late_still_counts()
	{
		var first = SystemDoubleClickTime.TimeOf(100_000);
		// The first click selects a control and fills the Properties pad.
		Thread.Sleep(Interval + 100);
		var second = SystemDoubleClickTime.TimeOf(100_030);

		Assert.True(SystemDoubleClickTime.Covers(first, second));
	}

	[Fact]
	public void Presses_made_too_far_apart_do_not_count_even_if_handled_together()
		=> Assert.False(SystemDoubleClickTime.Covers(
			SystemDoubleClickTime.TimeOf(100_000), SystemDoubleClickTime.TimeOf(100_000 + Interval)));

	[Fact]
	public void A_press_without_a_time_was_made_now()
	{
		var before = Environment.TickCount;
		var time = SystemDoubleClickTime.TimeOf(0);

		Assert.InRange(unchecked(time - before), 0, 10_000);
	}

	[Fact]
	public void The_time_may_wrap_around_between_the_presses()
	{
		Assert.True(SystemDoubleClickTime.Covers(int.MaxValue - 10, unchecked(int.MaxValue + 20)));
		Assert.False(SystemDoubleClickTime.Covers(100_030, 100_000));
	}
}
