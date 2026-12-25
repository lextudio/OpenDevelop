using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ICSharpCode.Core;
using NuGet.Versioning;

namespace ICSharpCode.AddInManager2.Model
{
	/// <summary>
	/// One installable add-in package of a GitHub Release: the release's tag is <c>vMAJOR.MINOR.PATCH[-suffix]</c>,
	/// and each <c>*.odaddin</c> asset it carries is one <see cref="AddInRelease"/> (doc/technotes/addin-github-releases.md).
	/// Within a repository an add-in is identified by its asset name (<see cref="DisplayName"/>), which stays the same across releases.
	/// </summary>
	public sealed class AddInRelease
	{
		public const string PackageExtension = ".odaddin";

		public AddInRelease(
			RepositoryReference repository, string tag, SemanticVersion semanticVersion, bool isPrerelease,
			string assetName, Uri assetUrl, long assetSize, string sha256,
			string notes, DateTimeOffset? publishedAt, Uri pageUrl)
		{
			Repository = repository ?? throw new ArgumentNullException(nameof(repository));
			Tag = tag ?? throw new ArgumentNullException(nameof(tag));
			SemanticVersion = semanticVersion ?? throw new ArgumentNullException(nameof(semanticVersion));
			IsPrerelease = isPrerelease;
			AssetName = assetName ?? throw new ArgumentNullException(nameof(assetName));
			AssetUrl = assetUrl ?? throw new ArgumentNullException(nameof(assetUrl));
			AssetSize = assetSize;
			Sha256 = sha256 ?? throw new ArgumentNullException(nameof(sha256));
			Notes = notes ?? string.Empty;
			PublishedAt = publishedAt;
			PageUrl = pageUrl;
		}

		public RepositoryReference Repository { get; }

		/// <summary>The release tag, for example <c>v1.2.3</c>.</summary>
		public string Tag { get; }

		/// <summary>The tag as a Semantic Version 2.0.0, pre-release included: <c>1.2.3-rc.1</c>. Release precedence is decided on this.</summary>
		public SemanticVersion SemanticVersion { get; }

		/// <summary>The numeric part of the tag: <c>1.2.3</c>.</summary>
		public Version Version { get { return new Version(SemanticVersion.Major, SemanticVersion.Minor, SemanticVersion.Patch); } }

		/// <summary>True for a GitHub pre-release, or when the tag carries a suffix such as <c>-rc1</c>.</summary>
		public bool IsPrerelease { get; }

		/// <summary>File name of the <c>.odaddin</c> asset.</summary>
		public string AssetName { get; }

		public Uri AssetUrl { get; }

		public long AssetSize { get; }

		/// <summary>Lower-case hex SHA-256 of the asset, from the digest GitHub reports for it.</summary>
		public string Sha256 { get; }

		/// <summary>The release notes (Markdown), possibly empty.</summary>
		public string Notes { get; }

		public DateTimeOffset? PublishedAt { get; }

		/// <summary>The release's page on GitHub, or null.</summary>
		public Uri PageUrl { get; }

		/// <summary>The asset name without the extension: what the manager shows as the add-in's name.</summary>
		public string DisplayName
		{
			get { return AssetName.Substring(0, AssetName.Length - PackageExtension.Length); }
		}

		public override string ToString()
		{
			return Repository + " " + Tag;
		}
	}

	public enum ReleaseListStatus
	{
		/// <summary>Fetched from GitHub, or revalidated there (304), just now.</summary>
		Ok,
		/// <summary>Served from the on-disk cache without contacting GitHub: the cache is younger than the maximum age.</summary>
		Cached,
		/// <summary>GitHub could not be used right now; an older cached list is shown. <see cref="ReleaseListResult.Message"/> says why.</summary>
		Stale,
		/// <summary>The unauthenticated rate limit is exhausted and there is no cached list.</summary>
		RateLimited,
		/// <summary>The list could not be read and there is no cached list.</summary>
		Failed,
	}

	/// <summary>The releases of one trusted repository, plus how they were obtained.</summary>
	public sealed class ReleaseListResult
	{
		public ReleaseListResult(
			RepositoryReference repository, ReleaseListStatus status, IReadOnlyList<AddInRelease> releases,
			IReadOnlyList<string> skipped, string message, DateTimeOffset? fetchedAt, DateTimeOffset? rateLimitResetsAt)
		{
			Repository = repository ?? throw new ArgumentNullException(nameof(repository));
			Status = status;
			Releases = releases ?? Array.Empty<AddInRelease>();
			Skipped = skipped ?? Array.Empty<string>();
			Message = message ?? string.Empty;
			FetchedAt = fetchedAt;
			RateLimitResetsAt = rateLimitResetsAt;
		}

		public RepositoryReference Repository { get; }
		public ReleaseListStatus Status { get; }

		/// <summary>The installable packages, newest release first; a release carrying several add-ins appears once per package.</summary>
		public IReadOnlyList<AddInRelease> Releases { get; }

		/// <summary>Why releases that exist were left out (no asset, bad tag, ...) and, per asset, packages left out (no digest, bad URL, duplicate name, ...).</summary>
		public IReadOnlyList<string> Skipped { get; }

		/// <summary>A user-presentable explanation for <see cref="ReleaseListStatus.Stale"/>, <see cref="ReleaseListStatus.RateLimited"/> and <see cref="ReleaseListStatus.Failed"/>.</summary>
		public string Message { get; }

		/// <summary>When the releases shown were fetched from GitHub.</summary>
		public DateTimeOffset? FetchedAt { get; }

		/// <summary>When the rate limit resets, if that is why GitHub was not used.</summary>
		public DateTimeOffset? RateLimitResetsAt { get; }

		public bool HasReleases
		{
			get { return Releases.Count > 0; }
		}
	}

	/// <summary>Choosing and comparing releases.</summary>
	public static class ReleaseVersioning
	{
		/// <summary>
		/// Orders releases the way they are made: rc9, rc9.1, rc10, then the final release. Semantic Versioning compares "rc10" and "rc9" as
		/// text, which puts rc10 first; everything else is its precedence.
		/// </summary>
		public static IComparer<SemanticVersion> Comparer { get; } = Comparer<SemanticVersion>.Create(
			(a, b) => VersionComparer.Default.Compare(Comparable(a), Comparable(b)));

		static SemanticVersion Comparable(SemanticVersion version)
			=> version == null || !version.IsPrerelease ? version : new SemanticVersion(version.Major, version.Minor, version.Patch, ComparableLabels(version.ReleaseLabels), null);

		/// <summary>The pre-release identifiers with the number of one made of letters and a number as an identifier of its own: "rc10" is "rc", "10".</summary>
		internal static IEnumerable<string> ComparableLabels(IEnumerable<string> labels)
			=> labels.SelectMany(label => Regex.Match(label, "^([A-Za-z]+)0*([0-9]+)$") is { Success: true } match ? [match.Groups[1].Value, match.Groups[2].Value] : new[] { label });

		/// <summary>The newest release, ignoring pre-releases unless <paramref name="includePrereleases"/>; null when none.</summary>
		public static AddInRelease Latest(IEnumerable<AddInRelease> releases, bool includePrereleases)
		{
			return (releases ?? Enumerable.Empty<AddInRelease>())
				.Where(r => includePrereleases || !r.IsPrerelease)
				.OrderByDescending(r => r.SemanticVersion, Comparer)
				.ThenBy(r => r.IsPrerelease) // a release GitHub flags as a pre-release without a suffix ranks below an unflagged one of the same version
				.FirstOrDefault();
		}

		/// <summary>
		/// Whether <paramref name="release"/> is newer than the installed version: in the order of <see cref="Comparer"/>, so <c>1.0.0</c> is newer than
		/// an installed <c>1.0.0-rc.1</c>. An installed version that is not a Semantic Version (<paramref name="installedSemanticVersion"/> null, such as a
		/// four-part version) is taken as the release version with its numeric parts.
		/// </summary>
		public static bool IsNewer(Version installed, SemanticVersion installedSemanticVersion, AddInRelease release)
		{
			if (release == null)
				return false;
			installed = Normalize(installed);
			SemanticVersion installedVersion = installedSemanticVersion ?? new SemanticVersion(installed.Major, installed.Minor, installed.Build);
			return Comparer.Compare(release.SemanticVersion, installedVersion) > 0;
		}

		/// <summary>Whether <paramref name="release"/> is newer than the installed add-in.</summary>
		public static bool IsNewer(ICSharpCode.Core.AddIn installed, AddInRelease release)
		{
			return installed != null && IsNewer(installed.Version, installed.SemanticVersion, release);
		}

		/// <summary>Whether <paramref name="release"/> is newer than the installed version, a plain numeric one.</summary>
		public static bool IsNewer(Version installed, AddInRelease release)
		{
			return IsNewer(installed, null, release);
		}

		/// <summary>Compares two versions treating unspecified parts as zero (unlike <see cref="Version.CompareTo(Version)"/>).</summary>
		public static int Compare(Version a, Version b)
		{
			return Normalize(a).CompareTo(Normalize(b));
		}

		public static Version Normalize(Version version)
		{
			if (version == null)
				return new Version(0, 0, 0, 0);
			return new Version(
				Math.Max(version.Major, 0), Math.Max(version.Minor, 0),
				Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
		}
	}
}