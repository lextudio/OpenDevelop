using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Debugger.AddIn.Service.Dap
{
	/// <summary>
	/// Relates the source paths of a program that was built elsewhere, such as in a container by its Dockerfile, to the open solution's.
	/// A project's build compiles a file it wrote itself, <c>obj/.../[project].AssemblyInfo.cs</c>, and the program's symbols list it: it
	/// names the project and shows where its folder was. Nothing is guessed from a file name that several projects may have.
	/// </summary>
	public sealed class ElsewhereSourceMap
	{
		const string AssemblyInfoSuffix = ".AssemblyInfo.cs";

		readonly Dictionary<string, string> projects = new(StringComparer.OrdinalIgnoreCase);
		readonly object sync = new();
		// There, here; the innermost folder there first
		readonly List<(string There, string Here)> folders = new();
		readonly HashSet<string> sources = new(StringComparer.Ordinal);

		/// <param name="projectFiles">The project files of the open solution. Two of the same name cannot be told apart and are left out.</param>
		public ElsewhereSourceMap(IEnumerable<string> projectFiles)
		{
			foreach (var group in projectFiles.GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)) {
				if (group.Count() == 1)
					projects[group.Key] = Path.GetDirectoryName(group.Single());
			}
		}

		/// <summary>Learns from source paths of the program.</summary>
		public void Learn(IEnumerable<string> paths)
		{
			lock (sync) {
				foreach (string path in paths) {
					sources.Add(path);
					string normal = path.Replace('\\', '/');
					int obj = normal.IndexOf("/obj/", StringComparison.Ordinal);
					if (obj <= 0 || !normal.EndsWith(AssemblyInfoSuffix, StringComparison.Ordinal))
						continue;
					string name = normal.Substring(normal.LastIndexOf('/') + 1);
					if (!projects.TryGetValue(name.Substring(0, name.Length - AssemblyInfoSuffix.Length), out string here))
						continue;
					string there = normal.Substring(0, obj);
					if (string.Equals(there, here.Replace('\\', '/'), StringComparison.Ordinal))
						continue;
					Add(there, here);
					// Files beside the projects, such as a shared one: the folders above are the same too, as far as they have the same names
					while (Path.GetDirectoryName(here) is { Length: > 0 } parent && there.LastIndexOf('/') is > 0 and var slash
						&& string.Equals(there.Substring(slash + 1), Path.GetFileName(here), StringComparison.Ordinal)) {
						(there, here) = (there.Substring(0, slash), parent);
						Add(there, here);
					}
				}
			}
		}

		void Add(string there, string here)
		{
			if (folders.Any(f => f.There == there))
				return;
			folders.Add((there, here));
			folders.Sort((a, b) => b.There.Length - a.There.Length);
		}

		/// <summary>The file on this machine for a path of the program, or null when there is none.</summary>
		public string ToHere(string path)
		{
			if (string.IsNullOrEmpty(path))
				return null;
			string normal = path.Replace('\\', '/');
			lock (sync) {
				foreach (var (there, here) in folders) {
					if (!normal.StartsWith(there + "/", StringComparison.Ordinal))
						continue;
					string file = Path.Combine(here, normal.Substring(there.Length + 1).Replace('/', Path.DirectorySeparatorChar));
					if (File.Exists(file))
						return file;
				}
			}
			return null;
		}

		/// <summary>The program's path of a file on this machine, or null when its symbols do not list it.</summary>
		public string ToThere(string file)
		{
			if (string.IsNullOrEmpty(file))
				return null;
			lock (sync) {
				foreach (var (there, here) in folders) {
					string relative = Path.GetRelativePath(here, file).Replace('\\', '/');
					if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
						continue;
					string path = there + "/" + relative;
					if (sources.Contains(path))
						return path;
					if (sources.Contains(path.Replace('/', '\\')))
						return path.Replace('/', '\\');
				}
			}
			return null;
		}
	}
}
