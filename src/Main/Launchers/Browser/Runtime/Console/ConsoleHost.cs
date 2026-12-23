using System;

namespace OpenDevelop.Launchers.Browser;

/// <summary>Connects <see cref="Console"/> with what stands for its terminal. The worker calls it by reflection, as it is compiled against .NET's own Console.</summary>
public static class ConsoleHost
{
	/// <summary>Gets text; true: from the error output. Without one, text goes to the browser's log.</summary>
	internal static Action<bool, string>? Write { get; private set; }
	/// <summary>Waits for a line, or for a key if true. Null is the end of the input.</summary>
	internal static Func<bool, string?>? Read { get; private set; }
	internal static bool IsTerminal => Columns > 0;
	internal static int Columns { get; private set; }
	internal static int Rows { get; private set; }

	/// <param name="columns">0: there is no terminal, only output and input.</param>
	public static void Connect(Action<bool, string> write, Func<bool, string?> read, int columns, int rows)
	{
		(Write, Read, Columns, Rows) = (write, read, columns, rows);
		Console.Reset();
	}
}
