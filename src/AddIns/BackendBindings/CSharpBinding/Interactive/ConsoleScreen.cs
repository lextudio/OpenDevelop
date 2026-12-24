using System.Runtime.InteropServices;

namespace OpenDevelop.CSharpInteractive;

/// <summary>What the terminal understands beside text.</summary>
static partial class ConsoleScreen
{
	const int StandardOutput = -11;
	const uint VirtualTerminal = 4;

	[LibraryImport("kernel32.dll")]
	private static partial nint GetStdHandle(int handle);
	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool GetConsoleMode(nint console, out uint mode);
	[LibraryImport("kernel32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static partial bool SetConsoleMode(nint console, uint mode);

	public static void Prepare()
	{
		Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
		if (OperatingSystem.IsWindows() && GetStdHandle(StandardOutput) is var console && GetConsoleMode(console, out uint mode))
			SetConsoleMode(console, mode | VirtualTerminal);
	}

	public static void Clear() => Console.Write("\e[H\e[2J\e[3J");

	public static void WriteError(string text) => Write(text, isError: true);

	public static void Write(string text, bool isError)
		=> Console.WriteLine(Console.IsOutputRedirected ? text : $"\e[{(isError ? 31 : 33)}m{text.TrimEnd()}\e[0m");

	/// <summary>The columns that the character takes.</summary>
	public static int WidthOf(char c)
		=> c is >= '\u1100' and <= '\u115f' or >= '\u2e80' and <= '\ua4cf' or >= '\uac00' and <= '\ud7a3' or >= '\uf900' and <= '\ufaff' or >= '\ufe30' and <= '\ufe6f' or >= '\uff00' and <= '\uff60' or >= '\uffe0' and <= '\uffe6' ? 2
			: char.IsLowSurrogate(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark ? 0
			: char.IsHighSurrogate(c) ? 2 : 1;
}
