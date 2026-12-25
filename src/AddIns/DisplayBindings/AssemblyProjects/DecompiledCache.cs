#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

using ICSharpCode.Decompiler.CSharp;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>The assembly, the settings (<see cref="DecompilerChoices.Fingerprint"/>) and the PDB, if the user selected one, a folder of decompiled files was made from.</summary>
	sealed record DecompiledOrigin(string Folder, string AssemblyFile, Guid ModuleVersionId, string Settings, string? PdbFile);

	/// <summary>
	/// The folders of decompiled assemblies: one per assembly file, by content, documentation, the versions of the decompiler and OpenDevelop, and settings. Everything in it can be made
	/// again, so it lies in the user's cache folder and is limited in size.
	/// </summary>
	public sealed class DecompiledCache
	{
		/// <summary>Raise it when the files are written differently, so that older folders are not used any more.</summary>
		const int FormatVersion = 5;
		/// <summary>
		/// Held open while a folder is in use, by any OpenDevelop; its time says when the folder was last opened. It holds the settings, the module version id, the selected PDB and,
		/// last because it can hold anything, the path of the assembly.
		/// </summary>
		internal const string UseFileName = ".in-use";
		const string HeaderFileName = ".header";
		public const long DefaultLimit = 1L << 30;

		public DecompiledCache(string root) => Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

		public string Root { get; }

		public static string DefaultRoot {
			get {
				string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify);
				string? caches = OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
					: OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Caches")
					: Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
				if (string.IsNullOrEmpty(caches) || !Path.IsPathRooted(caches))
					caches = Path.Combine(home, ".cache");
				return Path.Combine(caches, "OpenDevelop", "Decompiled");
			}
		}

		/// <summary>The folder for this assembly, created if needed, and a handle that keeps <see cref="Trim"/> from removing it.</summary>
		/// <param name="contentHash">SHA-256 of the assembly as it was read, and of its symbols.</param>
		/// <param name="settings">What tells the decompiler settings apart from others that write other code.</param>
		internal (string Folder, IDisposable Use) Use(string assemblyFile, byte[] contentHash, string name, Version version, Guid moduleVersionId, string settings, string? pdbFile)
		{
			string folder = Create(FolderName(assemblyFile, contentHash, name, version, moduleVersionId, settings));
			string useFile = Path.Combine(folder, UseFileName);
			// The same assembly can have moved since, and its PDB.
			if (!File.Exists(useFile) || ReadOrigin(folder) is not { } origin || !File.Exists(origin.AssemblyFile) || origin.PdbFile != null && !File.Exists(origin.PdbFile)) {
				try { File.WriteAllText(useFile, settings + "\n" + moduleVersionId.ToString("N") + "\n" + pdbFile + "\n" + assemblyFile); } catch (IOException) when (File.Exists(useFile)) { }
			}
			var use = Hold(folder);
			// An assembly from a package lies in this cache too, and is needed as long.
			return (folder, FolderOf(assemblyFile) is { } package && File.Exists(Path.Combine(package, UseFileName)) ? new Both(use, Hold(package)) : use);
		}

		sealed class Both(IDisposable first, IDisposable second) : IDisposable
		{
			public void Dispose()
			{
				first.Dispose();
				second.Dispose();
			}
		}

		/// <summary>The same for a folder with something else that can be made again.</summary>
		/// <param name="origin">What it was made from, for whoever looks into the folder. One line, so that it is never taken for a <see cref="DecompiledOrigin"/>.</param>
		internal (string Folder, IDisposable Use) UseFolder(string folderName, string origin)
		{
			string folder = Create(folderName), useFile = Path.Combine(folder, UseFileName);
			if (!File.Exists(useFile)) {
				try { File.WriteAllText(useFile, FileHeader.OneLine(origin)); } catch (IOException) when (File.Exists(useFile)) { }
			}
			return (folder, Hold(folder));
		}

		string Create(string folderName)
		{
			string folder = Path.Combine(Root, folderName);
			SafePaths.DemandInside(Root, folder);
			Directory.CreateDirectory(folder);
			return folder;
		}

		/// <summary>
		/// The <see cref="FileHeader"/> of all files in the folder. The same assembly in another place, such as a package's library beside a program, has the same
		/// files, so that a breakpoint in them holds for both; they name the place it was first read from, also when they are written again.
		/// </summary>
		internal static IReadOnlyList<string> Header(string folder, IReadOnlyList<string> header)
		{
			string path = Path.Combine(folder, HeaderFileName);
			SafePaths.DemandInside(folder, path);
			if (!File.Exists(path)) {
				string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try {
					File.WriteAllLines(temporary, header);
					try {
						File.Move(temporary, path);
					} catch (IOException) when (File.Exists(path)) {
						// Another OpenDevelop, or its debugger, was first.
					}
				} finally {
					DeleteFile(temporary);
				}
			}
			return File.ReadAllLines(path);
		}

		/// <summary>Keeps <see cref="Trim"/> from removing the folder, and says that it is used now.</summary>
		internal static IDisposable Hold(string folder)
		{
			string useFile = Path.Combine(folder, UseFileName);
			var use = new FileStream(useFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			try { File.SetLastWriteTimeUtc(useFile, DateTime.UtcNow); } catch (IOException) { } catch (UnauthorizedAccessException) { }
			return use;
		}

		/// <summary>What the folder that holds a decompiled file was made from; null for a file that is not in this cache.</summary>
		internal DecompiledOrigin? FindOrigin(string? fileName) => FolderOf(fileName) is { } folder ? ReadOrigin(folder) : null;

		/// <summary>The folder of this cache that holds the file; null for a file somewhere else.</summary>
		string? FolderOf(string? fileName)
		{
			if (string.IsNullOrEmpty(fileName) || !Path.IsPathFullyQualified(fileName))
				return null;
			fileName = Path.GetFullPath(fileName);
			var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
			if (!fileName.StartsWith(Root + Path.DirectorySeparatorChar, comparison))
				return null;
			string relative = fileName.Substring(Root.Length + 1);
			int end = relative.IndexOf(Path.DirectorySeparatorChar);
			return end > 0 ? Path.Combine(Root, relative.Substring(0, end)) : null;
		}

		static DecompiledOrigin? ReadOrigin(string folder)
		{
			try {
				return File.ReadAllText(Path.Combine(folder, UseFileName)).Split('\n', 4) is [var settings, var id, var pdbFile, { Length: > 0 } assemblyFile] && Guid.TryParseExact(id, "N", out var moduleVersionId)
					? new DecompiledOrigin(folder, assemblyFile, moduleVersionId, settings, pdbFile.Length > 0 ? pdbFile : null) : null;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return null;
			}
		}

		// The module version id alone is not enough: a tool that rewrites an assembly can keep it.
		static string FolderName(string assemblyFile, byte[] contentHash, string name, Version version, Guid moduleVersionId, string settings)
		{
			// The comments of the documentation file beside the assembly are part of the code.
			bool documented = File.Exists(Path.ChangeExtension(assemblyFile, ".xml"));
			string key = $"{FormatVersion}|{typeof(CSharpDecompiler).Assembly.GetName().Version}|{RevisionClass.FullVersion}|{moduleVersionId}|{Convert.ToHexString(contentHash)}|{documented}|{settings}";
			string safeName = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_'));
			if (safeName.Length > 60)
				safeName = safeName.Substring(0, 60);
			return $"{safeName}-{version}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).Substring(0, 16).ToLowerInvariant()}";
		}

		/// <summary>Removes the folders opened longest ago until the rest fits in <paramref name="limit"/> bytes. A folder in use stays.</summary>
		public void Trim(long limit)
		{
			if (!Directory.Exists(Root))
				return;
			// A link is not ours; what it leads to even less.
			var folders = new DirectoryInfo(Root).GetDirectories().Where(folder => !SafePaths.IsLink(folder.FullName))
				.Select(folder => (Folder: folder, Opened: File.GetLastWriteTimeUtc(Path.Combine(folder.FullName, UseFileName)), Size: Size(folder)))
				.OrderByDescending(item => item.Opened).ToArray();
			long total = 0;
			foreach (var item in folders) {
				total += item.Size;
				if (total > limit && TryRemove(item.Folder))
					total -= item.Size;
			}
		}

		static readonly EnumerationOptions WithoutLinks = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

		static long Size(DirectoryInfo folder)
		{
			try {
				return folder.EnumerateFiles("*", WithoutLinks).Sum(file => file.Length);
			} catch (IOException) {
				return 0; // another OpenDevelop is removing it
			}
		}

		static bool TryRemove(DirectoryInfo folder)
		{
			string useFile = Path.Combine(folder.FullName, UseFileName);
			try {
				if (File.Exists(useFile)) {
					// Fails while anybody holds the file open for reading.
					using (new FileStream(useFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
				}
				foreach (var file in folder.EnumerateFiles("*", WithoutLinks))
					file.Attributes = FileAttributes.Normal; // Windows does not delete a read-only file
				folder.Delete(recursive: true);
				return true;
			} catch (IOException) {
				return false;
			} catch (UnauthorizedAccessException) {
				return false;
			}
		}

		internal static void DeleteFile(string path)
		{
			if (!File.Exists(path))
				return;
			File.SetAttributes(path, FileAttributes.Normal);
			File.Delete(path);
		}
	}
}
