using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using NuGet.Common;
using NuGet.Frameworks;
using NuGet.Configuration;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;

namespace ICSharpCode.SharpDevelop.NuGet
{
	public sealed class NuGetPackageUpdateService
	{
		readonly ILogger logger;

		public NuGetPackageUpdateService(ILogger logger = null)
		{
			this.logger = logger ?? NullLogger.Instance;
		}

		public async Task<IReadOnlyList<NuGetPackageUpdateResult>> GetUpdatesAsync(
			IReadOnlyList<PackageSource> sources,
			IReadOnlyList<SdkStylePackageReference> installedPackages,
			bool includePrerelease,
			CancellationToken cancellationToken,
			IReadOnlyList<NuGetFramework> targetFrameworks = null)
		{
			if (sources is null)
				throw new ArgumentNullException(nameof(sources));
			if (installedPackages is null)
				throw new ArgumentNullException(nameof(installedPackages));

			var updates = new List<NuGetPackageUpdateResult>();
			foreach (var package in installedPackages)
			{
				cancellationToken.ThrowIfCancellationRequested();

				if (!NuGetVersion.TryParse(package.Version, out var currentVersion))
					continue;

				var update = await GetUpdateAsync(sources, package.Id, currentVersion, includePrerelease, targetFrameworks, cancellationToken).ConfigureAwait(false);
				if (update is not null)
					updates.Add(update);
			}

			return updates
				.OrderBy(update => update.Id, StringComparer.OrdinalIgnoreCase)
				.ToArray();
		}

		/// <summary>
		/// False when the package declares dependency groups and none of them fits <paramref name="targetFramework"/>:
		/// restoring that version would fail. A package that declares no groups (or an unknown project framework) gives
		/// nothing to judge by, so it is kept.
		/// </summary>
		/// <summary>All of a multi-targeting project's frameworks must be served; no frameworks (unknown) keeps the package.</summary>
		public static bool SupportsFrameworks(IPackageSearchMetadata metadata, IReadOnlyList<NuGetFramework> targetFrameworks)
		{
			return targetFrameworks is null || targetFrameworks.All(framework => SupportsFramework(metadata, framework));
		}

		public static bool SupportsFramework(IPackageSearchMetadata metadata, NuGetFramework targetFramework)
		{
			if (targetFramework is null || targetFramework.IsUnsupported)
				return true;
			var groups = metadata.DependencySets?.ToList();
			if (groups is null || groups.Count == 0)
				return true;
			return NuGetFrameworkUtility.GetNearest(groups, targetFramework, group => group.TargetFramework) != null;
		}

		/// <summary>
		/// Looks up one exact version and verifies that its declared dependency groups serve every
		/// supplied target framework. This is deliberately distinct from update discovery: callers
		/// use it to validate a version they selected themselves (for example, Consolidate Packages).
		/// </summary>
		public async Task<NuGetPackageVersionValidationResult> ValidateVersionAsync(
			IReadOnlyList<PackageSource> sources,
			string packageId,
			NuGetVersion version,
			IReadOnlyList<NuGetFramework> targetFrameworks,
			CancellationToken cancellationToken)
		{
			if (sources is null)
				throw new ArgumentNullException(nameof(sources));
			if (string.IsNullOrWhiteSpace(packageId))
				throw new ArgumentException("Package id cannot be empty.", nameof(packageId));
			if (version is null)
				throw new ArgumentNullException(nameof(version));

			var incompatibleSources = new List<string>();
			var failedSources = new List<string>();
			foreach (var source in sources) {
				cancellationToken.ThrowIfCancellationRequested();
				try {
					var repository = Repository.Factory.GetCoreV3(source);
					var metadataResource = await repository.GetResourceAsync<PackageMetadataResource>(cancellationToken).ConfigureAwait(false);
					if (metadataResource is null)
						continue;
					using (var cacheContext = new SourceCacheContext()) {
						var metadata = (await metadataResource.GetMetadataAsync(packageId, includePrerelease: true, includeUnlisted: true, cacheContext, logger, cancellationToken).ConfigureAwait(false))
							.FirstOrDefault(item => item.Identity.Version == version);
						if (metadata is null)
							continue;
						if (SupportsFrameworks(metadata, targetFrameworks))
							return new NuGetPackageVersionValidationResult(packageId, version.ToNormalizedString(), true, true, source.Name, string.Empty);
						incompatibleSources.Add(source.Name);
					}
				} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
					throw;
				} catch (Exception ex) {
					LoggingService.Warn($"NuGet validation for '{packageId}' {version} against '{source.Name}' ({source.SourceUri}) failed: {ex}");
					failedSources.Add(source.Name);
				}
			}
			return new NuGetPackageVersionValidationResult(
				packageId,
				version.ToNormalizedString(),
				incompatibleSources.Count > 0,
				false,
				string.Join(", ", incompatibleSources),
				failedSources.Count == 0 ? string.Empty : "Could not query: " + string.Join(", ", failedSources));
		}

		async Task<NuGetPackageUpdateResult> GetUpdateAsync(
			IReadOnlyList<PackageSource> sources,
			string packageId,
			NuGetVersion currentVersion,
			bool includePrerelease,
			IReadOnlyList<NuGetFramework> targetFrameworks,
			CancellationToken cancellationToken)
		{
			NuGetVersion latestVersion = null;
			string latestSourceName = string.Empty;
			IPackageSearchMetadata latestMetadata = null;

			foreach (var source in sources)
			{
				cancellationToken.ThrowIfCancellationRequested();

				try
				{
					var repository = Repository.Factory.GetCoreV3(source);
					var metadataResource = await repository.GetResourceAsync<PackageMetadataResource>(cancellationToken).ConfigureAwait(false);
					if (metadataResource is null)
						continue;

					using (var cacheContext = new SourceCacheContext()) {
						var metadata = (await metadataResource
							.GetMetadataAsync(packageId, includePrerelease, includeUnlisted: false, cacheContext, logger, cancellationToken)
							.ConfigureAwait(false)).ToList();
						var sourceLatestMetadata = metadata
							.Where(item => includePrerelease || !item.Identity.Version.IsPrerelease)
							.Where(item => SupportsFrameworks(item, targetFrameworks))
							.OrderByDescending(item => item.Identity.Version)
							.FirstOrDefault();

						if (sourceLatestMetadata is not null && (latestVersion is null || sourceLatestMetadata.Identity.Version > latestVersion))
						{
							latestVersion = sourceLatestMetadata.Identity.Version;
							latestSourceName = source.Name;
							latestMetadata = sourceLatestMetadata;
						}
					}
				}
				catch (Exception ex)
				{
					LoggingService.Warn($"NuGet update check for '{packageId}' against '{source.Name}' ({source.SourceUri}) failed: {ex}");
				}
			}

			if (latestVersion is null || latestVersion <= currentVersion)
				return null;

			return new NuGetPackageUpdateResult(
				packageId,
				currentVersion.ToNormalizedString(),
				latestVersion.ToNormalizedString(),
				latestSourceName,
				latestMetadata?.RequireLicenseAcceptance ?? false,
				latestMetadata?.LicenseUrl?.ToString(),
				latestMetadata);
		}
	}

	public sealed record NuGetPackageVersionValidationResult(
		string Id,
		string Version,
		bool Found,
		bool SupportsTargetFrameworks,
		string SourceName,
		string FailureMessage);
}
