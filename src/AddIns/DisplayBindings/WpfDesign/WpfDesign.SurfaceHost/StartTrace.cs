using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace ICSharpCode.WpfDesign.SurfaceHost;

/// <summary>The times of opening a page, written when OPENDEVELOP_DESIGNER_TRACE is 1. The clock is that of the machine, so the lines of the
/// IDE (WpfViewContent) fit in between.</summary>
static class StartTrace
{
	internal static readonly bool IsOn = Environment.GetEnvironmentVariable("OPENDEVELOP_DESIGNER_TRACE") == "1";

	/// <summary>With the milliseconds of a clock and those spent in the JIT compiler so far, which tell where a slow machine takes its
	/// time: the difference to the line before is the step the message names. The Forms designer's host writes the same.</summary>
	internal static void Write(string message)
	{
		if (IsOn)
			Console.Error.WriteLine($"WpfDesign.SurfaceHost: {Environment.TickCount64} ms, {System.Runtime.JitInfo.GetCompilationTime().TotalMilliseconds:0} ms compiling: {message}");
	}

	internal static void WriteProgramBegins()
	{
		if (!IsOn)
			return;
		using var process = Process.GetCurrentProcess();
		Write($"program begins, {(DateTime.Now - process.StartTime).TotalMilliseconds:0} ms after its process");
	}
}

/// <summary>Adds up the time of the steps that are taken for many files.</summary>
sealed class StepTimes
{
	readonly Dictionary<string, (int Count, TimeSpan Time)> steps = new Dictionary<string, (int, TimeSpan)>();
	readonly Dictionary<string, TimeSpan> files = new Dictionary<string, TimeSpan>();

	internal T Measure<T>(string step, string file, Func<T> action)
	{
		var start = Stopwatch.GetTimestamp();
		try
		{
			return action();
		}
		finally
		{
			var time = Stopwatch.GetElapsedTime(start);
			var (count, before) = steps.GetValueOrDefault(step);
			steps[step] = (count + 1, before + time);
			files[file] = files.GetValueOrDefault(file) + time;
		}
	}

	/// <summary>Such as "read 12 in 340 ms, load 12 in 25 ms; slowest: A.dll 200 ms, B.dll 90 ms".</summary>
	public override string ToString()
		=> string.Join(", ", steps.Select(step => $"{step.Key} {step.Value.Count} in {step.Value.Time.TotalMilliseconds:0} ms"))
			+ "; slowest: " + string.Join(", ", files.OrderByDescending(file => file.Value).Take(5).Select(file => $"{file.Key} {file.Value.TotalMilliseconds:0} ms"));
}
