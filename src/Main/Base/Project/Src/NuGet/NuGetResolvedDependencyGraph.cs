// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using NuGet.Frameworks;
using NuGet.ProjectModel;

namespace ICSharpCode.SharpDevelop.NuGet
{
	/// <summary>A package in one resolved target graph from a NuGet assets file.</summary>
	public sealed class NuGetResolvedDependencyPackage
	{
		public NuGetResolvedDependencyPackage(string id, string version, bool isDirect, IReadOnlyList<string> dependencies)
		{
			Id = id;
			Version = version;
			IsDirect = isDirect;
			Dependencies = dependencies;
		}

		public string Id { get; }
		public string Version { get; }
		public bool IsDirect { get; }
		/// <summary>Package ids resolved directly below this package for this target.</summary>
		public IReadOnlyList<string> Dependencies { get; }
	}

	/// <summary>Resolved direct and transitive package dependencies for a target framework.</summary>
	public sealed class NuGetResolvedDependencyTarget
	{
		public NuGetResolvedDependencyTarget(string name, IReadOnlyList<NuGetResolvedDependencyPackage> packages)
		{
			Name = name;
			Packages = packages;
		}

		public string Name { get; }
		public IReadOnlyList<NuGetResolvedDependencyPackage> Packages { get; }
	}

	/// <summary>
	/// Reads NuGet's resolved graph from <c>project.assets.json</c>. This intentionally reads the
	/// restore output rather than nuspec dependency declarations, so the caller sees the versions
	/// and edges NuGet actually chose for every target framework.
	/// </summary>
	public sealed class NuGetResolvedDependencyGraph
	{
		public NuGetResolvedDependencyGraph(IReadOnlyList<NuGetResolvedDependencyTarget> targets) => Targets = targets;

		public IReadOnlyList<NuGetResolvedDependencyTarget> Targets { get; }

		public static NuGetResolvedDependencyGraph Read(string assetsFile)
		{
			if (assetsFile == null)
				throw new ArgumentNullException(nameof(assetsFile));
			LockFile lockFile = new LockFileFormat().Read(assetsFile);
			// A restore with RuntimeIdentifiers adds netX.Y/<rid> graphs beside netX.Y. The view is
			// framework-oriented, so show the framework graph once and prefer its non-RID target.
			var targets = lockFile.Targets
				.GroupBy(target => target.Name.Split('/')[0], StringComparer.OrdinalIgnoreCase)
				.Select(group => group.OrderBy(target => target.Name.Contains('/') ? 1 : 0).First())
				.Select(target => {
				var direct = DirectDependencies(lockFile, target);
				var packages = target.Libraries
					.Where(library => string.Equals(library.Type, "package", StringComparison.OrdinalIgnoreCase))
					.Select(library => new NuGetResolvedDependencyPackage(
						library.Name!, library.Version!.ToNormalizedString(), direct.Contains(library.Name!),
						library.Dependencies.Select(dependency => dependency.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray()))
					.OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase).ToArray();
				return new NuGetResolvedDependencyTarget(target.Name, packages);
			});
			return new NuGetResolvedDependencyGraph(targets.OrderBy(target => target.Name, StringComparer.OrdinalIgnoreCase).ToArray());
		}

		static HashSet<string> DirectDependencies(LockFile lockFile, LockFileTarget target)
		{
			string framework = string.IsNullOrEmpty(target.TargetAlias) ? target.TargetFramework.GetShortFolderName() : target.TargetAlias;
			ProjectFileDependencyGroup? group = lockFile.ProjectFileDependencyGroups
				.FirstOrDefault(candidate => string.Equals(candidate.FrameworkName, framework, StringComparison.OrdinalIgnoreCase));
			// Assets targets usually use a short folder name, but projectFileDependencyGroups may retain
			// MSBuild's full framework name (for example ".NETCoreApp,Version=v8.0"). Match the
			// NuGet framework identity as a fallback so direct packages are not reported as transitive.
			group ??= lockFile.ProjectFileDependencyGroups.FirstOrDefault(candidate =>
				NuGetFramework.Parse(candidate.FrameworkName).Equals(target.TargetFramework));
			return new HashSet<string>((group?.Dependencies ?? Array.Empty<string>())
				.Select(dependency => dependency.Split(new[] { ' ', '(' }, 2)[0]), StringComparer.OrdinalIgnoreCase);
		}
	}
}
