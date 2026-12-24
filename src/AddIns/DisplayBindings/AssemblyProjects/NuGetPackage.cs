#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>An assembly in a package.</summary>
	/// <param name="Path">Where it is in the package, with "/": lib/net8.0/Library.dll.</param>
	public sealed record PackageAssembly(string Path)
	{
		public string Folder => Path[..Math.Max(0, Path.LastIndexOf('/'))];
		public string Name => Path[(Path.LastIndexOf('/') + 1)..];
	}

	/// <summary>
	/// A .nupkg to read the assemblies of. It may come from anywhere, so nothing in it runs, only names that are safe on every system are taken
	/// from it, and what is unpacked is limited in size whatever the package says about it.
	/// </summary>
	public static class NuGetPackage
	{
		public const string Extension = ".nupkg";
		internal const long MaxFileSize = 512L << 20, MaxFolderSize = 1L << 30;

		public static bool IsPackage(string fileName) => fileName.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// The assemblies, the one most people want first: the package's own library for the newest .NET. Assemblies that only hold translated texts
		/// are left out.
		/// </summary>
		/// <exception cref="InvalidDataException">The file is not a package.</exception>
		public static IReadOnlyList<PackageAssembly> FindAssemblies(string packageFile)
		{
			using var zip = ZipFile.OpenRead(packageFile);
			string id = zip.Entries.Select(NameOf).FirstOrDefault(name => name != null && IsNuspec(name)) is { } nuspec
				? nuspec[..^".nuspec".Length] : "";
			return zip.Entries.Select(NameOf).OfType<string>()
				.Where(name => IsAssembly(name) && !name.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.Select(name => new PackageAssembly(name))
				.OrderBy(item => KindOf(item.Path)).ThenByDescending(item => FrameworkOf(item.Folder))
				.ThenBy(item => item.Folder, StringComparer.OrdinalIgnoreCase)
				.ThenByDescending(item => string.Equals(Path.GetFileNameWithoutExtension(item.Name), id, StringComparison.OrdinalIgnoreCase))
				.ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
		}

		/// <summary>
		/// Unpacks what is beside these assemblies too, as they may need each other and their documentation, and returns the files of the assemblies.
		/// A file that is there already is kept.
		/// </summary>
		/// <param name="folder">A folder that belongs to this very package; see <see cref="FolderNameFor"/>.</param>
		public static IReadOnlyList<string> Unpack(string packageFile, IReadOnlyCollection<PackageAssembly> assemblies, string folder, CancellationToken cancellationToken = default)
		{
			var folders = assemblies.Select(item => item.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
			using var zip = ZipFile.OpenRead(packageFile);
			long left = MaxFolderSize;
			var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var entry in zip.Entries) {
				if (NameOf(entry) is not { } name || !IsNuspec(name) && !(folders.Contains(new PackageAssembly(name).Folder) && (IsAssembly(name) || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))))
					continue;
				string file = files[name] = FileIn(folder, name);
				if (File.Exists(file))
					continue;
				Directory.CreateDirectory(Path.GetDirectoryName(file)!);
				string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try {
					using (var source = entry.Open())
					using (var target = new FileStream(temporary, FileMode.CreateNew))
						left -= Copy(source, target, Math.Min(left, MaxFileSize), name, cancellationToken);
					try {
						File.Move(temporary, file);
					} catch (IOException) when (File.Exists(file)) {
						// Another OpenDevelop unpacked the same one first.
					}
				} finally {
					DecompiledCache.DeleteFile(temporary);
				}
			}
			return assemblies.Select(item => files.GetValueOrDefault(item.Path)).OfType<string>().ToArray();
		}

		/// <summary>The same for the same package, wherever it lies, and never for another one.</summary>
		public static string FolderNameFor(string packageFile)
		{
			using var stream = File.OpenRead(packageFile);
			string content = Convert.ToHexString(SHA256.HashData(stream)).Substring(0, 16).ToLowerInvariant();
			string name = string.Concat(Path.GetFileNameWithoutExtension(packageFile).Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
			return $"package-{(name.Length > 60 ? name[..60] : name)}-{content}";
		}

		static string FileIn(string folder, string name)
		{
			string file = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
			SafePaths.DemandInside(folder, file);
			return file;
		}

		/// <summary>What the package says about the size of a file need not be true, so it is counted.</summary>
		internal static long Copy(Stream source, Stream target, long limit, string name, CancellationToken cancellationToken)
		{
			var buffer = new byte[81920];
			long total = 0;
			for (int read; (read = source.Read(buffer, 0, buffer.Length)) > 0;) {
				cancellationToken.ThrowIfCancellationRequested();
				if ((total += read) > limit)
					throw new InvalidDataException(name + " is too large.");
				target.Write(buffer, 0, read);
			}
			return total;
		}

		/// <summary>It says which package this is; <see cref="FileHeader"/> reads it.</summary>
		static bool IsNuspec(string name) => !name.Contains('/') && name.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase);

		static bool IsAssembly(string name) => Path.GetExtension(name).ToLowerInvariant() is ".dll" or ".exe" or ".winmd";

		/// <summary>The name of an entry, which a package stores as part of a URL. Null for a folder and for a name that is not safe as a path.</summary>
		static string? NameOf(ZipArchiveEntry entry)
		{
			string name = Uri.UnescapeDataString(entry.FullName);
			return SafePaths.IsSafePath(name.Replace('/', Path.DirectorySeparatorChar)) ? name : null;
		}

		/// <summary>What a project gets at run time, what it gets on one system, everything else, and last what has no code.</summary>
		static int KindOf(string path) => path.Split('/')[0].ToLowerInvariant() switch { "lib" => 0, "runtimes" => 1, "ref" => 3, _ => 2 };

		/// <summary>.NET before .NET Core, .NET Standard and .NET Framework, each with its newest version first.</summary>
		static (int Kind, Version Version) FrameworkOf(string folder)
		{
			foreach (string part in folder.ToLowerInvariant().Split('/').Reverse()) {
				if (Regex.Match(part, @"^(netcoreapp|netstandard|net)(\d+(?:\.\d+)*)(?:-|$)") is not { Success: true } match)
					continue;
				string digits = match.Groups[2].Value;
				// net48 and net472 are .NET Framework 4.8 and 4.7.2.
				bool framework = match.Groups[1].Value == "net" && !digits.Contains('.');
				var version = Version.TryParse(framework ? string.Join('.', digits.ToCharArray()) + ".0" : digits.Contains('.') ? digits : digits + ".0", out var parsed) ? parsed : new Version();
				return (framework ? 1 : match.Groups[1].Value switch { "net" => 4, "netcoreapp" => 3, _ => 2 }, version);
			}
			return (0, new Version());
		}
	}
}
