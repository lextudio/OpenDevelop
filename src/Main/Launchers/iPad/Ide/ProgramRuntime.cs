using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ICorDebugSharp;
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
	static string frameworks = "", host = "", libraries = "", nativeLibraries = "";
	static nint library, debugger;
	static BinaryWriter? orders;

	/// <param name="bundle">The application's bundle. It has the runtime and its core library in "Frameworks", the other libraries in "runtime" and its program in "programs".</param>
	public static void Prepare(string bundle)
	{
		frameworks = Path.Combine(bundle, "Frameworks");
		host = Path.Combine(bundle, "programs", "OpenDevelop.iPad.Programs.dll");
		libraries = string.Join(':', [Path.Combine(frameworks, "ProgramRuntime.framework", "System.Private.CoreLib.dll"), .. Directory.GetFiles(Path.Combine(bundle, "runtime"), "*.dll", SearchOption.AllDirectories),
			.. Directory.GetFiles(Path.Combine(bundle, "ide"), "Mono.Cecil*.dll")]);
		// Both runtimes use the same ones.
		nativeLibraries = string.Join(':', Directory.GetDirectories(frameworks, "libSystem.*.framework").Select(folder => folder + "/"));
	}

	/// <summary>The App Store takes a library only as a framework.</summary>
	static string GetLibrary(string name) => Path.Combine(frameworks, name + ".framework", name);

	static void EnsureStarted()
	{
		lock (starting)
			orders ??= StartRuntime();
	}

	/// <summary>The debugging interface of the runtime. It is new for each session.</summary>
	public static ICorDebug CreateCorDebug()
	{
		EnsureStarted();
		lock (starting) {
			if (debugger == 0) {
				debugger = NativeLibrary.Load(GetLibrary("libmscordbi"));
				// What the system does on Windows. It starts the library's own layer for the system.
				if (((delegate* unmanaged<nint, uint, nint, int>)NativeLibrary.GetExport(debugger, "DllMain"))(0, 1, 0) == 0)
					throw new InvalidOperationException("The debugging library of the runtime does not start.");
			}
		}
		nint created;
		fixed (char* dataAccess = GetLibrary("libmscordaccore"))
			Marshal.ThrowExceptionForHR(((delegate* unmanaged<int, uint, nint, char*, nint, nint*, int>)NativeLibrary.GetExport(debugger, "CoreCLRCreateCordbObject3"))
				(3, (uint)Environment.ProcessId, 0, dataAccess, LoadedLibrary.GetAddress(NativeLibrary.GetExport(library, "coreclr_initialize")), &created));
		return ComInterfaceMarshaller<ICorDebug>.ConvertToManaged((void*)created)!;
	}

	public static void Start(DotnetRun run, Action<RunMessage, string> receive)
	{
		EnsureStarted();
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

	public static void Kill(DotnetRun run)
	{
		if (programs.TryRemove(run.Id, out _)) {
			Send(ProgramOrder.Kill, run, _ => { });
			ProgramWindows.Close(run.Id);
		}
	}

	public static bool IsRunning(int id) => programs.ContainsKey(id);

	/// <param name="messages">With line breaks between them, see ../Windows/Surface.cs.</param>
	public static void SendToWindow(int id, string messages) => Send(ProgramOrder.Window, id, writer => writer.Write(messages));

	static void Send(ProgramOrder order, DotnetRun run, Action<BinaryWriter> writeData) => Send(order, run.Id, writeData);

	static void Send(ProgramOrder order, int id, Action<BinaryWriter> writeData)
	{
		if (orders is not { } writer)
			return;
		lock (writer) {
			writer.Write((byte)order);
			writer.Write(id);
			writeData(writer);
			writer.Flush();
		}
	}

	static BinaryWriter StartRuntime()
	{
		int* toHost = stackalloc int[2], fromHost = stackalloc int[2];
		if (pipe(toHost) != 0 || pipe(fromHost) != 0)
			throw new IOException("The runtime for programs has no pipes.");
		library = NativeLibrary.Load(GetLibrary("ProgramRuntime"));
		var started = new TaskCompletionSource();
		string[] arguments = [toHost[0].ToString(), fromHost[1].ToString()];
		// The thread belongs to the second runtime from then on: it is the one that waits for orders.
		new Thread(() => Run(arguments, started), 1 << 20) { IsBackground = true, Name = "programs" }.Start();
		started.Task.GetAwaiter().GetResult();
		var answers = new BinaryReader(new FileStream(new SafeFileHandle(fromHost[0], ownsHandle: true), FileAccess.Read));
		Worker.Start();
		new Thread(() => Receive(answers)) { IsBackground = true, Name = "answers of programs" }.Start();
		return new BinaryWriter(new FileStream(new SafeFileHandle(toHost[1], ownsHandle: true), FileAccess.Write));
	}

	static void Run(string[] arguments, TaskCompletionSource started)
	{
		nint instance;
		uint domain, exitCode;
		try {
			nint* names = stackalloc nint[] { Utf8("TRUSTED_PLATFORM_ASSEMBLIES"), Utf8("NATIVE_DLL_SEARCH_DIRECTORIES"), Utf8("APP_CONTEXT_BASE_DIRECTORY"), Utf8("HOST_RUNTIME_CONTRACT") };
			nint* values = stackalloc nint[] { Utf8(libraries), Utf8(nativeLibraries), Utf8(Path.GetDirectoryName(host) + "/"), Utf8(CompiledCode.CreateContract(GetLibrary)) };
			var initialize = (delegate* unmanaged<nint, nint, int, nint*, nint*, nint*, uint*, int>)NativeLibrary.GetExport(library, "coreclr_initialize");
			Marshal.ThrowExceptionForHR(initialize(Utf8(host), Utf8("programs"), 4, names, values, &instance, &domain));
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
		while (true)
			Worker.Send(answers.ReadInt32(), (RunMessage)answers.ReadInt32(), answers.ReadString());
	}

	/// <summary>From the <see cref="Worker"/>, one at a time.</summary>
	public static void Receive(int id, RunMessage kind, string text)
	{
		if (kind == RunMessage.Window) {
			// The Worker joins messages that come at the same time.
			foreach (string message in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
				ProgramWindows.Receive(id, message);
			return;
		}
		if (kind == RunMessage.Exit)
			ProgramWindows.Close(id);
		if (kind == RunMessage.Exit ? programs.TryRemove(id, out var receive) : programs.TryGetValue(id, out receive))
			receive(kind, text);
	}

	// Never freed: the runtime keeps some of them.
	static nint Utf8(string text) => Marshal.StringToCoTaskMemUTF8(text);

	[DllImport("libSystem.dylib")]
	static extern int pipe(int* ends);
}
