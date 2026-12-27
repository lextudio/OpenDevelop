// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using NuGet.Frameworks;

namespace ICSharpCode.SharpDevelop.Project
{
	/// <summary>Which project of a solution refers to which, and which one could.</summary>
	public static class ProjectReferences
	{
		/// <summary>Whether <paramref name="project"/> has a project reference to <paramref name="other"/>, directly or through others.</summary>
		public static bool Refers(IProject project, IProject other) => Refers(project, other, new HashSet<IProject>());

		static bool Refers(IProject project, IProject other, HashSet<IProject> seen)
			=> seen.Add(project) && project.GetItemsOfType(ItemType.ProjectReference).OfType<ProjectReferenceProjectItem>()
				.Select(reference => reference.ReferencedProject).Any(found => found != null && (found == other || Refers(found, other, seen)));

		/// <summary>Whether a reference from <paramref name="project"/> to <paramref name="other"/> would build: it closes no circle, and the
		/// target frameworks fit.</summary>
		public static bool CanAdd(IProject project, IProject other)
			=> project is MSBuildBasedProject { IsReadOnly: false } from && other is MSBuildBasedProject to && !ClosesCircle(from, to)
				&& FrameworksFit(TargetFrameworks(from), TargetFrameworks(to));

		/// <summary>Whether a reference from <paramref name="project"/> to <paramref name="other"/> would make a project refer to itself.</summary>
		public static bool ClosesCircle(IProject project, IProject other) => project == other || Refers(other, project);

		static string TargetFrameworks(MSBuildBasedProject project)
		{
			var several = project.GetEvaluatedProperty("TargetFrameworks");
			return (String.IsNullOrWhiteSpace(several) ? project.GetEvaluatedProperty("TargetFramework") : several) ?? "";
		}

		/// <summary>Whether for each of the target frameworks <paramref name="project"/>, separated by semicolons, one of <paramref name="other"/> can be used.</summary>
		public static bool FrameworksFit(string project, string other)
		{
			var offered = Parse(other);
			var needed = Parse(project);
			return needed.Count > 0 && needed.All(framework => offered.Any(candidate => DefaultCompatibilityProvider.Instance.IsCompatible(framework, candidate)));
		}

		static List<NuGetFramework> Parse(string frameworks)
			=> frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(NuGetFramework.Parse)
				// Windows without a version is 7.0 for the SDK.
				.Select(framework => framework.Platform.Equals("windows", StringComparison.OrdinalIgnoreCase) && framework.PlatformVersion == new Version(0, 0, 0, 0)
					? new NuGetFramework(framework.Framework, framework.Version, framework.Platform, new Version(7, 0)) : framework).ToList();
	}
}
