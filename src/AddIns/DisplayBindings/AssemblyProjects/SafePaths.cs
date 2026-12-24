#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenDevelop.AssemblyProjects
{
	/// <summary>
	/// The names in an assembly are whatever its author wrote. Only paths this class accepts are written or read, so that no type name
	/// leads out of the assembly's folder, to a device, or to a file with a meaning of its own.
	/// </summary>
	static class SafePaths
	{
		const int MaxSegment = 100, MaxPath = 200;
		static readonly string[] devices = { "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$" };

		/// <summary><paramref name="proposed"/>, or a name made from a hash of <paramref name="identity"/> when it is not safe on every system.</summary>
		public static string FileName(string proposed, string identity)
			=> IsSafe(proposed) ? proposed : "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).Substring(0, 24).ToLowerInvariant() + ".cs";

		/// <summary>A relative path of a C# file whose every part is an ordinary name on Windows, macOS and Linux.</summary>
		public static bool IsSafe(string relativePath)
			=> relativePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && IsSafePath(relativePath);

		/// <summary>The same for a file of any kind.</summary>
		public static bool IsSafePath(string relativePath)
			=> relativePath.Length <= MaxPath && relativePath.Split(Path.DirectorySeparatorChar).All(IsSafeSegment);

		static bool IsSafeSegment(string name)
		{
			if (name.Length is 0 or > MaxSegment || name[0] is '.' or ' ' || name[^1] is '.' or ' ')
				return false;
			// Besides the separators and Windows' reserved characters: control characters, and those that show a name differently from what it is.
			if (name.Any(c => c is '/' or '\\' or ':' or '<' or '>' or '"' or '|' or '?' or '*' || char.IsControl(c) || char.IsSurrogate(c)
				|| char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format))
				return false;
			string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
			return !devices.Contains(stem)
				&& !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && !char.IsLetter(stem[3]));
		}

		/// <summary>
		/// Fails when <paramref name="path"/> is not below <paramref name="folder"/>, or when it or a folder on the way to it is a link. What does not
		/// exist yet is no link. <paramref name="folder"/> itself may be anywhere the user put it.
		/// </summary>
		public static void DemandInside(string folder, string path)
		{
			folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
			path = Path.GetFullPath(path);
			if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				throw new IOException("The path " + path + " is not in " + folder + ".");
			for (string? part = path; part != null && part.Length > folder.Length; part = Path.GetDirectoryName(part)) {
				if (IsLink(part))
					throw new IOException(part + " is a link; the folder of decompiled files must not have any.");
			}
		}

		public static bool IsLink(string path) => new FileInfo(path) is { LinkTarget: not null } || File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
	}
}
