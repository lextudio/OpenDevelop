// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System.Collections.Generic;
using System.Linq;

using NuGet.Frameworks;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// The dependencies of a package for one target framework, with the name of that framework as a project writes it. The
	/// framework of the base class stays empty: it cannot say "net8.0-windows", and the legacy engine would act on it.
	/// </summary>
	public sealed class FrameworkDependencySet : NuGet.PackageDependencySet
	{
		public FrameworkDependencySet(NuGetFramework? framework, IEnumerable<NuGet.PackageDependency> dependencies)
			: base(null, dependencies)
		{
			Framework = framework == null || framework.IsAny ? string.Empty : framework.GetShortFolderName();
		}

		/// <summary>Empty for dependencies that hold for every framework.</summary>
		public string Framework { get; }
	}

	/// <summary>A group of the dependency list in the details of a package.</summary>
	public sealed class PackageDependencyGroup
	{
		public PackageDependencyGroup(NuGet.PackageDependencySet set)
		{
			Framework = (set as FrameworkDependencySet)?.Framework ?? string.Empty;
			Dependencies = set.Dependencies.ToList();
		}

		public string Framework { get; }
		public bool HasFramework => Framework.Length > 0;
		public IReadOnlyList<NuGet.PackageDependency> Dependencies { get; }
		public bool HasNoDependencies => Dependencies.Count == 0;

		/// <summary>The groups to show; none for a package without any dependency, which the list says once for all.</summary>
		public static IReadOnlyList<PackageDependencyGroup> Create(IEnumerable<NuGet.PackageDependencySet> sets)
		{
			var groups = sets.Select(set => new PackageDependencyGroup(set)).ToList();
			return groups.All(group => group.HasNoDependencies) ? new List<PackageDependencyGroup>() : groups;
		}
	}
}
