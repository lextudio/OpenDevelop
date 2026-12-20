using System;
using System.Diagnostics;
using System.Reflection;
using Debugger.AddIn.Service.Dap;
using Xunit;

namespace OpenDevelop.Base.Tests;

// A PerfTip shows the time from the continue or step that led to a stop.
public sealed class PerfTipTests
{
	static T Call<T>(Type type, string name, params object[] args)
		=> (T)type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args)!;

	[Fact]
	public void Elapsed_IsMeasuredOnlyAfterAResume()
	{
		Assert.Null(typeof(DapSession).GetMethod("ElapsedSince", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { 0L }));
		long started = Stopwatch.GetTimestamp() - Stopwatch.Frequency / 10;
		var elapsed = Call<TimeSpan?>(typeof(DapSession), "ElapsedSince", started);
		Assert.NotNull(elapsed);
		Assert.InRange(elapsed!.Value.TotalMilliseconds, 100, 60_000);
	}
}
