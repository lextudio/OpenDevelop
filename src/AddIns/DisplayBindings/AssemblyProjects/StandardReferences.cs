#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

using ICSharpCode.Core;
using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// What a .NET Standard library was compiled against. The decompiler looks in the .NET that is installed, whose members are not quite the same:
	/// Volatile.Read has an "in" parameter there and a "ref" one in .NET Standard, and code written for the one does not compile for the other. The
	/// SDK (2.1) and the NuGet cache (2.0) have the reference assemblies. Nothing is downloaded.
	/// </summary>
	static class StandardReferences
	{
		/// <summary>
		/// The folders with the assemblies of .NET Standard and of the packages the library uses, such as System.Memory. All or nothing: a package that is
		/// only found as a part of the installed .NET forwards its types to assemblies .NET Standard has too, but without these types. Empty then, and
		/// for a library of another framework.
		/// </summary>
		/// <param name="targetFramework">The one the user set; null for the one the assembly names.</param>
		internal static IReadOnlyList<string> Folders(string assemblyFile, PEFile module, string? targetFramework)
		{
			// Open until the end: a reference reads its name from its module when it is asked for it.
			var opened = new List<PEFile>();
			try {
				if (Version(targetFramework ?? module.DetectTargetFrameworkId()) is not { Major: 2 } version || ReferenceFolder(version) is not { } standard)
					return [];
				var folders = new List<string> { standard };
				var installed = ModuleFile.Resolver(assemblyFile, module, targetFramework);
				var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var pending = new Queue<IAssemblyReference>(module.AssemblyReferences);
				while (pending.TryDequeue(out var reference)) {
					if (!seen.Add(reference.Name) || File.Exists(Path.Combine(standard, reference.Name + ".dll")))
						continue;
					string? file = installed.FindAssemblyFile(reference);
					// The types of Microsoft.Bcl.AsyncInterfaces and its like are in the installed .NET, but in no assembly of that name.
					if (file == null && !reference.Name.StartsWith("Microsoft.Bcl.", StringComparison.OrdinalIgnoreCase))
						continue;
					if (file == null || ProjectReferences.IsInRuntime(file)) {
						if (InPackage(reference, version) is not { } library)
							return [];
						folders.Add(Path.GetDirectoryName(file = library)!);
					}
					var used = ModuleFile.Open(file);
					opened.Add(used);
					foreach (var next in used.AssemblyReferences)
						pending.Enqueue(next);
				}
				return folders;
			} catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or MetadataFileNotSupportedException) {
				LoggingService.Warn("The references of " + assemblyFile + " for .NET Standard were not found", e);
				return [];
			} finally {
				opened.ForEach(used => used.Dispose());
			}
		}

		static Version? Version(string? frameworkId)
		{
			try {
				return string.IsNullOrEmpty(frameworkId) || new FrameworkName(frameworkId) is not { Identifier: ".NETStandard" } name ? null : name.Version;
			} catch (ArgumentException) {
				return null;
			}
		}

		/// <summary>The folder with netstandard.dll and the assemblies that forward to it.</summary>
		static string? ReferenceFolder(Version version)
		{
			string framework = "netstandard" + version.ToString(2);
			var candidates = Versions(PackageCache, "netstandard.library").Select(folder => Path.Combine(folder, "build", framework, "ref"))
				.Concat(Versions(PackageCache, "netstandard.library.ref").Select(folder => Path.Combine(folder, "ref", framework)));
			// The .NET in which the decompiler looks too.
			if (DotNetCorePathFinder.FindDotNetExeDirectory() is { Length: > 0 } dotnet)
				candidates = Versions(Path.Combine(dotnet, "packs"), "NETStandard.Library.Ref").Select(folder => Path.Combine(folder, "ref", framework)).Concat(candidates);
			return candidates.LastOrDefault(folder => File.Exists(Path.Combine(folder, "netstandard.dll")));
		}

		/// <summary>The assembly in the package of its name: of the lowest version that has what is referenced, as NuGet chooses it.</summary>
		static string? InPackage(IAssemblyReference reference, Version standard)
			// The name is from an assembly of anybody, and becomes that of a folder.
			=> !Regex.IsMatch(reference.Name, @"^[A-Za-z0-9_][A-Za-z0-9_.\-]*\z") ? null
				: Versions(PackageCache, reference.Name.ToLowerInvariant()).Select(folder => InLibrary(folder, reference.Name + ".dll", standard)).OfType<string>()
					.FirstOrDefault(file => AssemblyName.GetAssemblyName(file).Version >= (reference.Version ?? new Version()));

		static string? InLibrary(string packageFolder, string fileName, Version standard)
		{
			var library = new DirectoryInfo(Path.Combine(packageFolder, "lib"));
			return !library.Exists ? null : library.EnumerateDirectories("netstandard*")
				.Select(folder => (folder, version: System.Version.TryParse(folder.Name["netstandard".Length..], out var version) ? version : null))
				.Where(item => item.version != null && item.version <= standard).OrderByDescending(item => item.version)
				.Select(item => Path.Combine(item.folder.FullName, fileName)).FirstOrDefault(File.Exists);
		}

		/// <summary>The folders of a package's versions, the lowest first; without the pre-releases.</summary>
		static IEnumerable<string> Versions(string root, string package)
		{
			var folder = new DirectoryInfo(Path.Combine(root, package));
			return !folder.Exists ? [] : folder.EnumerateDirectories().Where(version => System.Version.TryParse(version.Name, out _))
				.OrderBy(version => System.Version.Parse(version.Name)).Select(version => version.FullName);
		}

		static string PackageCache => Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder ? folder
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
	}
}
