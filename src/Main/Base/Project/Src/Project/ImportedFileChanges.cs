using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>
	/// Finds the projects whose imported files (Directory.Build.props and the like) are not the ones they were evaluated with.
	/// MSBuild keeps each file it has read and does not look at the disk again. Thread-safe.
	/// </summary>
	internal sealed class ImportedFileChanges
	{
		readonly ConditionalWeakTable<MSBuildBasedProject, Dictionary<string, DateTime?>> seen = new();
		volatile HashSet<string> files;

		/// <summary>Whether the last <see cref="Take"/> compared this file; true for each before the first one.</summary>
		public bool Has(string file) => files?.Contains(file) != false;

		/// <summary>The projects with a changed, new or deleted import. A change is reported once.</summary>
		public List<MSBuildBasedProject> Take(IEnumerable<MSBuildBasedProject> projects)
		{
			var disk = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase); // most projects have the same imports
			var changed = new List<MSBuildBasedProject>();
			foreach (var project in projects) {
				var read = project.GetImportTimes();
				if (!seen.TryGetValue(project, out var before))
					before = read;
				var now = Now(read.Keys, disk);
				if (now.Any(file => file.Value != (before.TryGetValue(file.Key, out var time) ? time : read[file.Key]))
				    || Now(before.Where(file => file.Value == null).Select(file => file.Key), disk).Any(file => file.Value != null)) // it exists now
					changed.Add(project);
				seen.AddOrUpdate(project, now);
			}
			files = disk.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
			return changed;
		}

		/// <summary>The project has just been read from the disk with its imports.</summary>
		public void Reloaded(MSBuildBasedProject project)
			=> seen.AddOrUpdate(project, Now(project.GetImportTimes().Keys, new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase)));

		static Dictionary<string, DateTime?> Now(IEnumerable<string> files, Dictionary<string, DateTime?> disk)
		{
			var now = new Dictionary<string, DateTime?>(StringComparer.OrdinalIgnoreCase);
			foreach (string file in files) {
				if (!disk.TryGetValue(file, out var time))
					disk[file] = time = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : null;
				now[file] = time;
			}
			return now;
		}
	}
}
