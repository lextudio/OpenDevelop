using System.Runtime.InteropServices;

namespace OpenDevelop.Launchers.iPad.Ide;

static class LoadedLibrary
{
	/// <summary>Where the library that has the symbol was loaded.</summary>
	public static nint GetAddress(nint symbol)
		=> dladdr(symbol, out SymbolPlace place) != 0 ? place.LibraryAddress : throw new InvalidOperationException("The system does not know the library.");

	[DllImport("libSystem.dylib")]
	static extern int dladdr(nint address, out SymbolPlace place);

	[StructLayout(LayoutKind.Sequential)]
	struct SymbolPlace
	{
		public nint LibraryName, LibraryAddress, SymbolName, SymbolAddress;
	}
}
