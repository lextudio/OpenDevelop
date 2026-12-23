using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenDevelop.Launchers.Browser;

/// <summary>Hands each piece of text to the host at once, as a console does.</summary>
sealed class HostWriter(bool isError) : TextWriter
{
	public override Encoding Encoding => Console.OutputEncoding;
	public override void Write(char value) => Write(value.ToString());
	public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
	public override void Write(ReadOnlySpan<char> buffer) => Write(buffer.ToString());
	public override void WriteLine(string? value) => Write(value + "\n");
	public override void WriteLine() => Write("\n");

	public override void Write(string? value)
	{
		if (string.IsNullOrEmpty(value))
			return;
		if (ConsoleHost.Write is { } write)
			write(isError, value);
		else
			BrowserLog.Write(isError, Encoding.UTF8.GetBytes(value));
	}
}

/// <summary>The C library's output, of which the runtime makes lines of the browser's log.</summary>
static unsafe partial class BrowserLog
{
	[DllImport("libSystem.Native", EntryPoint = "SystemNative_Write")]
	static extern int Write(IntPtr file, byte* bytes, int count);

	public static void Write(bool isError, ReadOnlySpan<byte> text)
	{
		fixed (byte* start = text) {
			for (int written = 0; written < text.Length;) {
				int count = Write(isError ? 2 : 1, start + written, text.Length - written);
				if (count <= 0)
					return;
				written += count;
			}
		}
	}
}

/// <summary>Asks the host for a line when one is read.</summary>
sealed class HostReader : TextReader
{
	string line = "";
	int position;
	bool hasEnded;

	bool Fill()
	{
		if (position < line.Length)
			return true;
		if (hasEnded)
			return false;
		if (ConsoleHost.Read?.Invoke(false) is not { } text) {
			hasEnded = true;
			return false;
		}
		line = text + "\n";
		position = 0;
		// A terminal has shown what was typed.
		if (!ConsoleHost.IsTerminal)
			Console.Out.Write(line);
		return true;
	}

	public override int Peek() => Fill() ? line[position] : -1;
	public override int Read() => Fill() ? line[position++] : -1;

	public override int Read(char[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));

	public override int Read(Span<char> buffer)
	{
		if (buffer.Length == 0 || !Fill())
			return 0;
		int count = Math.Min(buffer.Length, line.Length - position);
		line.AsSpan(position, count).CopyTo(buffer);
		position += count;
		return count;
	}

	public override string? ReadLine()
	{
		if (!Fill())
			return null;
		string rest = line[position..^1];
		position = line.Length;
		return rest;
	}

	public override string ReadToEnd()
	{
		var text = new StringBuilder();
		while (Fill()) {
			text.Append(line, position, line.Length - position);
			position = line.Length;
		}
		return text.ToString();
	}
}

sealed class HostOutputStream(bool isError) : OneWayStream
{
	readonly Decoder decoder = Encoding.UTF8.GetDecoder();

	public override bool CanWrite => true;
	public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

	public override void Write(ReadOnlySpan<byte> buffer)
	{
		if (ConsoleHost.Write is not { } write) {
			BrowserLog.Write(isError, buffer);
			return;
		}
		string text;
		lock (decoder) {
			var characters = new char[decoder.GetCharCount(buffer, flush: false)];
			text = new string(characters, 0, decoder.GetChars(buffer, characters, flush: false));
		}
		if (text.Length > 0)
			write(isError, text);
	}
}

/// <summary>The bytes of the lines of <see cref="Console.In"/>.</summary>
sealed class HostInputStream : OneWayStream
{
	byte[] line = [];
	int position;

	public override bool CanRead => true;
	public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

	public override int Read(Span<byte> buffer)
	{
		if (buffer.Length == 0)
			return 0;
		if (position == line.Length) {
			if (Console.In.ReadLine() is not { } text)
				return 0;
			line = Encoding.UTF8.GetBytes(text + "\n");
			position = 0;
		}
		int count = Math.Min(buffer.Length, line.Length - position);
		line.AsSpan(position, count).CopyTo(buffer);
		position += count;
		return count;
	}
}

abstract class OneWayStream : Stream
{
	public override bool CanRead => false;
	public override bool CanWrite => false;
	public override bool CanSeek => false;
	public override long Length => throw new NotSupportedException();
	public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
	public override void Flush() { }
	public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
	public override void SetLength(long value) => throw new NotSupportedException();
}
