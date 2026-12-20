namespace AttachFixture;

/// <summary>A long-running managed program so the debugger can attach to a process it did not
/// start. Attaching stops at the marked line once a breakpoint is set. With --count, a second
/// thread counts as fast as it can, so a test can tell whether a step let it run.</summary>
public static class Program
{
	public static long Counter;

	public static void Main(string[] args)
	{
		if (args.Contains("--count"))
			new Thread(() => { while (true) Interlocked.Increment(ref Counter); }) { IsBackground = true }.Start();
		while (true)
		{
			Work();
			Thread.Sleep(200);
		}
	}

	static int Work()
	{
		var attachMarker = 7; // attach-breakpoint-line
		return attachMarker;
	}
}
