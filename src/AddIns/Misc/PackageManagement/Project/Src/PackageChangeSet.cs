// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.NuGet;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Workbench;
using OpenDevelop.Extensibility;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// The files that a package operation has changed, so that what could not be restored goes back to what it was, as in
	/// Visual Studio. A project file goes back as a whole; of Directory.Packages.props only the versions that have to.
	/// </summary>
	sealed class PackageChangeSet
	{
		class ChangedFile
		{
			public readonly string Path;
			public readonly byte[] Before;
			public byte[] After;
			bool changedByOthers;

			public ChangedFile(string path)
			{
				Path = path;
				Before = After = File.ReadAllBytes(path);
			}

			public bool IsChanged => !Before.AsSpan().SequenceEqual(After);

			/// <summary>Whether the file is not what the operation left, or has unsaved changes in an editor.</summary>
			public bool HasOtherChanges()
			{
				changedByOthers |= !File.Exists(Path) || !After.AsSpan().SequenceEqual(File.ReadAllBytes(Path));
				return changedByOthers || SD.GetService<IFileService>()?.GetOpenedFile(FileName.Create(Path))?.IsDirty == true;
			}
		}

		sealed class CentralFile : ChangedFile
		{
			public readonly List<(string Id, string Version)> Versions = new();

			public CentralFile(string path) : base(path) { }
		}

		sealed class ChangedProject
		{
			public readonly MSBuildBasedProject Project;
			public readonly ChangedFile File;
			public readonly Action RefreshBrowser;
			/// <summary>The central versions that its own changes have set.</summary>
			public readonly HashSet<string> CentralVersions = new(StringComparer.OrdinalIgnoreCase);
			public CentralFile? Central;
			public bool OnlyRemoves = true;
			/// <summary>A change ended with an error, and may have been made by half.</summary>
			public bool IsBroken;

			public ChangedProject(MSBuildBasedProject project, Action refreshBrowser)
			{
				Project = project;
				RefreshBrowser = refreshBrowser;
				File = new ChangedFile(project.FileName.ToString());
			}

			public bool Uses(string package)
				=> SolutionPackages.ReferencedBy(Project).Contains(package) || SolutionPackages.CollectAll(Project).ContainsKey(package)
					|| string.Equals(Project.GetEvaluatedProperty("CentralPackageTransitivePinningEnabled"), "true", StringComparison.OrdinalIgnoreCase);
		}

		readonly List<ChangedProject> projects = new();
		readonly Dictionary<string, CentralFile> centralFiles = new(StringComparer.Ordinal);
		readonly HashSet<string> packages = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The projects whose changes were made, for the restore.</summary>
		public IReadOnlyList<MSBuildBasedProject> Projects => projects.Where(project => !project.IsBroken).Select(project => project.Project).ToList();

		/// <summary>Makes a change of a project, which moves itself to the UI thread, and notes what it does to the files.</summary>
		/// <param name="version">Null when the package is removed.</param>
		public void Make(MSBuildBasedProject project, Action refreshBrowser, string package, string? version, Action change)
		{
			UiThread.Invoke(() => {
				ChangedProject? changed = projects.FirstOrDefault(known => known.Project == project);
				if (changed == null) {
					// The change saves the project. What the user has not saved yet is no part of it, and has to stay.
					if (HasUnsavedChanges(project))
						project.Save();
					projects.Add(changed = new ChangedProject(project, refreshBrowser));
				}
				changed.Central = CentralFileOf(project);
				changed.File.HasOtherChanges();
				changed.Central?.HasOtherChanges();
				changed.OnlyRemoves &= version == null;
				packages.Add(package);
				try {
					change();
				} catch {
					changed.IsBroken = true;
					throw;
				} finally {
					changed.File.After = File.ReadAllBytes(changed.File.Path);
					if (changed.Central is { } central) {
						byte[] content = File.ReadAllBytes(central.Path);
						if (version != null && !content.AsSpan().SequenceEqual(central.After)) {
							central.Versions.Add((package, version));
							changed.CentralVersions.Add(package);
						}
						central.After = content;
					}
				}
			});
		}

		static bool HasUnsavedChanges(MSBuildBasedProject project)
		{
			lock (project.SyncRoot)
				return project.MSBuildProjectFile.HasUnsavedChanges;
		}

		CentralFile? CentralFileOf(MSBuildBasedProject project)
		{
			if (!string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase))
				return null;
			string path = project.GetEvaluatedProperty("DirectoryPackagesPropsPath");
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
				return null;
			if (!centralFiles.TryGetValue(path, out CentralFile? file))
				centralFiles.Add(path, file = new CentralFile(path));
			return file;
		}

		/// <param name="Projects">The projects that are what they were before the operation.</param>
		/// <param name="Versions">Packages whose central version went back, and with it that of every project that uses it.</param>
		/// <param name="Left">Files that somebody else has changed in the meantime, or that cannot be written: they stay as they are.</param>
		public sealed record Result(IReadOnlyList<MSBuildBasedProject> Projects, IReadOnlyList<string> Versions, IReadOnlyList<string> Left);

		/// <summary>Takes back the changes of the projects that were not restored, and of those that a change by half has left.</summary>
		/// <param name="all">Also a project that only lost packages. Without it, such a project stays changed, as in Visual Studio.</param>
		public Result SetBack(IReadOnlyCollection<MSBuildBasedProject> notRestored, bool all)
		{
			return UiThread.Invoke(() => SetBackOnUiThread(notRestored, all));
		}

		Result SetBackOnUiThread(IReadOnlyCollection<MSBuildBasedProject> notRestored, bool all)
		{
			var failed = projects.Where(project => project.IsBroken || notRestored.Contains(project.Project) && (all || !project.OnlyRemoves)).ToList();
			var back = new HashSet<ChangedProject>(failed);
			var setBack = new HashSet<ChangedProject>();
			var versions = new List<string>();
			var left = new List<string>();
			foreach (CentralFile central in centralFiles.Values.Where(file => file.IsChanged)) {
				var users = projects.Where(project => project.Central == central).ToList();
				var returned = central.Versions.Select(version => version.Id).Distinct(StringComparer.OrdinalIgnoreCase)
					.Where(id => users.Any(project => failed.Contains(project) && (project.IsBroken ? project.CentralVersions.Contains(id) : project.Uses(id))))
					.ToList();
				if (returned.Count == 0)
					continue;
				// A version that goes back does so for all: a reference that was added for it would have none.
				var affected = users.Where(project => (all || !project.OnlyRemoves) && returned.Any(project.Uses)).ToList();
				back.UnionWith(affected);
				if (Write(central, left, () => {
					File.WriteAllBytes(central.Path, central.Before);
					foreach (var (id, version) in central.Versions.Where(version => !returned.Contains(version.Id, StringComparer.OrdinalIgnoreCase)))
						CentralPackageVersionsFile.Set(central.Path, id, version);
				})) {
					versions.AddRange(returned);
					setBack.UnionWith(affected);
				}
			}
			foreach (ChangedProject project in back.Where(project => project.File.IsChanged)) {
				if (HasUnsavedChanges(project.Project) && !project.IsBroken)
					left.Add(Path.GetFileName(project.File.Path));
				else if (Write(project.File, left, () => File.WriteAllBytes(project.File.Path, project.File.Before)))
					setBack.Add(project);
			}
			foreach (ChangedProject project in back) {
				// What the user has changed meanwhile and not saved stays in the project.
				if (project.IsBroken || !HasUnsavedChanges(project.Project))
					project.Project.ReloadFromDisk();
			}
			projects.FirstOrDefault()?.RefreshBrowser();
			return new Result(projects.Where(setBack.Contains).Select(project => project.Project).ToList(), versions, left);
		}

		static bool Write(ChangedFile file, List<string> left, Action write)
		{
			try {
				if (!file.HasOtherChanges()) {
					write();
					file.After = File.ReadAllBytes(file.Path);
					return true;
				}
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				AddInLog.Log.Warn("Could not set back " + file.Path, ex);
			}
			left.Add(Path.GetFileName(file.Path));
			return false;
		}

		/// <summary>The version that the project has now of the one package that the operation is about; null when it is about several, or the project has none.</summary>
		public string? VersionOf(MSBuildBasedProject project)
		{
			return packages.Count == 1 ? UiThread.Invoke(() => SolutionPackages.CollectAll(project)).GetValueOrDefault(packages.First()) : null;
		}
	}
}
