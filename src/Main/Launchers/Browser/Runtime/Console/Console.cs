using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OpenDevelop.Launchers.Browser;

namespace System;

/// <summary>
/// The console of a program in a web worker: a terminal that takes escape sequences, or only output and input (<see cref="ConsoleHost"/>). A
/// browser's own one refuses colors, positions, keys and lines. What .NET supports only on Windows throws here as it does on Linux.
/// </summary>
public static class Console
{
	/// <summary>What .NET gives where the color is not known.</summary>
	const ConsoleColor UnknownColor = (ConsoleColor)(-1);
	const int DefaultColumns = 120, DefaultRows = 30;
	/// <summary>The terminal's numbers of the first eight colors, which <see cref="ConsoleColor"/> has in another order. The other eight are the bright ones.</summary>
	static readonly int[] colorNumbers = [0, 4, 2, 6, 1, 5, 3, 7];

	static readonly Lock initialization = new();
	static TextWriter? output, error;
	static TextReader? input;
	static ConsoleColor foreground = UnknownColor, background = UnknownColor;

	/// <summary>The host has changed.</summary>
	internal static void Reset() => (output, error, input) = (null, null, null);

	static bool IsTerminal => ConsoleHost.IsTerminal;

	/// <summary>Only for a terminal: nothing else understands the sequence.</summary>
	static void Send(string sequence)
	{
		if (IsTerminal)
			Out.Write(sequence);
	}

	static PlatformNotSupportedException OnlyOnWindows() => new("Only Windows supports this.");

	#region Output and input

	public static TextWriter Out => Initialized(ref output, () => TextWriter.Synchronized(new HostWriter(isError: false)));
	public static TextWriter Error => Initialized(ref error, () => TextWriter.Synchronized(new HostWriter(isError: true)));
	public static TextReader In => Initialized(ref input, () => TextReader.Synchronized(new HostReader()));

	static T Initialized<T>(ref T? field, Func<T> create) where T : class
	{
		if (field == null) {
			lock (initialization)
				field ??= create();
		}
		return field;
	}

	public static void SetOut(TextWriter newOut) => output = TextWriter.Synchronized(newOut ?? throw new ArgumentNullException(nameof(newOut)));
	public static void SetError(TextWriter newError) => error = TextWriter.Synchronized(newError ?? throw new ArgumentNullException(nameof(newError)));
	public static void SetIn(TextReader newIn) => input = TextReader.Synchronized(newIn ?? throw new ArgumentNullException(nameof(newIn)));

	public static bool IsOutputRedirected => !IsTerminal;
	public static bool IsErrorRedirected => !IsTerminal;
	public static bool IsInputRedirected => !IsTerminal;

	public static Encoding OutputEncoding { get; set; } = new UTF8Encoding(false);
	public static Encoding InputEncoding { get; set; } = new UTF8Encoding(false);

	public static Stream OpenStandardOutput() => new HostOutputStream(isError: false);
	public static Stream OpenStandardOutput(int bufferSize) => OpenStandardOutput();
	public static Stream OpenStandardError() => new HostOutputStream(isError: true);
	public static Stream OpenStandardError(int bufferSize) => OpenStandardError();
	public static Stream OpenStandardInput() => new HostInputStream();
	public static Stream OpenStandardInput(int bufferSize) => OpenStandardInput();
	/// <summary>The files of the C library, whose output goes to the browser's log.</summary>
	public static SafeFileHandle OpenStandardInputHandle() => new(0, ownsHandle: false);
	public static SafeFileHandle OpenStandardOutputHandle() => new(1, ownsHandle: false);
	public static SafeFileHandle OpenStandardErrorHandle() => new(2, ownsHandle: false);

	public static int Read() => In.Read();
	public static string? ReadLine() => In.ReadLine();

	#endregion

	#region Keys

	/// <summary>Always false: a key comes only when a program waits for one.</summary>
	public static bool KeyAvailable => KeyReader.HasKey;

	public static ConsoleKeyInfo ReadKey() => ReadKey(intercept: false);

	public static ConsoleKeyInfo ReadKey(bool intercept)
	{
		ConsoleKeyInfo key = KeyReader.Read();
		if (!intercept && key.KeyChar is not ('\0' or '\x1b') && (key.Modifiers & ConsoleModifiers.Control) == 0)
			Out.Write(key.KeyChar == '\r' ? "\n" : key.KeyChar.ToString());
		return key;
	}

	public static bool TreatControlCAsInput { get; set; }
	public static bool CapsLock => throw OnlyOnWindows();
	public static bool NumberLock => throw OnlyOnWindows();

	/// <summary>Never raised: Ctrl+C ends the program's worker.</summary>
	public static event ConsoleCancelEventHandler? CancelKeyPress { add { } remove { } }

	#endregion

	#region Colors

	public static ConsoleColor ForegroundColor {
		get => foreground;
		set => Send(ColorSequence(foreground = Checked(value), 30));
	}

	public static ConsoleColor BackgroundColor {
		get => background;
		set => Send(ColorSequence(background = Checked(value), 40));
	}

	public static void ResetColor()
	{
		foreground = background = UnknownColor;
		Send("\x1b[0m");
	}

	static ConsoleColor Checked(ConsoleColor color)
		=> color is UnknownColor or (>= ConsoleColor.Black and <= ConsoleColor.White) ? color : throw new ArgumentException("The console color is not valid.");

	/// <param name="first">The number of the first color: 30 for the text, 40 for its background.</param>
	static string ColorSequence(ConsoleColor color, int first)
		=> color == UnknownColor ? $"\x1b[{first + 9}m" : $"\x1b[{first + colorNumbers[(int)color & 7] + (color > ConsoleColor.Gray ? 60 : 0)}m";

	#endregion

	#region Screen

	public static int WindowWidth { get => IsTerminal ? ConsoleHost.Columns : DefaultColumns; set => throw OnlyOnWindows(); }
	public static int WindowHeight { get => IsTerminal ? ConsoleHost.Rows : DefaultRows; set => throw OnlyOnWindows(); }
	public static int WindowLeft { get => 0; set => throw OnlyOnWindows(); }
	public static int WindowTop { get => 0; set => throw OnlyOnWindows(); }
	public static int BufferWidth { get => WindowWidth; set => throw OnlyOnWindows(); }
	public static int BufferHeight { get => WindowHeight; set => throw OnlyOnWindows(); }
	public static int LargestWindowWidth => WindowWidth;
	public static int LargestWindowHeight => WindowHeight;
	public static void SetWindowSize(int width, int height) => throw OnlyOnWindows();
	public static void SetWindowPosition(int left, int top) => throw OnlyOnWindows();
	public static void SetBufferSize(int width, int height) => throw OnlyOnWindows();
	public static void MoveBufferArea(int sourceLeft, int sourceTop, int sourceWidth, int sourceHeight, int targetLeft, int targetTop) => throw OnlyOnWindows();
	public static void MoveBufferArea(int sourceLeft, int sourceTop, int sourceWidth, int sourceHeight, int targetLeft, int targetTop, char sourceChar, ConsoleColor sourceForeColor, ConsoleColor sourceBackColor) => throw OnlyOnWindows();

	/// <summary>The screen, and what has scrolled out of it.</summary>
	public static void Clear() => Send("\x1b[H\x1b[2J\x1b[3J");

	public static void SetCursorPosition(int left, int top)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(left);
		ArgumentOutOfRangeException.ThrowIfNegative(top);
		Send($"\x1b[{top + 1};{left + 1}H");
	}

	public static (int Left, int Top) GetCursorPosition()
	{
		if (!IsTerminal)
			return (0, 0);
		Send("\x1b[6n");
		return KeyReader.ReadCursorPosition();
	}

	public static int CursorLeft { get => GetCursorPosition().Left; set => SetCursorPosition(value, CursorTop); }
	public static int CursorTop { get => GetCursorPosition().Top; set => SetCursorPosition(CursorLeft, value); }
	public static int CursorSize { get => 100; set => throw OnlyOnWindows(); }
	public static bool CursorVisible { get => throw OnlyOnWindows(); set => Send(value ? "\x1b[?25h" : "\x1b[?25l"); }
	public static string Title { get => throw OnlyOnWindows(); set => Send($"\x1b]0;{value ?? throw new ArgumentNullException(nameof(value))}\a"); }
	public static void Beep() => Send("\a");
	public static void Beep(int frequency, int duration) => throw OnlyOnWindows();

	#endregion

	#region Write

	public static void WriteLine() => Out.WriteLine();
	public static void WriteLine(bool value) => Out.WriteLine(value);
	public static void WriteLine(char value) => Out.WriteLine(value);
	public static void WriteLine(char[]? buffer) => Out.WriteLine(buffer);
	public static void WriteLine(char[] buffer, int index, int count) => Out.WriteLine(buffer, index, count);
	public static void WriteLine(decimal value) => Out.WriteLine(value);
	public static void WriteLine(double value) => Out.WriteLine(value);
	public static void WriteLine(float value) => Out.WriteLine(value);
	public static void WriteLine(int value) => Out.WriteLine(value);
	public static void WriteLine(uint value) => Out.WriteLine(value);
	public static void WriteLine(long value) => Out.WriteLine(value);
	public static void WriteLine(ulong value) => Out.WriteLine(value);
	public static void WriteLine(object? value) => Out.WriteLine(value);
	public static void WriteLine(string? value) => Out.WriteLine(value);
	public static void WriteLine(ReadOnlySpan<char> value) => Out.WriteLine(value);
	public static void WriteLine(string format, object? arg0) => Out.WriteLine(format, arg0);
	public static void WriteLine(string format, object? arg0, object? arg1) => Out.WriteLine(format, arg0, arg1);
	public static void WriteLine(string format, object? arg0, object? arg1, object? arg2) => Out.WriteLine(format, arg0, arg1, arg2);
	public static void WriteLine(string format, params object?[]? arg) => Out.WriteLine(format, arg ?? [null]);
	public static void WriteLine(string format, params ReadOnlySpan<object?> arg) => Out.WriteLine(format, arg);
	public static void Write(bool value) => Out.Write(value);
	public static void Write(char value) => Out.Write(value);
	public static void Write(char[]? buffer) => Out.Write(buffer);
	public static void Write(char[] buffer, int index, int count) => Out.Write(buffer, index, count);
	public static void Write(decimal value) => Out.Write(value);
	public static void Write(double value) => Out.Write(value);
	public static void Write(float value) => Out.Write(value);
	public static void Write(int value) => Out.Write(value);
	public static void Write(uint value) => Out.Write(value);
	public static void Write(long value) => Out.Write(value);
	public static void Write(ulong value) => Out.Write(value);
	public static void Write(object? value) => Out.Write(value);
	public static void Write(string? value) => Out.Write(value);
	public static void Write(ReadOnlySpan<char> value) => Out.Write(value);
	public static void Write(string format, object? arg0) => Out.Write(format, arg0);
	public static void Write(string format, object? arg0, object? arg1) => Out.Write(format, arg0, arg1);
	public static void Write(string format, object? arg0, object? arg1, object? arg2) => Out.Write(format, arg0, arg1, arg2);
	public static void Write(string format, params object?[]? arg) => Out.Write(format, arg ?? [null]);
	public static void Write(string format, params ReadOnlySpan<object?> arg) => Out.Write(format, arg);

	#endregion
}
