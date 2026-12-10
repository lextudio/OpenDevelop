using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Turns the source paths a debug adapter reports into the paths the IDE uses for the same files. The compiler records
	/// paths with every symbolic link followed, so in a project opened through a link the two differ, and the IDE would open
	/// a second document for a file that is already open.
	/// </summary>
	public sealed class SourcePathMap
	{
		const int MaxLinks = 40; // the limit Linux has, so that a cycle ends

		static readonly StringComparison PathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

		readonly List<(string Resolved, string Used)> folders;
		readonly ConcurrentDictionary<string, string> files = new(StringComparer.FromComparison(PathComparison));

		/// <param name="folders">The solution and project folders, as the IDE names them; the first wins when two are the same folder.</param>
		public SourcePathMap(IEnumerable<string> folders)
		{
			this.folders = folders.Where(f => !string.IsNullOrEmpty(f))
				.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))
				.Distinct()
				.Select(f => (Resolved: ResolveLinks(f), Used: f))
				.OrderByDescending(f => f.Resolved.Length) // stable, and the innermost folder first
				.ToList();
		}

		/// <summary>Records a file the IDE names itself, for a link that is not one of the folders.</summary>
		public void AddFile(string fileName)
		{
			if (!Path.IsPathFullyQualified(fileName))
				return;
			string resolved = ResolveLinks(fileName);
			if (!string.Equals(resolved, fileName, PathComparison))
				files[resolved] = fileName;
		}

		/// <summary>The IDE's path for a reported one, or the reported path when the IDE has no other name for it.</summary>
		public string ToIdePath(string reportedPath)
		{
			if (string.IsNullOrEmpty(reportedPath))
				return reportedPath;
			foreach (var (resolved, used) in folders) {
				// Either name of the folder is enough: a path that already uses the IDE's name needs no change.
				if (IsUnder(reportedPath, used))
					return reportedPath;
				if (!IsUnder(reportedPath, resolved))
					continue;
				string mapped = used + reportedPath.Substring(resolved.Length);
				return File.Exists(mapped) ? mapped : reportedPath;
			}
			return files.TryGetValue(reportedPath, out string file) ? file : reportedPath;
		}

		static bool IsUnder(string path, string folder) =>
			path.Length > folder.Length && path.StartsWith(folder, PathComparison)
			&& (path[folder.Length] == Path.DirectorySeparatorChar || path[folder.Length] == Path.AltDirectorySeparatorChar);

		/// <summary>Follows the links in every part of the path; <see cref="FileSystemInfo.ResolveLinkTarget"/> follows only the last part.</summary>
		static string ResolveLinks(string path)
		{
			string full = Path.GetFullPath(path);
			string current = Path.GetPathRoot(full);
			var remaining = new Stack<string>(Split(full.Substring(current.Length)).Reverse());
			int links = 0;
			while (remaining.TryPop(out string part)) {
				string next = Path.Combine(current, part);
				string target = links < MaxLinks ? GetLinkTarget(next) : null;
				if (target == null) {
					current = next;
					continue;
				}
				links++;
				// The target is relative to the folder that holds the link, and may go through links itself.
				string targetPath = Path.GetFullPath(target, current);
				current = Path.GetPathRoot(targetPath);
				foreach (string targetPart in Split(targetPath.Substring(current.Length)).Reverse())
					remaining.Push(targetPart);
			}
			return current;
		}

		static IEnumerable<string> Split(string path) =>
			path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

		static string GetLinkTarget(string path)
		{
			try {
				return new FileInfo(path).LinkTarget;
			} catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) {
				return null;
			}
		}
	}
}
