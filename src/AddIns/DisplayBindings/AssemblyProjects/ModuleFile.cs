#nullable enable
using System.IO;
using System.Reflection.PortableExecutable;

using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	static class ModuleFile
	{
		/// <summary>
		/// Opens an assembly. PEFile's own constructor for a path leaves the file open when it is damaged or a native library, and on Windows nobody could
		/// delete or build it again until the garbage collector had run.
		/// </summary>
		internal static PEFile Open(string fileName)
		{
			var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read);
			PEReader? reader = null;
			try {
				reader = new PEReader(stream);
				return new PEFile(fileName, reader);
			} catch {
				// The reader first: it can have mapped the file.
				reader?.Dispose();
				stream.Dispose();
				throw;
			}
		}
	}
}
