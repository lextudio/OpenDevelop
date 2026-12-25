using System.IO;
using System.Net.Sockets;
using System.Text;

namespace OpenDevelop.Launchers.Ide;

/// <summary>
/// The channel between a `dotnet` program and what does its work: on Android a socket between the package's program (Native/dotnet.c) and
/// another process, on a platform without programs a stream within the process. The program sends its folder,
/// arguments and environment: a text is its length in bytes and its UTF-8 bytes, a list its count and its texts; numbers have 32 bits. The
/// answers are a kind, a number, and for output that many bytes. Closing the channel, as the end of the program does, cancels the work.
/// </summary>
sealed class WorkerProtocol : IDisposable
{
	internal const uint OutputKind = 1, ErrorKind = 2, ExitKind = 3;

	readonly Stream stream;
	readonly CancellationTokenSource gone = new();

	public string Folder { get; }
	public string[] Arguments { get; }
	public IReadOnlyDictionary<string, string> Environment { get; }
	public TextWriter Output { get; }
	public TextWriter Error { get; }

	/// <summary>Cancelled when the program has ended.</summary>
	public CancellationToken Gone => gone.Token;

	public WorkerProtocol(Socket client) : this(new NetworkStream(client, ownsSocket: true)) { }

	public WorkerProtocol(Stream client)
	{
		stream = client;
		var reader = new BinaryReader(stream);
		Folder = ReadText();
		Arguments = ReadList();
		Environment = ReadList().Select(line => line.Split('=', 2)).Where(pair => pair is [not "", _])
			.GroupBy(pair => pair[0]).ToDictionary(group => group.Key, group => group.First()[1]);
		Output = new Writer(this, OutputKind);
		Error = new Writer(this, ErrorKind);
		new Thread(WaitForEnd) { IsBackground = true }.Start();

		string ReadText() => Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
		string[] ReadList() => [.. Enumerable.Range(0, reader.ReadInt32()).Select(_ => ReadText())];
	}

	/// <summary>The program sends nothing more, so the read ends with it.</summary>
	void WaitForEnd()
	{
		try {
			while (stream.ReadByte() >= 0) {
			}
		} catch (Exception ex) when (ex is IOException or InvalidOperationException) {
			// The same: it is gone, or the answer was complete. A closed pipe within the process is an InvalidOperationException,
			// which ObjectDisposedException is too.
		}
		gone.Cancel();
	}

	public void SendExitCode(int code)
	{
		Output.Flush();
		Error.Flush();
		Send(ExitKind, (uint)code, []);
	}

	void Send(uint kind, uint value, byte[] data)
	{
		lock (stream) {
			try {
				stream.Write([.. BitConverter.GetBytes(kind), .. BitConverter.GetBytes(value), .. data]);
			} catch (Exception ex) when (ex is IOException or InvalidOperationException) {
				// The program has ended, and nobody reads it.
			}
		}
	}

	public void Dispose() => stream.Dispose();

	/// <summary>The path of a socket has at most 108 bytes, so the folder has a short name.</summary>
	public static string SocketFolder(string files) => Path.Combine(Path.GetDirectoryName(files)!, "t");

	public static Socket Listen(string path)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.Delete(path);
		var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		listener.Bind(new UnixDomainSocketEndPoint(path));
		listener.Listen(64);
		return listener;
	}

	/// <summary>Sends text line by line.</summary>
	sealed class Writer(WorkerProtocol protocol, uint kind) : TextWriter
	{
		readonly StringBuilder text = new();

		public override Encoding Encoding { get; } = new UTF8Encoding(false);

		public override void Write(char value)
		{
			lock (text) {
				text.Append(value);
				if (value == '\n')
					Flush();
			}
		}

		public override void Write(string? value)
		{
			lock (text) {
				text.Append(value);
				if (value?.Contains('\n') == true)
					Flush();
			}
		}

		public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

		public override void WriteLine(string? value) => Write(value + "\n");

		public override void Flush()
		{
			lock (text) {
				if (text.Length == 0)
					return;
				byte[] data = Encoding.GetBytes(text.ToString());
				text.Clear();
				protocol.Send(kind, (uint)data.Length, data);
			}
		}
	}
}
