#nullable enable
using System;
using System.IO;

using ICSharpCode.Core;
using ICSharpCode.Decompiler.DebugInfo;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.ILSpyX.PdbProvider;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The symbols of an assembly, for the names of its local variables, as ILSpy finds them.</summary>
	static class AssemblySymbols
	{
		/// <param name="pdbFile">The PDB the user selected; null for the one in or beside the assembly.</param>
		/// <returns>Null when there are none that belong to the module.</returns>
		internal static IDebugInfoProvider? Load(PEFile module, string? pdbFile)
		{
			try {
				return pdbFile != null ? DebugInfoUtils.FromFile(module, pdbFile) : DebugInfoUtils.LoadSymbols(module);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException) {
				LoggingService.Warn("Could not read the symbols of " + module.FileName, ex);
				return null;
			}
		}
	}
}
