#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;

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

		/// <summary>The file that one belongs to by its name, whether it is there or not: Main.xaml for Main.xaml.cs, and so on. Null when the name says nothing.</summary>
		public static string? GetParentByConvention(string path)
		{
			foreach (var ending in new[] { ".xaml.cs", ".xaml.vb", ".razor.cs", ".razor.css", ".razor.js", ".cshtml.cs", ".cshtml.css", ".cshtml.js" }) {
				if (path.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
					return Path.ChangeExtension(path, null);
			}
			foreach (var ending in new[] { ".Designer.cs", ".Designer.vb" }) {
				if (path.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
					return path.Substring(0, path.Length - ending.Length) + Path.GetExtension(path);
			}
			return null;
		}

		/// <summary>
		/// The files beside the given one that belong to it by their names, for a file that no project says anything about: the Designer
		/// and resource files of a form, the code of a window or a Razor file, the generated code of a resource or settings file.
		/// </summary>
		public static IReadOnlyList<string> ByName(string path, IEnumerable<string> filesBeside)
		{
			var stem = Path.GetFileNameWithoutExtension(path);
			var extension = Path.GetExtension(path).ToLowerInvariant();
			var others = filesBeside.Where(file => !FileUtility.IsEqualFileName(file, path)).ToArray();
			bool IsThere(string name) => others.Any(file => IsNamed(file, name));
			return extension switch {
				".cs" or ".vb" => others.Where(file => IsNamed(file, stem + ".Designer" + extension) || IsResourceFile(file)).ToArray(),
				".xaml" or ".razor" or ".cshtml" => others.Where(file => GetParentByConvention(Path.GetFileName(file)) is { } parent && IsNamed(path, parent)).ToArray(),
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

		/// <summary>
		/// What a project that lists its files says about a form, a window or the application besides the name, told from the content:
		/// Visual Studio opens the designer by SubType and updates the code of a page by Generator, and without an
		/// ApplicationDefinition the program has no entry point. Null and empty for other files.
		/// </summary>
		/// <param name="designerText">The content of the file's Designer file, if there is one.</param>
		public static (string? ItemType, IReadOnlyList<(string Name, string Value)> Metadata) Describe(string path, string text, string? designerText)
		{
			switch (Path.GetExtension(path).ToLowerInvariant()) {
				case ".xaml":
					return (GetRootElement(text) == "Application" ? "ApplicationDefinition" : "Page", [("Generator", "MSBuild:Compile"), ("SubType", "Designer")]);
				case ".cs" or ".vb" when Path.GetFileNameWithoutExtension(path).EndsWith(".Designer", StringComparison.OrdinalIgnoreCase):
					return (null, []); // a part of the form, which is no form itself
				case ".cs" or ".vb" when InitializeComponentPattern.IsMatch(text) || designerText != null && InitializeComponentPattern.IsMatch(designerText):
					// Either part of the class can name the base class; that of a form can have any name.
					var baseClass = new[] { text, designerText ?? "" }.Select(part => BaseClassPattern.Match(part)).FirstOrDefault(match => match.Success)?.Groups[1].Value ?? "";
					return (null, [("SubType", baseClass.EndsWith("UserControl", StringComparison.Ordinal) ? "UserControl"
						: baseClass.EndsWith("Component", StringComparison.Ordinal) ? "Component" : "Form")]);
				default:
					return (null, []);
			}
		}

		// The method itself: the code of a XAML window only calls it.
		static readonly Regex InitializeComponentPattern = new(@"\b(void|Sub)\s+InitializeComponent\s*\(", RegexOptions.IgnoreCase);
		static readonly Regex BaseClassPattern = new(@"(?:\bclass\s+\w+\s*:|^\s*Inherits)\s*([\w.]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline);

		static string? GetRootElement(string text)
		{
			try {
				using var reader = XmlReader.Create(new StringReader(text));
				return reader.MoveToContent() == XmlNodeType.Element ? reader.LocalName : null;
			} catch (XmlException) {
				return null;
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
