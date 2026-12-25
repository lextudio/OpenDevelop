using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// The console of a program in the program process: what it prints goes through the `dotnet` program that waits for it, and what it reads
/// comes from that program's own input, which this process opens too. So the terminal itself does the line editing, the echo and Ctrl+C.
/// </summary>
sealed class ProgramConsole
{
	// Linux's numbers, the same for each processor Android runs on.
	const int SocketLevel = 1, PeerCredentials = 17, NoControllingTerminal = 0x100, WindowSize = 0x5413;
	const int LocalFlags = 12, Canonical = 2, Echo = 8;

	readonly WorkerProtocol program;
	readonly int input, columns, rows;
	readonly Decoder decoder = Encoding.UTF8.GetDecoder();
	string waiting = "";

	/// <param name="processId">The `dotnet` program's.</param>
	public ProgramConsole(WorkerProtocol program, int processId)
	{
		this.program = program;
		input = open($"/proc/{processId}/fd/0", NoControllingTerminal);
		int output = open($"/proc/{processId}/fd/1", NoControllingTerminal | 1);
		var size = new ushort[4];
		if (output >= 0 && ioctl(output, WindowSize, size) == 0)
			(rows, columns) = (size[0], size[1]);
		if (output >= 0)
			close(output);
	}

	/// <summary>The process at the other end of a socket.</summary>
	public static int ProcessOf(Socket client)
	{
		var credentials = new int[3];
		client.GetRawSocketOption(SocketLevel, PeerCredentials, MemoryMarshal.AsBytes<int>(credentials));
		return credentials[0];
	}

	/// <summary>Gives it to the replacement of System.Console, which ../../Browser/Runtime/Console makes for the web version too.</summary>
	public void Connect(Assembly console)
		=> console.GetType("OpenDevelop.Launchers.Browser.ConsoleHost", throwOnError: true)!
			.GetMethod("Connect")!.Invoke(null, [(Action<bool, string>)Write, (Func<bool, string?>)Read, columns, rows]);

	void Write(bool isError, string text)
	{
		var writer = isError ? program.Error : program.Output;
		writer.Write(text);
		writer.Flush();
	}

	/// <summary>Waits for a line without its end, or for a key: a character or the escape sequence of a terminal. Null is the end of the input.</summary>
	string? Read(bool isKey)
	{
		var settings = new byte[64];
		if (!isKey || tcgetattr(input, settings) != 0)
			return isKey ? NextKey() : NextLine();
		var direct = (byte[])settings.Clone();
		direct[LocalFlags] &= unchecked((byte)~(Canonical | Echo));
		tcsetattr(input, 0, direct);
		try {
			return NextKey();
		} finally {
			tcsetattr(input, 0, settings);
		}
	}

	string? NextLine()
	{
		int end;
		while ((end = waiting.IndexOf('\n')) < 0) {
			if (!Fill())
				return waiting.Length > 0 ? Take(waiting.Length) : null;
		}
		return Take(end + 1)[..^1].TrimEnd('\r');
	}

	string? NextKey()
	{
		if (waiting.Length == 0 && !Fill())
			return null;
		// ESC and a character, or ESC [ parameters letter, or ESC O letter
		int length = 1;
		if (waiting[0] == '\x1b' && waiting.Length > 1) {
			length = 2;
			if (waiting[1] is '[' or 'O') {
				while (length < waiting.Length && waiting[length] is < '@' or > '~')
					length++;
				length = Math.Min(length + 1, waiting.Length);
			}
		} else if (char.IsHighSurrogate(waiting[0]) && waiting.Length > 1) {
			length = 2;
		}
		return Take(length);
	}

	string Take(int length)
	{
		string text = waiting[..length];
		waiting = waiting[length..];
		return text;
	}

	bool Fill()
	{
		var bytes = new byte[4096];
		int count = (int)read(input, bytes, bytes.Length);
		if (count <= 0)
			return false;
		waiting += Decode(bytes.AsSpan(0, count));
		return true;
	}

	string Decode(ReadOnlySpan<byte> bytes)
	{
		var characters = new char[decoder.GetCharCount(bytes, flush: false)];
		return new string(characters, 0, decoder.GetChars(bytes, characters, flush: false));
	}

	[DllImport("libc")]
	static extern int open(string path, int flags);
	[DllImport("libc")]
	static extern int close(int file);
	[DllImport("libc")]
	static extern nint read(int file, byte[] buffer, nint count);
	[DllImport("libc")]
	static extern int ioctl(int file, int request, ushort[] size);
	[DllImport("libc")]
	static extern int tcgetattr(int file, byte[] settings);
	[DllImport("libc")]
	static extern int tcsetattr(int file, int when, byte[] settings);
}
