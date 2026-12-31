// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.SharpDevelop.Project;
using Microsoft.Build.Construction;
using NuGet.Versioning;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// The NuGet packages the SDK-style projects of a solution already reference, with the version each
	/// uses. This is the whole universe the missing-package light bulb draws from: a package that no project
	/// of the solution has used yet is added through Manage Packages, not suggested.
	/// </summary>
	public static class SolutionPackages
	{
		/// <summary>
		/// Package id to the highest version any of <paramref name="projects"/> uses (ids compare ignoring
		/// case). Reads the project model, so call it on the UI thread.
		/// </summary>
		public static Dictionary<string, string> Collect(IEnumerable<MSBuildBasedProject> projects)
		{
			var versionsById = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			foreach (MSBuildBasedProject project in projects.Where(p => p.IsSdkStyleProject)) {
				var evaluated = project.GetEvaluatedProjectItems();
				var central = CentralVersions(evaluated);
				foreach (var item in evaluated.Where(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase))) {
					string id = item.EvaluatedInclude;
					if (string.IsNullOrWhiteSpace(id) || id.Contains('$')) {
						continue; // an unevaluated property: not a package id we can compare
					}
					string? version = MetadataValue(item.Metadata, "VersionOverride");
					if (string.IsNullOrEmpty(version)) version = MetadataValue(item.Metadata, "Version");
					if (string.IsNullOrEmpty(version)) {
						central.TryGetValue(id, out version);
					}
					if (string.IsNullOrEmpty(version) || version.Contains('$')) {
						continue;
					}
					if (!versionsById.TryGetValue(id, out List<string>? versions)) {
						versionsById[id] = versions = new List<string>();
					}
					versions.Add(version);
				}
			}
			return versionsById.ToDictionary(pair => pair.Key, pair => HighestVersion(pair.Value), StringComparer.OrdinalIgnoreCase);
		}

		static Dictionary<string, string> CentralVersions(IEnumerable<EvaluatedProjectItem> evaluated)
			=> evaluated.Where(item => string.Equals(item.ItemType, "PackageVersion", StringComparison.OrdinalIgnoreCase))
				.Where(item => !string.IsNullOrWhiteSpace(item.EvaluatedInclude) && item.Metadata.TryGetValue("Version", out string? value) && !string.IsNullOrWhiteSpace(value))
				.GroupBy(item => item.EvaluatedInclude, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key, group => group.Last().Metadata["Version"], StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// What <see cref="Collect"/> gives for the project, and the packages it references only under a condition, such as one
		/// target framework of several: the project as a whole is evaluated without a framework and does not have these.
		/// </summary>
		public static Dictionary<string, string> CollectAll(MSBuildBasedProject project)
		{
			Dictionary<string, string> versions = Collect(new[] { project });
			Dictionary<string, string> central = CentralVersions(project.GetEvaluatedProjectItems());
			lock (project.SyncRoot) {
				AddConditional(versions, project.MSBuildProjectFile, central);
			}
			return versions;
		}

		/// <param name="central">The versions of Directory.Packages.props, for the references that give none.</param>
		public static void AddConditional(Dictionary<string, string> versions, ProjectRootElement projectFile, IReadOnlyDictionary<string, string>? central = null)
		{
			string? Metadata(ProjectItemElement item, string name)
				=> item.Metadata.FirstOrDefault(metadata => string.Equals(metadata.Name, name, StringComparison.OrdinalIgnoreCase))?.Value is { Length: > 0 } value ? value : null;
			var conditional = projectFile.Items
				.Where(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase)
					&& !string.IsNullOrWhiteSpace(item.Include) && !versions.ContainsKey(item.Include)
					&& !(string.IsNullOrWhiteSpace(item.Condition) && string.IsNullOrWhiteSpace(item.Parent?.Condition)))
				.Select(item => (item.Include, Version: Metadata(item, "VersionOverride") ?? Metadata(item, "Version") ?? central?.GetValueOrDefault(item.Include)))
				.Where(item => !string.IsNullOrWhiteSpace(item.Version) && !item.Version.Contains('$') && !item.Include.Contains('$'))
				.GroupBy(item => item.Include, item => item.Version!, StringComparer.OrdinalIgnoreCase)
				.ToList();
			foreach (var package in conditional)
				versions[package.Key] = HighestVersion(package);
		}

		/// <summary>How many PackageReference items of the project file name the package.</summary>
		public static int CountReferences(MSBuildBasedProject project, string packageId)
		{
			lock (project.SyncRoot) {
				return project.MSBuildProjectFile.Items.Count(item => string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase)
					&& string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase));
			}
		}

		/// <summary>The ids of the packages <paramref name="project"/> itself references (ignoring case).</summary>
		public static HashSet<string> ReferencedBy(MSBuildBasedProject project)
		{
			lock (project.SyncRoot) {
				return new HashSet<string>(
					project.MSBuildProjectFile.Items
						.Where(i => string.Equals(i.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase))
						.Select(i => i.Include),
					StringComparer.OrdinalIgnoreCase);
			}
		}

		// MSBuild metadata names are case-insensitive but EvaluatedProjectItem.Metadata compares ordinally.
		internal static string? MetadataValue(IReadOnlyDictionary<string, string> metadata, string name)
			=> metadata.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

		/// <summary>
		/// The highest of the version strings, comparing as NuGet versions; a string that is not a plain
		/// version (a range or a floating version) only wins when nothing parses.
		/// </summary>
		public static string HighestVersion(IEnumerable<string> versions)
		{
			List<string> all = versions.ToList();
			NuGetVersion? best = null;
			string? bestText = null;
			foreach (string text in all) {
				if (NuGetVersion.TryParse(text, out NuGetVersion? parsed) && (best == null || parsed > best)) {
					best = parsed;
					bestText = text;
				}
			}
			return bestText ?? all[0];
		}

	}
}
