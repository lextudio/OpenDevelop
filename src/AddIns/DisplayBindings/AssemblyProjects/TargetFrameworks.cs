#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The target frameworks the user set for assemblies that name none or a wrong one, for this session. The references of an assembly are looked for
	/// in the framework it targets, and what is not found makes the code worse.
	/// </summary>
	static class TargetFrameworks
	{
		static readonly ConcurrentDictionary<string, string> selected = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The name, as in <c>.NETCoreApp,Version=v8.0</c>, or null when the assembly's own holds.</summary>
		internal static string? Selected(string assemblyFile) => selected.GetValueOrDefault(Path.GetFullPath(assemblyFile));

		/// <param name="frameworkName">Null for the assembly's own.</param>
		internal static void Select(string assemblyFile, string? frameworkName)
		{
			assemblyFile = Path.GetFullPath(assemblyFile);
			if (frameworkName == null)
				selected.TryRemove(assemblyFile, out _);
			else
				selected[assemblyFile] = frameworkName;
		}

		/// <summary>Selects the framework and decompiles the open assembly again with it.</summary>
		internal static Task SelectAndReopenAsync(string assemblyFile, string? frameworkName)
		{
			Select(assemblyFile, frameworkName);
			return OpenAssemblies.OpenAsync(assemblyFile);
		}

		/// <summary>The framework the assembly names, or an empty string.</summary>
		internal static string Detect(string assemblyFile)
		{
			using var module = ModuleFile.Open(assemblyFile);
			return module.DetectTargetFrameworkId();
		}
	}
}
