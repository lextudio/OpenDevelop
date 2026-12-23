namespace AttachFixture;

/// <summary>A long-running managed program so the debugger can attach to a process it did not
/// start. Attaching stops at the marked line once a breakpoint is set. With --count, a second
/// thread counts as fast as it can, so a test can tell whether a step let it run. It echoes its input.</summary>
public static class Program
{
	public static long Counter;

	public static void Main(string[] args)
	{
		// What it reads it writes back, so a test can tell that its input reaches it (a terminal); without input it ends at once.
		new Thread(() => { string? line; while ((line = Console.ReadLine()) != null) Console.WriteLine(Echo(line)); }) { IsBackground = true }.Start();
		if (args.Contains("--count"))
			new Thread(() => { while (true) Interlocked.Increment(ref Counter); }) { IsBackground = true }.Start();
		// With --crash, it ends with an exception nothing handles.
		if (args.Contains("--crash"))
			Fail();
		// With --throw-when <file>, each pass throws and handles an exception once the file exists.
		int flag = Array.IndexOf(args, "--throw-when");
		string? throwWhen = flag >= 0 && flag + 1 < args.Length ? args[flag + 1] : null;
		while (true)
		{
			if (throwWhen != null && File.Exists(throwWhen))
			{
				try { Fail(); }
				catch (InvalidOperationException) { }
			}
			Work();
			Thread.Sleep(200);
		}
	}

	// A test changes this text while the program runs.
	static string Echo(string line) => "echo: " + line;

	static void Fail() => throw new InvalidOperationException("The fixture failed on purpose."); // fixture-throw-line

	static int Work()
	{
		var attachMarker = 7; // attach-breakpoint-line
		return attachMarker;
	}
}
