#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace ICSharpCode.XamlBinding
{
	/// <summary>
	/// Finds the projects that a XAML language server has to read again: the project file or what NuGet restored for it differs, or its
	/// output exists for the first time. A build that writes the same output again changes nothing a server has read.
	/// </summary>
	public sealed class XamlProjectInputs
	{
		readonly object gate = new();
		readonly Dictionary<string, (long Project, long Assets, bool HasOutput)> seen = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// The project files that differ from the call before. A project not seen before is only remembered: no server read an older state.
		/// </summary>
		public IReadOnlyCollection<string> Changed(IEnumerable<(string ProjectFile, string? Output)> projects)
		{
			var changed = new List<string>();
			lock (gate) {
				foreach (var (projectFile, output) in projects) {
					var now = (WriteTime(projectFile), WriteTime(Path.Combine(Path.GetDirectoryName(projectFile)!, "obj", "project.assets.json")),
						!string.IsNullOrEmpty(output) && File.Exists(output));
					if (seen.TryGetValue(projectFile, out var before) && before != now)
						changed.Add(projectFile);
					seen[projectFile] = now;
				}
			}
			return changed;
		}

		/// <summary>A fixed value for a file that does not exist.</summary>
		static long WriteTime(string file) => File.GetLastWriteTimeUtc(file).Ticks;
	}
}
