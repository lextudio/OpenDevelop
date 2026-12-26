#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ICSharpCode.SharpDevelop.Designer.Remote
{
	/// <summary>The built assemblies that a project uses, for <see cref="DesignerDocumentSnapshot.ReferencedAssemblyPaths"/>, found
	/// without MSBuild. Most are beside the project's own output, but not all: a class library gets no copy of the assemblies of its
	/// NuGet packages, and a reference can say that it is not copied.</summary>
	public static class DesignerReferencePaths
	{
		/// <param name="projectAssemblyPath">The project's own output, which is not in the result.</param>
		/// <param name="projectFileName">The project file; its obj folder names the NuGet folders.</param>
		/// <param name="references">The outputs of referenced projects and the assemblies that references name.</param>
		public static List<string> Find(string projectAssemblyPath, string projectFileName, IEnumerable<string> references)
		{
			var result = new List<string>();
			var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFileName(projectAssemblyPath) };
			void Add(string path)
			{
				if (File.Exists(path) && names.Add(Path.GetFileName(path)))
					result.Add(path);
			}
			void AddFolder(string? folder)
			{
				if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
					foreach (var path in Directory.EnumerateFiles(folder, "*.dll"))
						Add(path);
			}

			AddFolder(Path.GetDirectoryName(projectAssemblyPath));
			var files = references.Where(File.Exists).ToList();
			files.ForEach(Add);
			foreach (var path in PackageAssemblies(projectAssemblyPath, projectFileName))
				Add(path);
			// What the references themselves need.
			foreach (var folder in files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
				AddFolder(folder);
			return result;
		}

		static List<string> PackageAssemblies(string projectAssemblyPath, string projectFileName)
		{
			var result = new List<string>();
			try
			{
				var dependencies = Path.ChangeExtension(projectAssemblyPath, ".deps.json");
				if (string.IsNullOrEmpty(projectAssemblyPath) || !File.Exists(dependencies))
					return result;
				using var document = JsonDocument.Parse(File.ReadAllText(dependencies));
				var folders = PackageFolders(projectFileName);
				var libraries = document.RootElement.GetProperty("libraries");
				foreach (var target in document.RootElement.GetProperty("targets").EnumerateObject())
				{
					foreach (var library in target.Value.EnumerateObject())
					{
						if (!library.Value.TryGetProperty("runtime", out var assemblies) || !libraries.TryGetProperty(library.Name, out var info)
							|| !info.TryGetProperty("path", out var packagePath))
							continue;
						foreach (var assembly in assemblies.EnumerateObject())
						{
							var path = folders.Select(folder => Path.GetFullPath(Path.Combine(folder, packagePath.GetString()!, assembly.Name))).FirstOrDefault(File.Exists);
							if (path != null)
								result.Add(path);
						}
					}
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
			{
				// A file that is being written by a build: the controls of the packages are missing until the next load.
			}
			return result;
		}

		static List<string> PackageFolders(string projectFileName)
		{
			var assets = Path.Combine(Path.GetDirectoryName(projectFileName) ?? "", "obj", "project.assets.json");
			if (File.Exists(assets))
			{
				using var document = JsonDocument.Parse(File.ReadAllText(assets));
				if (document.RootElement.TryGetProperty("packageFolders", out var folders))
					return folders.EnumerateObject().Select(folder => folder.Name).ToList();
			}
			return new List<string> { Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder ? folder
				: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages") };
		}
	}
}
