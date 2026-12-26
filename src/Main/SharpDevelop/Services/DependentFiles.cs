#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

using ICSharpCode.Core;

namespace ICSharpCode.SharpDevelop.Services
{
	/// <summary>The files that belong to another one, such as Form1.Designer.cs and Form1.resx to Form1.cs.</summary>
	internal static class DependentFiles
	{
		/// <summary>The files beside the given one that depend on it, and those that depend on them.</summary>
		public static IReadOnlyList<string> Of(string path, IEnumerable<(string Path, string? DependentUpon)> projectFiles)
		{
			var directory = Path.GetDirectoryName(path);
			var children = projectFiles
				.Where(file => !string.IsNullOrWhiteSpace(file.DependentUpon) && FileUtility.IsEqualFileName(Path.GetDirectoryName(file.Path), directory))
				.ToLookup(file => FileUtility.NormalizePath(GetParentPath(file.Path, file.DependentUpon!)), file => file.Path, StringComparer.OrdinalIgnoreCase);
			var found = new List<string>();
			Add(path);
			return found;

			void Add(string parent)
			{
				foreach (var child in children[FileUtility.NormalizePath(parent)]) {
					if (FileUtility.IsEqualFileName(child, path) || found.Contains(child, StringComparer.OrdinalIgnoreCase))
						continue; // a project can say anything
					found.Add(child);
					Add(child);
				}
			}
		}

		/// <summary>
		/// The files beside the given one that belong to it by their names, for a file that no project says anything about: the Designer
		/// and resource files of a form, the code of a window, the generated code of a resource or settings file.
		/// </summary>
		public static IReadOnlyList<string> ByName(string path, IEnumerable<string> filesBeside)
		{
			var stem = Path.GetFileNameWithoutExtension(path);
			var extension = Path.GetExtension(path).ToLowerInvariant();
			var others = filesBeside.Where(file => !FileUtility.IsEqualFileName(file, path)).ToArray();
			bool IsThere(string name) => others.Any(file => IsNamed(file, name));
			return extension switch {
				".cs" or ".vb" => others.Where(file => IsNamed(file, stem + ".Designer" + extension) || IsResourceFile(file)).ToArray(),
				".xaml" => others.Where(file => IsNamed(file, stem + ".xaml.cs") || IsNamed(file, stem + ".xaml.vb")).ToArray(),
				".resx" or ".settings" when !IsThere(stem + ".cs") && !IsThere(stem + ".vb")
					=> others.Where(file => IsNamed(file, stem + ".Designer.cs") || IsNamed(file, stem + ".Designer.vb")).ToArray(),
				_ => [],
			};

			static bool IsNamed(string file, string name) => string.Equals(Path.GetFileName(file), name, StringComparison.OrdinalIgnoreCase);

			// Form1.resx, and Form1.de.resx with the texts of one language.
			bool IsResourceFile(string file)
			{
				var name = Path.GetFileName(file);
				if (!name.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) || !HasNameOf(name, path))
					return false;
				var language = name.Substring(stem.Length, name.Length - stem.Length - ".resx".Length).TrimStart('.');
				if (language.Length == 0)
					return true;
				try {
					return CultureInfo.GetCultureInfo(language, predefinedOnly: true) != null;
				} catch (CultureNotFoundException) {
					return false;
				}
			}
		}

		/// <summary>The path of the file a DependentUpon value names, which is relative to the folder of the file that has it.</summary>
		public static string GetParentPath(string path, string dependentUpon)
			=> Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, dependentUpon.Replace('\\', Path.DirectorySeparatorChar)));

		/// <summary>Whether the file is named after the one it depends on, and so gets a new name with it.</summary>
		public static bool HasNameOf(string dependentName, string name)
			=> dependentName.StartsWith(Path.GetFileNameWithoutExtension(name) + ".", StringComparison.OrdinalIgnoreCase);

		/// <summary>The name of a dependent file after the one it depends on was renamed.</summary>
		public static string Rename(string dependentName, string oldName, string newName)
			=> HasNameOf(dependentName, oldName)
				? Path.GetFileNameWithoutExtension(newName) + dependentName.Substring(Path.GetFileNameWithoutExtension(oldName).Length)
				: dependentName;
	}
}
