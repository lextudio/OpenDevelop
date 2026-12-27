using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using OpenDevelop.Launchers.Ide;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// How a program in the program process waits for the debugger, which is in the IDE's process. The program connects before it is loaded, and sends the
/// process and the address of the runtime there. A byte lets it go on. When it has ended, its process stays until the debugger has let go of it.
/// </summary>
static class DebugChannel
{
	/// <summary>The environment variable with the path of the IDE's socket.</summary>
	public const string Variable = "OD_DEBUG_SOCKET";

	const int SetDumpable = 4;
	static readonly TimeSpan longestEnd = TimeSpan.FromSeconds(3);
	static Socket? debugger;

	/// <summary>Whether this is the process of a program that is debugged.</summary>
	public static bool IsInUse => debugger != null;

	/// <summary>In the program process: waits for the debugger if there is one.</summary>
	public static void WaitForDebugger(IReadOnlyDictionary<string, string> environment)
	{
		if (!environment.TryGetValue(Variable, out string? path))
			return;
		// Android hides a process from the others of its application, but the debugger reads the time of its start for the names of the pipes.
		prctl(SetDumpable, 1);
		debugger = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
		debugger.Connect(new UnixDomainSocketEndPoint(path));
		debugger.Send([.. BitConverter.GetBytes(Environment.ProcessId), .. BitConverter.GetBytes((long)GetRuntimeAddress())]);
		if (debugger.Receive(new byte[1]) == 0)
			throw new IOException("The debugger has ended.");
	}

	/// <summary>In the program process, after the exit code was sent.</summary>
	public static void WaitForDetach()
	{
		if (debugger == null)
			return;
		try {
			debugger.ReceiveTimeout = (int)longestEnd.TotalMilliseconds;
			debugger.Receive(new byte[1]);
		} catch (SocketException) {
			// The debugger is gone, or takes too long.
		}
	}

	static nint GetRuntimeAddress()
	{
		nint function = NativeLibrary.GetExport(NativeLibrary.Load("libcoreclr.so"), "coreclr_initialize");
		return dladdr(function, out var library) != 0 ? library.Address : throw new InvalidOperationException("The runtime's library was not found.");
	}

	[StructLayout(LayoutKind.Sequential)]
	struct LibraryOfAddress
	{
		public nint File, Address, SymbolName, SymbolAddress;
	}

	[DllImport("libc")]
	static extern int prctl(int option, nint value);

	[DllImport("libdl")]
	static extern int dladdr(nint address, out LibraryOfAddress library);

	/// <summary>The IDE's end, for one program.</summary>
	public sealed class Listener : IDisposable
	{
		static int count;
		readonly Socket listener;
		readonly TaskCompletionSource<WaitingProgram> program = new(TaskCreationOptions.RunContinuationsAsynchronously);
		Socket? connection;

		public string Path { get; }

		/// <summary>The program, once it waits.</summary>
		public Task<WaitingProgram> Program => program.Task;

		public Listener(string files)
		{
			Path = System.IO.Path.Combine(WorkerProtocol.SocketFolder(files), "debug" + Interlocked.Increment(ref count));
			listener = WorkerProtocol.Listen(Path);
			_ = AcceptAsync();
		}

		async Task AcceptAsync()
		{
			try {
				connection = await listener.AcceptAsync().ConfigureAwait(false);
				var data = new byte[12];
				await new NetworkStream(connection).ReadExactlyAsync(data).ConfigureAwait(false);
				program.TrySetResult(new(BitConverter.ToInt32(data), (nint)BitConverter.ToInt64(data, 4)));
			} catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException) {
				program.TrySetException(new IOException("The program did not start.", ex));
			}
		}

		/// <summary>The program ended before it could be debugged.</summary>
		public void Fail(int exitCode) => program.TrySetException(new IOException($"The program ended with code {exitCode} before it could be debugged."));

		public void Go() => connection!.Send([1]);

		public void Dispose()
		{
			listener.Dispose();
			connection?.Dispose();
			File.Delete(Path);
		}
	}

	/// <param name="RuntimeAddress">Where the runtime's library is in the program's process.</param>
	public sealed record WaitingProgram(int ProcessId, nint RuntimeAddress);
}
