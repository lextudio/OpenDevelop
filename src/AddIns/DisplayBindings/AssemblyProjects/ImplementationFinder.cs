#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Documentation;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// From a symbol as the compiler sees it to the assembly with its code. A project mostly references assemblies without any (ref/), and the type
	/// may live in another one that the runtime's assembly of that name only points to: System.Console is in System.Console.dll, but
	/// System.String of System.Runtime.dll in System.Private.CoreLib.dll.
	/// </summary>
	public static class ImplementationFinder
	{
		/// <summary>An assembly file and the token of a type or member in it.</summary>
		public sealed record Implementation(string AssemblyFile, int MetadataToken);

		/// <param name="assemblyFile">The assembly the project references.</param>
		/// <param name="documentationId">The symbol as documentation files name it, such as M:System.Console.WriteLine(System.String).</param>
		/// <param name="dotNetRoots">The .NET installations whose runtimes have the code of reference assemblies that come from NuGet.</param>
		/// <returns>Null when the symbol is nowhere to be found. The type of a member that is missing is returned instead of it.</returns>
		public static Implementation? Find(string assemblyFile, string documentationId, params IEnumerable<string> dotNetRoots)
		{
			string? file = WithCode(assemblyFile, dotNetRoots);
			// Forwarders may point to each other in a damaged or hostile assembly.
			for (int step = 0; file != null && step < 10; step++) {
				using var module = Open(file);
				if (module == null)
					return null;
				if (FindIn(module, documentationId) is { IsNil: false } handle)
					return new Implementation(file, MetadataTokens.GetToken(handle));
				file = ForwardedTo(module, documentationId) is { } name ? ModuleFile.Resolver(file, module).FindAssemblyFile(name) : null;
			}
			return null;
		}

		static EntityHandle FindIn(PEFile module, string documentationId)
		{
			try {
				var handle = Defined(documentationId);
				return handle.IsNil && TypeOf(documentationId) is { } type ? Defined("T:" + type) : handle;
			} catch (Exception ex) when (ex is ReflectionNameParseException or BadImageFormatException or ArgumentException) {
				return default;
			}

			// The decompiler also finds a type that is only forwarded; its code is elsewhere.
			EntityHandle Defined(string id)
			{
				var handle = IdStringProvider.FindEntity(id, new MetadataFile[] { module }).Handle;
				return handle.Kind is HandleKind.ExportedType or HandleKind.TypeReference ? default : handle;
			}
		}

		/// <summary>The type of a member's id, or the type itself.</summary>
		static string? TypeOf(string documentationId)
		{
			if (documentationId.Length < 3 || documentationId[1] != ':')
				return null;
			if (documentationId[0] == 'T')
				return documentationId[2..];
			int parameters = documentationId.IndexOf('(');
			int dot = documentationId.LastIndexOf('.', (parameters < 0 ? documentationId.Length : parameters) - 1);
			return dot > 2 ? documentationId[2..dot] : null;
		}

		static ICSharpCode.Decompiler.Metadata.AssemblyReference? ForwardedTo(PEFile module, string documentationId)
		{
			var metadata = module.Metadata;
			string? type = TypeOf(documentationId);
			if (type == null)
				return null;
			foreach (var handle in metadata.ExportedTypes) {
				var exported = metadata.GetExportedType(handle);
				if (!exported.IsForwarder || exported.Implementation.Kind != HandleKind.AssemblyReference)
					continue;
				string name = metadata.GetString(exported.Name), space = metadata.GetString(exported.Namespace);
				string full = space.Length == 0 ? name : space + "." + name;
				// A nested type is forwarded with the one around it.
				if (type == full || type.StartsWith(full, StringComparison.Ordinal) && type[full.Length] == '.')
					return new ICSharpCode.Decompiler.Metadata.AssemblyReference(module, (AssemblyReferenceHandle)exported.Implementation);
			}
			return null;
		}

		static PEFile? Open(string file)
		{
			try {
				return ModuleFile.Open(file);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or MetadataFileNotSupportedException or InvalidOperationException) {
				return null;
			}
		}

		/// <summary>The file itself, or for a reference assembly the one with the same name that runs; null when there is none on this machine.</summary>
		static string? WithCode(string assemblyFile, IEnumerable<string> dotNetRoots)
		{
			using (var module = Open(assemblyFile)) {
				if (module == null)
					return null;
				if (!IsReferenceAssembly(module.Metadata))
					return assemblyFile;
				if (InSharedFramework(assemblyFile, dotNetRoots) is { } shared)
					return shared;
				if (InPackage(assemblyFile) is { } library)
					return library;
				// Whatever the resolver knows: the .NET on the PATH and .NET Framework.
				var name = module.Metadata.GetAssemblyDefinition().GetAssemblyName();
				string? found = ModuleFile.Resolver(assemblyFile, module).FindAssemblyFile(AssemblyNameReference.Parse(name.FullName));
				if (found == null || PathEquals(found, assemblyFile))
					return null;
				using var other = Open(found);
				return other != null && !IsReferenceAssembly(other.Metadata) ? found : null;
			}
		}

		static bool IsReferenceAssembly(MetadataReader metadata) => metadata.IsAssembly && metadata.GetAssemblyDefinition().GetCustomAttributes().Any(handle => {
			var constructor = metadata.GetCustomAttribute(handle).Constructor;
			var type = constructor.Kind == HandleKind.MemberReference ? metadata.GetMemberReference((MemberReferenceHandle)constructor).Parent
				: constructor.Kind == HandleKind.MethodDefinition ? metadata.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType() : default(EntityHandle);
			return type.Kind switch {
				HandleKind.TypeReference => metadata.StringComparer.Equals(metadata.GetTypeReference((TypeReferenceHandle)type).Name, "ReferenceAssemblyAttribute"),
				HandleKind.TypeDefinition => metadata.StringComparer.Equals(metadata.GetTypeDefinition((TypeDefinitionHandle)type).Name, "ReferenceAssemblyAttribute"),
				_ => false,
			};
		});

		/// <summary>
		/// dotnet/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/X.dll runs as dotnet/shared/Microsoft.NETCore.App/11.0.1/X.dll. The newest
		/// runtime of the same major and minor version is taken, as the host does. For an older framework than its own the SDK takes the reference
		/// assemblies from NuGet: .nuget/packages/microsoft.netcore.app.ref/10.0.15/ref/net10.0/X.dll, which no runtime is beside. Without a
		/// runtime of that version the next newer one shows the code.
		/// </summary>
		static string? InSharedFramework(string file, IEnumerable<string> dotNetRoots)
		{
			// .../<pack>.Ref/<version>/ref/<framework>/<file>
			var version = Directory.GetParent(file)?.Parent?.Parent;
			var pack = version?.Parent;
			if (pack?.Name.EndsWith(".Ref", StringComparison.OrdinalIgnoreCase) != true || ParseVersion(version!.Name) is not { } wanted)
				return null;
			if (pack.Parent is { Name: "packs", Parent: { } root })
				dotNetRoots = [root.FullName];
			return dotNetRoots.Select(path => new DirectoryInfo(Path.Combine(path, "shared"))).Where(shared => shared.Exists)
				// The names of packages are in lower case.
				.SelectMany(shared => shared.EnumerateDirectories()).Where(framework => framework.Name.Equals(pack.Name[..^4], StringComparison.OrdinalIgnoreCase))
				.SelectMany(framework => framework.EnumerateDirectories()).Select(folder => (folder, version: ParseVersion(folder.Name)))
				.Where(item => item.version is { } v && (v.Major, v.Minor).CompareTo((wanted.Major, wanted.Minor)) >= 0)
				.OrderBy(item => (item.version!.Major, item.version.Minor)).ThenByDescending(item => item.version)
				.Select(item => Path.Combine(item.folder.FullName, Path.GetFileName(file))).FirstOrDefault(File.Exists);
		}

		static Version? ParseVersion(string text) => Version.TryParse(text.Split('-')[0], out var version) ? version : null;

		/// <summary>package/version/ref/framework/X.dll has its code in lib/ of the same framework, or of another one of that package.</summary>
		static string? InPackage(string file)
		{
			var framework = Directory.GetParent(file);
			if (framework?.Parent is not { Name: "ref", Parent: { } package })
				return null;
			var library = new DirectoryInfo(Path.Combine(package.FullName, "lib"));
			if (!library.Exists)
				return null;
			return library.EnumerateDirectories().OrderByDescending(folder => string.Equals(folder.Name, framework.Name, StringComparison.OrdinalIgnoreCase))
				.ThenByDescending(folder => folder.Name, StringComparer.OrdinalIgnoreCase)
				.Select(folder => Path.Combine(folder.FullName, Path.GetFileName(file))).FirstOrDefault(File.Exists);
		}

		static bool PathEquals(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
	}
}
