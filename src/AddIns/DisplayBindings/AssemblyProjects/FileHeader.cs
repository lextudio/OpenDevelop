#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The comment at the top of every decompiled file: what the code was made from and with. People copy such code to other places, where nothing
	/// else says so. It names no home folder, as that tells who they are.
	/// </summary>
	public static class FileHeader
	{
		/// <param name="displayVersion">The version people know the assembly by.</param>
		public static IReadOnlyList<string> Lines(string assemblyFile, string name, Version version, string displayVersion) => new[] {
			$"Decompiled from {name}, Version={version}" + (displayVersion == version.ToString() ? "" : $" ({displayVersion})"),
			PackageOf(assemblyFile) is { } package ? "Package: " + package : "File: " + WithoutHome(assemblyFile, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)),
			"Decompiler engine: ICSharpCode.Decompiler " + typeof(CSharpDecompiler).Assembly.GetName().Version,
			"OpenDevelop: " + RevisionClass.FullVersion,
		}.Select(OneLine).ToArray();

		/// <summary>The names come from the assembly: a line break in one would end the comment, and what follows it would be code.</summary>
		internal static string OneLine(string text) => string.Concat(text.Select(c => char.IsControl(c) || char.IsSurrogate(c)
			|| char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator or System.Globalization.UnicodeCategory.Format ? '_' : c));

		public static string WithoutHome(string file, string home)
		{
			home = Path.TrimEndingDirectorySeparator(home);
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			return home.Length > 0 && file.StartsWith(home + Path.DirectorySeparatorChar, comparison) ? "~" + file[home.Length..] : file;
		}

		/// <summary>
		/// Id, version and the path in the package, for a file in an unpacked NuGet package: its .nuspec lies in the folder around lib/net8.0. Beside it lies what
		/// NuGet keeps of the .nupkg, or the mark of <see cref="DecompiledCache"/>: a .nuspec alone can be the source of a package.
		/// </summary>
		static string? PackageOf(string assemblyFile)
		{
			var metadata = ManifestOf(assemblyFile, out string path);
			string? Value(string name) => metadata?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
			return Value("id") is { Length: > 0 } id ? $"{id} {Value("version")}, {path}" : null;
		}

		/// <summary>
		/// The name of the assembly's project: its name and version, and for one from a package the folder it lies in there, as a package can hold the same
		/// assembly for several frameworks. That is net462 for lib/net462, and the whole path for a folder outside lib.
		/// </summary>
		internal static string ProjectName(string assemblyFile, string name, string displayVersion)
		{
			string folder = ManifestOf(assemblyFile, out string path) == null ? "" : path[..Math.Max(path.LastIndexOf('/'), 0)];
			if (folder.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
				folder = folder["lib/".Length..];
			return name + " " + displayVersion + (folder.Length > 0 ? " (" + folder + ")" : "");
		}

		/// <summary>The metadata in the .nuspec of the package an assembly lies in, and where in the package that is; null when it lies in none.</summary>
		internal static XElement? ManifestOf(string assemblyFile, out string path)
		{
			path = "";
			var folder = Directory.GetParent(assemblyFile);
			for (int level = 0; folder != null && level < 6; level++, folder = folder.Parent) {
				try {
					if (folder.EnumerateFiles("*.nuspec").FirstOrDefault() is not { } nuspec
						|| !folder.EnumerateFiles("*.nupkg*").Any() && !File.Exists(Path.Combine(folder.FullName, DecompiledCache.UseFileName)))
						continue;
					using var reader = XmlReader.Create(nuspec.FullName, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
					path = Path.GetRelativePath(folder.FullName, assemblyFile).Replace('\\', '/');
					return XDocument.Load(reader).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) {
					return null;
				}
			}
			return null;
		}

		/// <summary>Puts the header into the tree, before it is written, so that the places of everything after it are the ones in the file.</summary>
		public static void AddTo(AstNode tree, IReadOnlyList<string> lines)
		{
			foreach (string line in lines.Reverse())
				tree.PrependLeadingTrivia(new Comment(" " + line));
		}

		/// <summary>For a text that starts its comments with <paramref name="mark"/>.</summary>
		public static string AsText(IEnumerable<string> lines, string mark = "//") => string.Concat(lines.Select(line => mark + " " + line + Environment.NewLine));

		/// <summary>For a project file. Two hyphens would end the comment.</summary>
		public static XComment AsXml(IEnumerable<string> lines)
			=> new(Environment.NewLine + string.Concat(lines.Select(line => "  " + System.Text.RegularExpressions.Regex.Replace(line, "-(?=-)", "- ") + Environment.NewLine)));
	}
}
