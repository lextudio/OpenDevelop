// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

using NuGet.Frameworks;
using NuGet.Versioning;

namespace ICSharpCode.PackageManagement
{
	/// <summary>What one SDK-style project references: package ids (ignoring case) with their versions, central versions included.</summary>
	public sealed record ProjectPackageVersions(string ProjectName, IReadOnlyDictionary<string, string> Packages, IReadOnlyList<NuGetFramework> TargetFrameworks);

	/// <summary>
	/// The lists of the Manage Packages dialog when it was opened for the whole solution: one row for a package, however many
	/// projects reference it and at whatever versions.
	/// </summary>
	public static class SolutionPackageLists
	{
		/// <summary>Each package with the highest version a project uses.</summary>
		public static IReadOnlyDictionary<string, string> Installed(IEnumerable<ProjectPackageVersions> projects)
			=> Merge(projects, SolutionPackages.HighestVersion);

		/// <summary>Each package with the lowest version a project uses: an update is offered as soon as one project is behind.</summary>
		public static IReadOnlyDictionary<string, string> Oldest(IEnumerable<ProjectPackageVersions> projects)
			=> Merge(projects, LowestVersion);

		/// <summary>
		/// The target frameworks of the projects that reference the package: an update has to suit all of them. Empty (no
		/// restriction is known) when one of these projects names none.
		/// </summary>
		public static IReadOnlyList<NuGetFramework> FrameworksOf(string packageId, IEnumerable<ProjectPackageVersions> projects)
		{
			var users = projects.Where(project => project.Packages.ContainsKey(packageId)).ToList();
			return users.Any(project => project.TargetFrameworks.Count == 0)
				? Array.Empty<NuGetFramework>()
				: users.SelectMany(project => project.TargetFrameworks).Distinct().ToList();
		}

		/// <summary>Whether a version as a project writes it (a range counts with its lower bound) is older than <paramref name="newer"/>.</summary>
		public static bool IsOlder(string version, string newer)
			=> Lowest(version) is { } current && NuGetVersion.TryParse(newer, out NuGetVersion? target) && current < target;

		static IReadOnlyDictionary<string, string> Merge(IEnumerable<ProjectPackageVersions> projects, Func<IEnumerable<string>, string> choose)
			=> projects.SelectMany(project => project.Packages)
				.GroupBy(package => package.Key, package => package.Value, StringComparer.OrdinalIgnoreCase)
				.ToDictionary(group => group.Key, group => choose(group), StringComparer.OrdinalIgnoreCase);

		static string LowestVersion(IEnumerable<string> versions)
		{
			var all = versions.ToList();
			return all.Where(version => Lowest(version) != null).OrderBy(version => Lowest(version)).FirstOrDefault() ?? all[0];
		}

		static NuGetVersion? Lowest(string version)
			=> NuGetVersion.TryParse(version, out NuGetVersion? exact) ? exact
				: VersionRange.TryParse(version, out VersionRange? range) ? range.MinVersion : null;
	}
}
