#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using ICSharpCode.Decompiler.Metadata;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The references of a saved project. The decompiler finds what a .NET Standard or .NET Framework library references in the .NET on this machine, if nowhere
	/// else, and names those files in the project. They are for another framework: the project gets the packages with these assemblies instead.
	/// </summary>
	static class ProjectReferences
	{
		/// <summary>
		/// Packages .NET has taken over since, whose versions once had nothing to do with those of their assemblies: the last version of that time. A later
		/// assembly has the version of its package.
		/// </summary>
		static readonly Dictionary<string, string> oldPackages = new(StringComparer.OrdinalIgnoreCase) {
			["Microsoft.Win32.Registry"] = "4.7.0",
			["System.Buffers"] = "4.5.1",
			["System.Collections.Immutable"] = "1.7.1",
			["System.Configuration.ConfigurationManager"] = "4.7.0",
			["System.Diagnostics.DiagnosticSource"] = "4.7.1",
			["System.Drawing.Common"] = "4.7.3",
			["System.IO.Pipelines"] = "4.7.4",
			["System.Memory"] = "4.5.5",
			["System.Numerics.Vectors"] = "4.5.0",
			["System.Reflection.DispatchProxy"] = "4.7.1",
			["System.Reflection.Emit"] = "4.7.0",
			["System.Reflection.Emit.ILGeneration"] = "4.7.0",
			["System.Reflection.Emit.Lightweight"] = "4.7.0",
			["System.Reflection.Metadata"] = "1.8.1",
			["System.Runtime.CompilerServices.Unsafe"] = "4.7.1",
			["System.Security.AccessControl"] = "4.7.0",
			["System.Security.Cryptography.ProtectedData"] = "4.7.0",
			["System.Security.Principal.Windows"] = "4.7.0",
			["System.Text.Encoding.CodePages"] = "4.7.1",
			["System.Text.Encodings.Web"] = "4.7.2",
			["System.Text.Json"] = "4.7.2",
			["System.Threading.Channels"] = "4.7.1",
			["System.Threading.Tasks.Extensions"] = "4.5.4",
			["System.ValueTuple"] = "4.5.0",
		};

		/// <param name="project">The project written for <paramref name="module"/>, the assembly in <paramref name="assemblyFile"/>.</param>
		internal static void Repair(XElement project, string projectFolder, MetadataFile module, string assemblyFile, IReadOnlyList<string> standardFolders)
			=> Repair(project, projectFolder, module.AssemblyReferences.GroupBy(reference => reference.Name).ToDictionary(group => group.Key, group => group.First().Version ?? new Version()), Dependencies(assemblyFile), standardFolders);

		/// <param name="project">The project element, whose references are changed.</param>
		/// <param name="versions">The version of each assembly the library references.</param>
		/// <param name="dependencies">What the package of the library depends on; see <see cref="Dependencies"/>.</param>
		/// <param name="standardFolders">Where the references of a .NET Standard library were found: see <see cref="StandardReferences"/>. They are not for the project either.</param>
		internal static void Repair(XElement project, string projectFolder, IReadOnlyDictionary<string, Version> versions, IReadOnlyDictionary<string, string> dependencies, IReadOnlyList<string>? standardFolders = null)
		{
			string framework = project.Descendants("TargetFramework").FirstOrDefault()?.Value ?? "";
			bool isStandard = framework.StartsWith("netstandard", StringComparison.Ordinal);
			if (!isStandard && !Regex.IsMatch(framework, @"^net\d+$"))
				return;
			var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var (id, version) in dependencies)
				packages.Add(id, version);
			foreach (var reference in project.Descendants("Reference").ToArray()) {
				string name = (string?)reference.Attribute("Include") ?? "";
				var hint = reference.Element("HintPath");
				if (dependencies.ContainsKey(name)) {
					reference.Remove(); // The package takes its place, wherever the file was found.
				} else if (hint != null && Path.GetFullPath(hint.Value.Replace('\\', Path.DirectorySeparatorChar), projectFolder) is var file
						&& (IsInRuntime(file) || standardFolders?.Contains(Path.GetDirectoryName(file), StringComparer.OrdinalIgnoreCase) == true)) {
					if (PackageVersion(name, versions.GetValueOrDefault(name), isStandard) is { } version) {
						// The packages the library depends on bring the others they need.
						if (dependencies.Count == 0)
							packages[name] = version;
						reference.Remove();
					} else {
						// A part of the framework, or unknown: with only its name in the project, the build finds it or says what is missing.
						hint.Remove();
					}
				}
			}
			if (packages.Count > 0)
				project.Add(new XElement("ItemGroup", packages.Select(package => new XElement("PackageReference", new XAttribute("Include", package.Key), new XAttribute("Version", package.Value)))));
		}

		/// <summary>Whether a file is one of an installed .NET: shared/Microsoft.NETCore.App/11.0.0/System.Memory.dll.</summary>
		internal static bool IsInRuntime(string file)
			=> file.Split(Path.DirectorySeparatorChar) is [.., var shared, var pack, _, _] && shared.Equals("shared", StringComparison.OrdinalIgnoreCase)
				&& pack.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) && pack.EndsWith(".App", StringComparison.OrdinalIgnoreCase);

		/// <summary>The version of the package with an assembly of the .NET runtime; null when no such package is known.</summary>
		static string? PackageVersion(string name, Version? version, bool isStandard) => name.ToLowerInvariant() switch {
			// Parts of .NET Framework, and packages for .NET Standard.
			"microsoft.csharp" => isStandard ? "4.7.0" : null,
			"microsoft.visualbasic" => isStandard ? "10.3.0" : null,
			_ => version?.Major >= 5 ? version.ToString(3) : oldPackages.GetValueOrDefault(name)
		};

		/// <summary>
		/// What the package of an assembly depends on, for the framework of the assembly: the versions by the ids. Empty when it comes from no package. The package may come from
		/// anywhere, and MSBuild would run an expression in a project: only what an id and a version look like is taken from it.
		/// </summary>
		internal static IReadOnlyDictionary<string, string> Dependencies(string assemblyFile)
		{
			var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (FileHeader.ManifestOf(assemblyFile, out _) is not { } metadata)
				return result;
			string framework = Framework(Path.GetFileName(Path.GetDirectoryName(assemblyFile)) ?? "");
			var groups = metadata.Elements().Where(e => e.Name.LocalName == "dependencies").SelectMany(e => e.Elements()).Where(e => e.Name.LocalName == "group").ToArray();
			var group = groups.FirstOrDefault(e => Framework((string?)e.Attribute("targetFramework") ?? "") == framework)
				?? groups.FirstOrDefault(e => string.IsNullOrEmpty((string?)e.Attribute("targetFramework")))
				?? (groups.Length == 0 ? metadata.Elements().FirstOrDefault(e => e.Name.LocalName == "dependencies") : null);
			foreach (var dependency in group?.Elements().Where(e => e.Name.LocalName == "dependency") ?? []) {
				string id = (string?)dependency.Attribute("id") ?? "", version = (string?)dependency.Attribute("version") ?? "";
				if (Regex.IsMatch(id, @"^[A-Za-z0-9_.\-]+\z") && Regex.IsMatch(version, @"^[A-Za-z0-9.+\-,\[\]() ]+\z"))
					result[id] = version;
			}
			return result;
		}

		/// <summary>.NETStandard2.0 and netstandard2.0 are the same, and so are .NETFramework4.6.2 and net462.</summary>
		static string Framework(string name)
		{
			name = name.TrimStart('.').ToLowerInvariant();
			return name.StartsWith("netframework", StringComparison.Ordinal) ? "net" + name["netframework".Length..].Replace(".", "") : name;
		}
	}
}
