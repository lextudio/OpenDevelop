using System.IO;
using System.Runtime.InteropServices;

namespace OpenDevelop.Launchers.iPad.Ide;

/// <summary>
/// The code of the second runtime's libraries, which build.ps1 compiles ahead into a framework. The runtime of the application gets its own from the
/// iOS SDK in the same way: its host tells it where the code is.
/// </summary>
static unsafe class CompiledCode
{
	const string Library = "ProgramCode";

	static NativeCode code;

	/// <summary>The value of the runtime's property HOST_RUNTIME_CONTRACT.</summary>
	/// <param name="getLibrary">The file of a framework.</param>
	public static string CreateContract(Func<string, string> getLibrary)
	{
		nint header = NativeLibrary.GetExport(NativeLibrary.Load(getLibrary(Library)), "RTR_HEADER_" + Library);
		nint image = LoadedLibrary.GetAddress(header);
		code = new NativeCode { Size = sizeof(NativeCode), Header = header, ImageSize = GetSize((byte*)image), Image = image };
		// Never freed: the runtime keeps it.
		var contract = (HostContract*)NativeMemory.AllocZeroed((nuint)sizeof(HostContract));
		contract->Size = sizeof(HostContract);
		contract->GetNativeCode = &GetNativeCode;
		return $"0x{(nint)contract:x}";
	}

	/// <summary>From the start of a Mach-O image to the end of its last segment.</summary>
	static nint GetSize(byte* image)
	{
		const int headerSize = 32, commandCount = 16, segment = 0x19, address = 24, length = 32;
		nint size = 0;
		byte* command = image + headerSize;
		for (int i = *(int*)(image + commandCount); i > 0; i--) {
			if (*(int*)command == segment)
				size = Math.Max(size, *(nint*)(command + address) + *(nint*)(command + length));
			command += *(int*)(command + sizeof(int));
		}
		return size;
	}

	[UnmanagedCallersOnly]
	static byte GetNativeCode(CodeRequest* request, NativeCode* answer)
	{
		if (Marshal.PtrToStringUTF8(request->Owner) != Library + ".r2r.dylib")
			return 0;
		*answer = code;
		return 1;
	}

	// From .NET's src/native/corehost/host_runtime_contract.h, as far as it is used here.

	[StructLayout(LayoutKind.Sequential)]
	struct HostContract
	{
		public nint Size, Context, GetProperty, ProbeBundle, OverridePInvoke, ProbeAssembly;
		public delegate* unmanaged<CodeRequest*, NativeCode*, byte> GetNativeCode;
		public nint GetAssemblyNames, ResolveAssembly;
	}

	[StructLayout(LayoutKind.Sequential)]
	struct CodeRequest
	{
		public nint Size, AssemblyPath, Owner;
	}

	[StructLayout(LayoutKind.Sequential)]
	struct NativeCode
	{
		public nint Size, Header, ImageSize, Image;
	}
}
