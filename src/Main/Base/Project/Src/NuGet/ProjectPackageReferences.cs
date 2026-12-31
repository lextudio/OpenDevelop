// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Project;
using Microsoft.Build.Construction;

namespace ICSharpCode.SharpDevelop.NuGet
{
	/// <summary>
	/// Edits the <c>PackageReference</c> items of an open project's file, Central Package Management included. The project
	/// model belongs to the UI thread; the caller saves the project and restores it.
	/// </summary>
	public static class ProjectPackageReferences
	{
		/// <summary>The packages the project itself references, with their versions (null when none is given).</summary>
		public static IReadOnlyList<(string Id, string? Version)> Read(MSBuildBasedProject project)
		{
			var items = project.Items.ToArray();
			var central = items.Where(i => Is(i, "PackageVersion")).GroupBy(i => i.Include, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(g => g.Key, g => g.Last().GetEvaluatedMetadata("Version"), StringComparer.OrdinalIgnoreCase);
			return items.Where(i => Is(i, "PackageReference") && !string.Equals(i.GetEvaluatedMetadata("IsImplicitlyDefined"), "true", StringComparison.OrdinalIgnoreCase))
				.GroupBy(i => i.Include, StringComparer.OrdinalIgnoreCase)
				.Select(g => (g.Key, Text(g.Last().GetEvaluatedMetadata("VersionOverride")) ?? Text(g.Last().GetEvaluatedMetadata("Version"))
					?? Text(central.GetValueOrDefault(g.Key))))
				.ToArray();
		}

		static bool Is(ProjectItem item, string type) => string.Equals(item.ItemType.ItemName, type, StringComparison.OrdinalIgnoreCase);

		static string? Text(string? value) => string.IsNullOrEmpty(value) ? null : value;

		/// <summary>Whether the version is in the central props file and differs by condition there, so that <see cref="AddOrUpdate"/> refuses it.</summary>
		public static bool HasConditionalCentralVersion(MSBuildBasedProject project, string packageId)
			=> TargetCentralFile(project, packageId, out _) is { } file && CentralPackageVersionsFile.HasConditionalDeclaration(file, packageId);

		public static void AddOrUpdate(MSBuildBasedProject project, string packageId, string version)
		{
			string? centralVersionsFile = TargetCentralFile(project, packageId, out bool updatesOverride);
			if (centralVersionsFile != null) {
				// First, so that a props file that cannot be written (read-only, locked, malformed)
				// fails before the in-memory project is changed and a later save persists a reference
				// without any version. An unused PackageVersion left behind by a later failure is harmless.
				CentralPackageVersionsFile.Set(centralVersionsFile, packageId, version);
				project.ReloadCentralPackageVersions();
			}
			project.PerformUpdateOnProjectFile(() => {
				ProjectItemElement? existing = Find(project, packageId);
				if (existing != null) {
					// An update changes the version of the reference that is there, in place: replacing the item
					// would leave an empty ItemGroup behind and drop whatever else the reference carries
					// (PrivateAssets, IncludeAssets, ...).
					ProjectMetadataElement? overrideMetadata = Metadata(existing, "VersionOverride");
					ProjectMetadataElement? versionMetadata = Metadata(existing, "Version");
					if (updatesOverride && overrideMetadata != null) {
						overrideMetadata.Value = version;
						versionMetadata?.Parent.RemoveChild(versionMetadata); // Version remains invalid under CPM.
						return;
					}
					if (centralVersionsFile != null) {
						versionMetadata?.Parent.RemoveChild(versionMetadata); // a Version here would be NU1008
					} else if (versionMetadata != null) {
						versionMetadata.Value = version;
					} else {
						existing.AddMetadata("Version", version, expressAsAttribute: true);
					}
					return;
				}

				ProjectItemGroupElement itemGroup = project.MSBuildProjectFile.ItemGroups
					.FirstOrDefault(group => string.IsNullOrWhiteSpace(group.Condition) && group.Items.Any(IsPackageReference))
					?? project.MSBuildProjectFile.AddItemGroup();
				ProjectItemElement added = itemGroup.AddItem("PackageReference", packageId);
				if (centralVersionsFile == null) {
					added.AddMetadata("Version", version, expressAsAttribute: true);
				}
			});
		}

		/// <summary>
		/// Removes every reference to the package; false when there was none. Under Central Package Management the
		/// <c>PackageVersion</c> entry stays: other projects may use it.
		/// </summary>
		public static bool Remove(MSBuildBasedProject project, string packageId)
		{
			bool removed = false;
			project.PerformUpdateOnProjectFile(() => {
				List<ProjectItemElement> references = project.MSBuildProjectFile.Items
					.Where(item => IsPackageReference(item) && string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase))
					.ToList();
				foreach (ProjectItemElement reference in references) {
					ProjectElementContainer group = reference.Parent;
					group.RemoveChild(reference);
					if (group.Count == 0) {
						group.Parent?.RemoveChild(group);
					}
				}
				removed = references.Count > 0;
			});
			return removed;
		}

		public static ProjectItemElement? Find(MSBuildBasedProject project, string packageId)
		{
			lock (project.SyncRoot) {
				return project.MSBuildProjectFile.Items
					.FirstOrDefault(item => IsPackageReference(item) && string.Equals(item.Include, packageId, StringComparison.OrdinalIgnoreCase));
			}
		}

		/// <summary>
		/// The Directory.Packages.props a new version of the package goes into, or null when it goes into the project: under
		/// Central Package Management NuGet rejects a Version on a PackageReference (NU1008).
		/// </summary>
		static string? TargetCentralFile(MSBuildBasedProject project, string packageId, out bool updatesOverride)
		{
			// Without Central Package Management NuGet ignores VersionOverride, so only then is the plain Version the
			// effective one and the existing logic applies.
			bool centrallyManaged = string.Equals(project.GetEvaluatedProperty("ManagePackageVersionsCentrally"), "true", StringComparison.OrdinalIgnoreCase);
			// VersionOverride is deliberately per-reference under CPM. Updating it must not also alter
			// the central pin, or the visible update would leave this project unchanged while changing
			// every other consumer of the central package.
			updatesOverride = centrallyManaged && Find(project, packageId) is { } existing && Metadata(existing, "VersionOverride") != null;
			if (!centrallyManaged || updatesOverride)
				return null;
			string path = project.GetEvaluatedProperty("DirectoryPackagesPropsPath");
			return !string.IsNullOrEmpty(path) && File.Exists(path) ? path : null;
		}

		static bool IsPackageReference(ProjectItemElement item)
			=> string.Equals(item.ItemType, "PackageReference", StringComparison.OrdinalIgnoreCase);

		static ProjectMetadataElement? Metadata(ProjectItemElement item, string name)
			=> item.Metadata.FirstOrDefault(metadata => string.Equals(metadata.Name, name, StringComparison.OrdinalIgnoreCase));
	}
}
