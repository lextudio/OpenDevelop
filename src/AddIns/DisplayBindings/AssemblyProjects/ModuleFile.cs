#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	static class ModuleFile
	{
		/// <summary>
		/// Reads an assembly into memory. The file is free again at once, so that it can be built while it is open here. Read from the file, it could also
		/// change under the decompiler where the system lets others write to it.
		/// </summary>
		internal static PEFile Open(string fileName) => Open(fileName, hash: null);

		/// <param name="contentHash">SHA-256 of what was read: the file may be another one by now.</param>
		internal static PEFile Open(string fileName, out byte[] contentHash)
		{
			var hash = new byte[SHA256.HashSizeInBytes];
			contentHash = hash;
			return Open(fileName, hash);
		}

		static PEFile Open(string fileName, byte[]? hash)
		{
			using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			if (hash != null) {
				SHA256.HashData(stream, hash);
				stream.Position = 0;
			}
			var reader = new PEReader(stream, PEStreamOptions.PrefetchEntireImage);
			try {
				return new PEFile(fileName, reader);
			} catch {
				reader.Dispose();
				throw;
			}
		}

		/// <summary>Finds what an assembly references. Of those files it reads the metadata, also into memory: the decompiler keeps them until it is done.</summary>
		internal static UniversalAssemblyResolver Resolver(string assemblyFile, PEFile module) => Resolver(assemblyFile, module, TargetFrameworks.Selected(assemblyFile));

		/// <param name="targetFramework">The one the user set; null for the one the assembly names.</param>
		internal static UniversalAssemblyResolver Resolver(string assemblyFile, PEFile module, string? targetFramework)
			=> new(assemblyFile, throwOnError: false, targetFramework ?? module.DetectTargetFrameworkId(), streamOptions: PEStreamOptions.PrefetchMetadata);

		/// <summary>The same for code that is to be compiled again: it looks in <paramref name="standardFolders"/> first, see <see cref="StandardReferences"/>. These assemblies have no code in them.</summary>
		internal static UniversalAssemblyResolver ResolverForCode(string assemblyFile, PEFile module, string? targetFramework, IReadOnlyList<string> standardFolders)
		{
			var resolver = Resolver(assemblyFile, module, targetFramework);
			foreach (string folder in standardFolders)
				resolver.AddSearchDirectory(folder);
			return resolver;
		}
	}
}
