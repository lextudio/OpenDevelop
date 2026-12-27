using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using ICorDebugSharp;

namespace OpenDevelop.Launchers.Android.Ide;

/// <summary>
/// .NET's debugging library, for the runtime of the program process. SharpDbg finds a runtime through dbgshim, which is not made for Android; the
/// library itself reaches a runtime in another process of the application through pipes in the folder for temporary files.
/// </summary>
static unsafe class ProgramDebugger
{
	static readonly Lock loading = new();
	static nint library;

	/// <param name="folder">The folder with links to the debugging libraries.</param>
	public static ICorDebug Create(string folder, DebugChannel.WaitingProgram program)
	{
		lock (loading) {
			if (library == 0) {
				nint loaded = NativeLibrary.Load(Path.Combine(folder, "libmscordbi.so"));
				// What the system does on Windows. It starts the library's own layer for the system.
				if (((delegate* unmanaged<nint, uint, nint, int>)NativeLibrary.GetExport(loaded, "DllMain"))(0, 1, 0) == 0)
					throw new InvalidOperationException("The debugging library of .NET does not start.");
				library = loaded;
			}
		}
		nint created;
		fixed (char* dataAccess = Path.Combine(folder, "libmscordaccore.so"))
			Marshal.ThrowExceptionForHR(((delegate* unmanaged<int, uint, nint, char*, nint, nint*, int>)NativeLibrary.GetExport(library, "CoreCLRCreateCordbObject3"))
				(3, (uint)program.ProcessId, 0, dataAccess, program.RuntimeAddress, &created));
		return new OfProcess(ComInterfaceMarshaller<ICorDebug>.ConvertToManaged((void*)created)!, (uint)program.ProcessId);
	}

	/// <summary>SharpDbg takes a program that its host runs for one of the host's own process, and asks to debug that.</summary>
	sealed class OfProcess(ICorDebug debugger, uint processId) : ICorDebug
	{
		public int TryDebugActiveProcess(uint id, bool win32Attach, out ICorDebugProcess process) => debugger.TryDebugActiveProcess(processId, win32Attach, out process);
		public int TryInitialize() => debugger.TryInitialize();
		public int TryTerminate() => debugger.TryTerminate();
		public int TrySetManagedHandler(ICorDebugManagedCallback callback) => debugger.TrySetManagedHandler(callback);
		public int TrySetUnmanagedHandler(ICorDebugUnmanagedCallback callback) => debugger.TrySetUnmanagedHandler(callback);
		public int TryEnumerateProcesses(out ICorDebugProcessEnum processes) => debugger.TryEnumerateProcesses(out processes);
		public int TryGetProcess(uint id, out ICorDebugProcess process) => debugger.TryGetProcess(processId, out process);
		public int TryCanLaunchOrAttach(uint id, bool win32DebuggingEnabled) => debugger.TryCanLaunchOrAttach(processId, win32DebuggingEnabled);
		public int TryCreateProcess(string application, string commandLine, nint processAttributes, nint threadAttributes, bool inheritHandles, uint creationFlags, nint environment,
			string folder, nint startupInfo, nint processInformation, CorDebugCreateProcessFlags flags, out ICorDebugProcess process) => throw new NotSupportedException();
	}
}
