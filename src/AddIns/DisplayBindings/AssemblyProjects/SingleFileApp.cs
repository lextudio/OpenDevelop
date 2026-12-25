#nullable enable
using System;
using System.IO;
using System.IO.MemoryMappedFiles;

using ICSharpCode.Decompiler;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>A program published as a single file, with its assemblies inside. It has no C# files here: its project shows ILSpy's nodes for what is in it.</summary>
	static class SingleFileApp
	{
		/// <summary>Reads the whole file: for one that the user opens, not for every file that is looked at.</summary>
		internal static bool IsBundle(string fileName)
		{
			try {
				using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
				if (stream.Length == 0)
					return false; // cannot be mapped
				using var file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
				using var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
				return SingleFileBundle.IsBundle(view, out _);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return false;
			}
		}
	}
}
