// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

using Modern = NuGet.Configuration;

namespace ICSharpCode.PackageManagement
{
	/// <summary>
	/// NuGet package source mapping rules applied to a source list. Pure (no IDE services), so it is shared by
	/// the update, health and consolidation lookups and covered by unit tests.
	/// </summary>
	static class PackageSourceMappingRules
	{
		public static string MappingFor(Modern.PackageSourceMapping mapping, string packageId)
		{
			if (!mapping.IsEnabled) return PackageManagementText.Get("Mapping.AllSources", "All enabled sources");
			var sources = mapping.GetConfiguredPackageSources(packageId);
			return sources.Count == 0 ? PackageManagementText.Get("Mapping.NoSource", "No matching source") : string.Join(", ", sources);
		}

		/// <summary>
		/// The pattern NuGet applies to the package: the longest pattern that matches it (an exact id beats
		/// "Contoso.*", which beats "*"). <c>NuGet.Configuration.PackageSourceMapping.SearchForPattern</c> was
		/// observed to return "*" for an id that "Contoso.*" also matches, so the choice is made here from the
		/// effective (source, pattern) entries.
		/// </summary>
		public static string MappingPatternFor(bool mappingEnabled, IEnumerable<(string Source, string Pattern)> entries, string packageId)
		{
			if (!mappingEnabled) return PackageManagementText.Get("Mapping.NotConfigured", "Not configured");
			string? best = null;
			foreach (var entry in entries) {
				if (Matches(entry.Pattern, packageId) && (best == null || entry.Pattern.Length > best.Length))
					best = entry.Pattern;
			}
			return best ?? PackageManagementText.Get("Mapping.NoPattern", "No matching pattern");
		}

		/// <summary>Explains whether the sources selected in the dialog can satisfy this package's mapping.</summary>
		public static string MappingStatus(IReadOnlyList<Modern.PackageSource> sources, Modern.PackageSourceMapping mapping, string packageId)
		{
			if (!mapping.IsEnabled) return PackageManagementText.Get("Mapping.NotEnabled", "Source mapping is not enabled");
			var configured = mapping.GetConfiguredPackageSources(packageId);
			if (configured.Count == 0) return PackageManagementText.Get("Mapping.NoPatternMatches", "No source-mapping pattern matches this package");
			if (configured.Count > 1) return PackageManagementText.Get("Mapping.Multiple", "Multiple mapped sources match this package");
			return ApplyMapping(sources, mapping, packageId).Count == 0
				? PackageManagementText.Get("Mapping.NoSelectedSource", "No selected enabled source matches this mapping")
				: PackageManagementText.Get("Mapping.Available", "Mapped source is available");
		}

		/// <summary>Restricts a source list to the package's effective NuGet source mapping.</summary>
		public static IReadOnlyList<Modern.PackageSource> ApplyMapping(
			IReadOnlyList<Modern.PackageSource> sources, Modern.PackageSourceMapping mapping, string packageId)
		{
			if (!mapping.IsEnabled) return sources;
			var eligibleNames = new HashSet<string>(mapping.GetConfiguredPackageSources(packageId), StringComparer.OrdinalIgnoreCase);
			return sources.Where(source => eligibleNames.Contains(source.Name)).ToList();
		}

		static bool Matches(string pattern, string packageId)
		{
			if (pattern == "*")
				return true;
			return pattern.EndsWith("*", StringComparison.Ordinal)
				? packageId.StartsWith(pattern.Substring(0, pattern.Length - 1), StringComparison.OrdinalIgnoreCase)
				: string.Equals(pattern, packageId, StringComparison.OrdinalIgnoreCase);
		}
	}
}
