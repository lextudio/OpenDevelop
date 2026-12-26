using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenDevelop.Launchers.Browser;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// A second .NET runtime in the IDE's process, for the programs of the user: a debugger stops all threads of a runtime, and iPadOS starts no
/// other process. It starts with the first program and stays, as a runtime cannot start twice. Its program is ../Programs/Host.cs.
/// </summary>
static unsafe class ProgramRuntime
{
	static readonly ConcurrentDictionary<int, Action<RunMessage, string>> programs = [];
	static readonly Lock starting = new();
	static string runtime = "", host = "", libraries = "";
	static nint library;
	static BinaryWriter? orders;

	/// <param name="bundle">The application's bundle. It has the runtime in "runtime" and its program in "programs".</param>
	public static void Prepare(string bundle)
	{
		runtime = Path.Combine(bundle, "runtime");
		host = Path.Combine(bundle, "programs", "OpenDevelop.iPad.Programs.dll");
		libraries = string.Join(':', [.. Directory.GetFiles(runtime, "*.dll"), .. Directory.GetFiles(Path.Combine(bundle, "ide"), "Mono.Cecil*.dll")]);
	}

	public static void Start(DotnetRun run, Action<RunMessage, string> receive)
	{
		lock (starting)
			orders ??= StartRuntime();
		programs[run.Id] = receive;
		Send(ProgramOrder.Start, run, writer => {
			writer.Write(run.Folder);
			WriteStrings(run.Arguments);
			WriteStrings(run.Environment);

			void WriteStrings(string[] strings)
			{
				writer.Write(strings.Length);
				foreach (string text in strings)
					writer.Write(text);
			}
		});
	}

	public static void Input(DotnetRun run, string? text) => Send(text == null ? ProgramOrder.EndOfInput : ProgramOrder.Input, run, writer => {
		if (text != null)
			writer.Write(text);
	});

	public static void Debug(DotnetRun run, string message) => Send(ProgramOrder.Debug, run, writer => writer.Write(message));

	public static void Kill(DotnetRun run)
	{
		if (programs.TryRemove(run.Id, out _))
			Send(ProgramOrder.Kill, run, _ => { });
	}

	static void Send(ProgramOrder order, DotnetRun run, Action<BinaryWriter> writeData)
	{
		if (orders is not { } writer)
			return;
		lock (writer) {
			writer.Write((byte)order);
			writer.Write(run.Id);
			writeData(writer);
			writer.Flush();
		}
	}

	static BinaryWriter StartRuntime()
	{
		int* toHost = stackalloc int[2], fromHost = stackalloc int[2];
		if (pipe(toHost) != 0 || pipe(fromHost) != 0)
			throw new IOException("The runtime for programs has no pipes.");
		library = NativeLibrary.Load(Path.Combine(runtime, "libcoreclr.dylib"));
		var started = new TaskCompletionSource();
		string[] arguments = [toHost[0].ToString(), fromHost[1].ToString()];
		// The thread belongs to the second runtime from then on: it is the one that waits for orders.
		new Thread(() => Run(arguments, started), 1 << 20) { IsBackground = true, Name = "programs" }.Start();
		started.Task.GetAwaiter().GetResult();
		var answers = new BinaryReader(new FileStream(new SafeFileHandle(fromHost[0], ownsHandle: true), FileAccess.Read));
		new Thread(() => Receive(answers)) { IsBackground = true, Name = "answers of programs" }.Start();
		return new BinaryWriter(new FileStream(new SafeFileHandle(toHost[1], ownsHandle: true), FileAccess.Write));
	}

	static void Run(string[] arguments, TaskCompletionSource started)
	{
		nint instance;
		uint domain, exitCode;
		try {
			nint* names = stackalloc nint[] { Utf8("TRUSTED_PLATFORM_ASSEMBLIES"), Utf8("NATIVE_DLL_SEARCH_DIRECTORIES"), Utf8("APP_CONTEXT_BASE_DIRECTORY") };
			nint* values = stackalloc nint[] { Utf8(libraries), Utf8(runtime + "/"), Utf8(Path.GetDirectoryName(host) + "/") };
			var initialize = (delegate* unmanaged<nint, nint, int, nint*, nint*, nint*, uint*, int>)NativeLibrary.GetExport(library, "coreclr_initialize");
			Marshal.ThrowExceptionForHR(initialize(Utf8(host), Utf8("programs"), 3, names, values, &instance, &domain));
			started.SetResult();
		} catch (Exception e) {
			started.SetException(e);
			return;
		}
		nint* argv = stackalloc nint[] { Utf8(arguments[0]), Utf8(arguments[1]) };
		var execute = (delegate* unmanaged<nint, uint, int, nint*, nint, uint*, int>)NativeLibrary.GetExport(library, "coreclr_execute_assembly");
		int result = execute(instance, domain, arguments.Length, argv, Utf8(host), &exitCode);
		Console.WriteLine($"[programs] the runtime for programs has ended: 0x{result:x}");
	}

	static void Receive(BinaryReader answers)
	{
		while (true) {
			int id = answers.ReadInt32();
			var kind = (RunMessage)answers.ReadInt32();
			string text = answers.ReadString();
			if (kind == RunMessage.Exit ? programs.TryRemove(id, out var receive) : programs.TryGetValue(id, out receive))
				receive(kind, text);
		}
	}

	// Never freed: the runtime keeps some of them.
	static nint Utf8(string text) => Marshal.StringToCoTaskMemUTF8(text);

	[DllImport("libSystem.dylib")]
	static extern int pipe(int* ends);
}
